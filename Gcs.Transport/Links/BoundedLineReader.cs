namespace Gcs.Transport.Links;

/// <summary>
/// Splits a text stream into lines like <see cref="StreamReader.ReadLineAsync()"/>, but
/// never holds more than <see cref="MaxLineLength"/> characters. A peer that sends no
/// terminator cannot grow the station's memory without limit.
/// </summary>
internal sealed class BoundedLineReader
{
    public const int MaxLineLength = 16 * 1024;

    /// <summary>Returned once in place of a dropped line, so it is counted as a rejected frame.</summary>
    public const string Oversized = "<oversized line dropped>";

    private readonly TextReader _reader;
    private readonly char[] _chunk = new char[1024];
    private readonly System.Text.StringBuilder _line = new();
    private int _start;
    private int _length;
    private bool _dropping;

    public BoundedLineReader(TextReader reader) => _reader = reader;

    /// <summary>The next non-empty line, or null when the stream ends.</summary>
    public async Task<string?> ReadLineAsync(CancellationToken token)
    {
        while (true)
        {
            while (_start < _length)
            {
                char next = _chunk[_start++];
                if (next is '\r' or '\n')
                {
                    bool dropped = _dropping;
                    _dropping = false;
                    if (dropped || _line.Length == 0)
                        continue;

                    string complete = _line.ToString();
                    _line.Clear();
                    return complete;
                }

                if (_dropping)
                    continue;

                if (_line.Length == MaxLineLength)
                {
                    _line.Clear();
                    _dropping = true;
                    return Oversized;
                }

                _line.Append(next);
            }

            _start = 0;
            _length = await _reader.ReadAsync(_chunk.AsMemory(), token).ConfigureAwait(false);
            if (_length == 0)
            {
                if (_line.Length == 0)
                    return null;

                string last = _line.ToString();
                _line.Clear();
                return last;
            }
        }
    }
}
