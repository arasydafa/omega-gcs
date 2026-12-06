namespace Gcs.Transport.Serial;

/// <summary>
/// Splits a byte stream into frames without blocking a serial event handler. The old
/// <see cref="System.IO.Ports.SerialPort.ReadLine"/> call could wedge forever when a
/// frame was partial, noisy, or used a different terminator; this framer keeps a bounded
/// buffer, emits complete frames, and drops a stale or oversized partial frame so the
/// next valid frame can resynchronise.
/// </summary>
public sealed class SerialLineFramer
{
    public const int DefaultMaxBufferedChars = 64 * 1024;
    public static readonly TimeSpan DefaultStaleAfter = TimeSpan.FromSeconds(5);

    private readonly string _terminator;
    private readonly int _maxBufferedChars;
    private readonly TimeSpan _staleAfter;
    private readonly Func<DateTimeOffset> _clock;
    private readonly System.Text.StringBuilder _buffer = new();

    private DateTimeOffset _lastFeedAt;
    private long _partialDrops;

    public SerialLineFramer(
        string terminator,
        int maxBufferedChars = DefaultMaxBufferedChars,
        TimeSpan? staleAfter = null,
        Func<DateTimeOffset>? clock = null)
    {
        if (string.IsNullOrEmpty(terminator))
            throw new ArgumentException("A frame terminator is required.", nameof(terminator));
        if (maxBufferedChars < 16)
            throw new ArgumentOutOfRangeException(nameof(maxBufferedChars));

        _terminator = terminator;
        _maxBufferedChars = maxBufferedChars;
        _staleAfter = staleAfter ?? DefaultStaleAfter;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Characters waiting for their terminator.</summary>
    public int BufferedChars => _buffer.Length;

    /// <summary>Partial frames dropped because they went stale or exceeded the cap.</summary>
    public long PartialDrops => Interlocked.Read(ref _partialDrops);

    /// <summary>
    /// Appends one read chunk and returns every complete frame it completed. The
    /// terminator itself is not part of the returned line, matching SerialPort.ReadLine.
    /// </summary>
    public IReadOnlyList<string> Feed(string chunk)
    {
        if (string.IsNullOrEmpty(chunk))
            return Array.Empty<string>();

        DateTimeOffset now = _clock();

        // A partial frame followed by silence is usually a wrong baud rate or a damaged
        // terminator. Drop it before appending new data, otherwise noise accumulates
        // forever and every later frame is prefixed by garbage.
        if (_buffer.Length > 0 && _staleAfter > TimeSpan.Zero && now - _lastFeedAt > _staleAfter)
        {
            _buffer.Clear();
            Interlocked.Increment(ref _partialDrops);
        }

        _buffer.Append(chunk);
        _lastFeedAt = now;

        if (_buffer.Length > _maxBufferedChars)
        {
            _buffer.Clear();
            Interlocked.Increment(ref _partialDrops);
            return Array.Empty<string>();
        }

        var lines = new List<string>();
        while (true)
        {
            int index = IndexOfTerminator(_buffer);
            if (index < 0)
                break;

            lines.Add(_buffer.ToString(0, index));
            _buffer.Remove(0, index + _terminator.Length);
        }

        return lines;
    }

    /// <summary>Drops any partial frame (disconnect, link swap, profile change).</summary>
    public void Reset() => _buffer.Clear();

    private int IndexOfTerminator(System.Text.StringBuilder buffer)
    {
        if (buffer.Length < _terminator.Length)
            return -1;

        for (int i = 0; i <= buffer.Length - _terminator.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < _terminator.Length; j++)
            {
                if (buffer[i + j] != _terminator[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
                return i;
        }

        return -1;
    }
}
