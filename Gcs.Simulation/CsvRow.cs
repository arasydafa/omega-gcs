namespace Gcs.Simulation;

/// <summary>
/// One replayable CSV data row: the untouched line plus its comma-split fields.
///
/// Row layout comes from the reference firmware (Data_Dummy_GUI_Bamantara.ino): a bare
/// 33-field frame per line, which is exactly what <c>Gcs.Core.Parsing.TelemetryParser</c>
/// accepts with its default options.
/// </summary>
public sealed class CsvRow
{
    public CsvRow(string rawLine, IReadOnlyList<string> fields)
    {
        RawLine = rawLine ?? string.Empty;
        Fields = fields ?? Array.Empty<string>();
    }

    /// <summary>The line exactly as it appeared in the file (no trimming, no envelope).</summary>
    public string RawLine { get; }

    /// <summary>The line split on ','.</summary>
    public IReadOnlyList<string> Fields { get; }

    /// <summary>
    /// Column 4 (index 3) — the packet-type column the legacy GUI collected in its
    /// <c>Col4</c> list (base Form1.cs SendCSV, line 666) and replayed as the SIMP value.
    /// Empty when the row is too short to have one.
    /// </summary>
    public string PacketType => Fields.Count > 3 ? Fields[3] : string.Empty;

    /// <summary>Field accessor; throws for out-of-range indices, like the legacy split array.</summary>
    public string this[int index] => Fields[index];
}
