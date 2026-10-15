namespace Gcs.Transport.Video;

/// <summary>
/// Extracts JPEG payloads from a raw MJPEG byte stream by scanning for the JPEG SOI
/// (FF D8) and EOI (FF D9) markers, so it is indifferent to how the server frames the
/// stream: multipart boundaries, Content-Length, extra part headers or no headers at
/// all. Boundary parsing would break on any server that differs by a CRLF; marker
/// scanning cannot, because every JPEG starts and ends the same way and no legal byte
/// sequence inside an entropy-coded scan can fake an EOI (FF 00 is a stuffed byte,
/// FF D0..D7 are restart markers - only FF D9 terminates a frame).
/// </summary>
public sealed class JpegFrameScanner
{
    /// <summary>Default cap for a single frame; larger payloads are corrupt, so the scanner drops them and resyncs on the next SOI.</summary>
    public const int DefaultMaxFrameBytes = 16 * 1024 * 1024;

    private readonly int _maxFrameBytes;
    private readonly List<byte> _frame = new();

    /// <summary>True while between SOI and EOI (mid-frame).</summary>
    private bool _insideFrame;

    /// <summary>True when the previous pushed byte was FF outside a frame (SOI detection split across chunks).</summary>
    private bool _previousWasFf;

    public JpegFrameScanner(int maxFrameBytes = DefaultMaxFrameBytes)
    {
        if (maxFrameBytes < 2)
            throw new ArgumentOutOfRangeException(nameof(maxFrameBytes), "A frame cap below 2 bytes cannot hold an SOI.");

        _maxFrameBytes = maxFrameBytes;
    }

    /// <summary>
    /// Feeds the next chunk of the stream and returns every complete frame it completed
    /// (0..n). Chunks may split a marker, a frame or a run of frames - anything finished
    /// inside this call is returned now, the rest stays buffered for the next push.
    /// </summary>
    public IReadOnlyList<byte[]> Push(ReadOnlySpan<byte> data)
    {
        List<byte[]>? frames = null;

        foreach (byte b in data)
        {
            if (!_insideFrame)
            {
                // Outside a frame only the two-byte SOI matters, and it can straddle a
                // chunk boundary, so a trailing FF is remembered until the next byte.
                if (_previousWasFf && b == 0xD8)
                {
                    _frame.Clear();
                    _frame.Add(0xFF);
                    _frame.Add(0xD8);
                    _insideFrame = true;
                    _previousWasFf = false;
                    continue;
                }

                _previousWasFf = b == 0xFF;
                continue;
            }

            _frame.Add(b);

            // EOI: D9 immediately preceded by FF. Restart markers (D0..D7) and stuffed
            // bytes (FF 00) inside the scan do not qualify, so they end nothing.
            if (b == 0xD9 && _frame[^2] == 0xFF)
            {
                (frames ??= new List<byte[]>()).Add(_frame.ToArray());
                _frame.Clear();
                _insideFrame = false;
                _previousWasFf = false;
                continue;
            }

            // Desync guard: a run that grows past the cap cannot be a frame (a corrupt
            // stream without EOI would otherwise buffer forever). Drop it and resync.
            if (_frame.Count > _maxFrameBytes)
            {
                _frame.Clear();
                _insideFrame = false;
                _previousWasFf = b == 0xFF;
            }
        }

        return frames is null ? Array.Empty<byte[]>() : frames;
    }
}
