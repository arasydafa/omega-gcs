namespace Gcs.Simulation;

/// <summary>
/// One replayable CSV data row: the untouched line, its CSV-split fields, and the line
/// the parser receives when the row is replayed.
///
/// For bare frame files (the reference firmware exports, Data_Dummy_GUI_Bamantara.ino)
/// the row itself is a wire frame, so <see cref="TelemetryLine"/> is the raw line. For
/// flight-log rows (FLIGHT_*.csv) the rebuilder fills <see cref="TelemetryLine"/> with a
/// frame rebuilt from the profile's field definitions instead.
/// </summary>
public sealed class CsvRow
{
    private readonly int _packetTypeIndex;

    public CsvRow(string rawLine, IReadOnlyList<string> fields)
        : this(rawLine, fields, rawLine, 3)
    {
    }

    public CsvRow(string rawLine, IReadOnlyList<string> fields, string telemetryLine, int packetTypeIndex)
    {
        RawLine = rawLine ?? string.Empty;
        Fields = fields ?? Array.Empty<string>();
        TelemetryLine = telemetryLine ?? RawLine;
        _packetTypeIndex = packetTypeIndex;
    }

    /// <summary>The line exactly as it appeared in the file (no trimming, no envelope).</summary>
    public string RawLine { get; }

    /// <summary>The line split on ',' (bare frames) or with RFC 4180 quotes honoured.</summary>
    public IReadOnlyList<string> Fields { get; }

    /// <summary>
    /// The line handed to the parser on replay: the rebuilt wire frame for flight-log
    /// rows, the raw line for bare frame rows.
    /// </summary>
    public string TelemetryLine { get; }

    /// <summary>
    /// The packet-type column the legacy GUI collected in its <c>Col4</c> list (base
    /// Form1.cs SendCSV, line 666) and replayed as the SIMP value. Bare rows use the
    /// legacy position 3; flight-log rows use the header position of "Packet Type".
    /// Empty when the row is too short to have one.
    /// </summary>
    public string PacketType => Fields.Count > _packetTypeIndex ? Fields[_packetTypeIndex] : string.Empty;

    /// <summary>Field accessor; throws for out-of-range indices, like the legacy split array.</summary>
    public string this[int index] => Fields[index];
}
