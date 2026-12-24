using System.Text;
using Gcs.Logging;

namespace Gcs.Simulation;

/// <summary>
/// Loads a telemetry CSV file for grid display and replay.
///
/// Port of the two legacy entry points in base Form1.cs:
/// <list type="bullet">
/// <item><c>BindData</c> (line 601): row 0 of the file becomes the column headers.</item>
/// <item><c>SendCSV</c> (line 644): the first line is consumed as the header, lines
/// containing '#' are skipped, rows with an empty field are skipped, and the packet type
/// is taken from <c>values[3]</c>.</item>
/// </list>
///
/// The legacy skip rules apply to bare frame files. A file whose header (plus first data
/// row) matches the flight logs this app itself writes (FLIGHT_*.csv) loads in
/// <see cref="CsvFileLayout.ContainerLog"/> / <see cref="CsvFileLayout.PayloadLog"/>
/// instead: its rows are kept with their trailing comma and empty pad cells, quotes are
/// honoured, and it is read back in the encoding the logger wrote it with — so a recorded
/// flight can be replayed through the mission profile's field definitions.
///
/// Like the rest of the port, a bad file never throws: <see cref="Load"/> returns false
/// and the reason is surfaced through <see cref="LastError"/>.
/// </summary>
public sealed class CsvTelemetrySource
{
    private readonly List<string> _columns = new();
    private readonly List<CsvRow> _rows = new();

    /// <summary>Path of the last successfully loaded file.</summary>
    public string? FilePath { get; private set; }

    /// <summary>Last failure (missing file, unreadable file, malformed row), surfaced instead of thrown.</summary>
    public string? LastError { get; private set; }

    /// <summary>Header cells, ready to bind to a data grid.</summary>
    public IReadOnlyList<string> ColumnNames => _columns;

    /// <summary>The data rows that survived the load rules, in file order.</summary>
    public IReadOnlyList<CsvRow> Rows => _rows;

    /// <summary>Which file shape <see cref="Load"/> detected (header + first data row).</summary>
    public CsvFileLayout Layout { get; private set; } = CsvFileLayout.BareFrames;

    /// <summary>
    /// Column that holds the packet type: the header position of "Packet Type" for
    /// flight-log files, the legacy position 3 for bare frame files.
    /// </summary>
    public int PacketTypeColumn { get; private set; } = 3;

    /// <summary>Rows dropped because they contained '#' anywhere (base Form1.cs line 660).</summary>
    public int CommentRowsSkipped { get; private set; }

    /// <summary>
    /// Bare-file rows dropped because at least one field was the empty string (base
    /// Form1.cs line 664). This also drops blank lines, and it drops rows that end with a
    /// trailing comma — which is every row the legacy GUI itself writes to FLIGHT_*.csv;
    /// those files load as <see cref="CsvFileLayout.ContainerLog"/> instead, where the
    /// trailing comma is expected.
    /// </summary>
    public int IncompleteRowsSkipped { get; private set; }

    /// <summary>
    /// Reads <paramref name="path"/> into <see cref="ColumnNames"/> / <see cref="Rows"/>.
    /// Never throws.
    /// </summary>
    public bool Load(string? path)
    {
        Clear();

        if (string.IsNullOrWhiteSpace(path))
            return Fail("No CSV file selected.");

        try
        {
            if (!File.Exists(path))
                return Fail($"CSV file not found: {path}");

            string[] lines = ReadLines(path);
            if (lines.Length == 0 || (lines.Length == 1 && string.IsNullOrWhiteSpace(lines[0])))
                return Fail($"CSV file is empty: {path}");

            // A pressure profile has no header: every sample counts, including the first.
            if (PressureProfile.TryParse(lines, out IReadOnlyList<CsvRow> profile))
            {
                _columns.AddRange(profile[0].Fields.Count == 1
                    ? ["Pressure"]
                    : new[] { "Command", "Team", "Type", "Pressure" });
                _rows.AddRange(profile);
                FilePath = path;
                return true;
            }

            // Row 0 is the header, exactly like base Form1.cs BindData (line 615).
            string[] header = SplitCsvLine(lines[0]);
            _columns.AddRange(header);

            // Layout is decided from the header and the first data row together: the
            // GUI's own flight-log header also sits on top of generated bare frames
            // (the self-test demo file), and those must keep replaying as frames.
            DetectLayout(header, lines);

            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];

                if (line.Contains('#'))
                {
                    CommentRowsSkipped++;
                    continue;
                }

                string[] fields = SplitCsvLine(line);

                if (Layout != CsvFileLayout.BareFrames)
                {
                    // Flight-log rows: kept as they are — trailing comma and empty pad
                    // cells are part of the format (the rebuilder maps them later).
                    _rows.Add(new CsvRow(line, fields, line, PacketTypeColumn));
                    continue;
                }

                if (Array.IndexOf(fields, string.Empty) >= 0)
                {
                    IncompleteRowsSkipped++;
                    continue;
                }

                if (fields.Length < 4)
                {
                    // The legacy SendCSV read values[3] inside its one big try block, so a
                    // short row aborted the whole import (base Form1.cs line 666). Match it.
                    Clear();
                    return Fail($"Row {i + 1} has no packet-type column: '{line}'");
                }

                _rows.Add(new CsvRow(line, fields));
            }

            FilePath = path;
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            Clear();
            return Fail($"Cannot read CSV file: {ex.Message}");
        }
    }

    /// <summary>
    /// Splits one CSV line with RFC 4180 quotes honoured: a quote opens a quoted cell
    /// only at the start of a cell and <c>""</c> is a literal quote. Lines without
    /// quotes split exactly like <c>string.Split(',')</c>, so bare frame files are
    /// unaffected.
    /// </summary>
    public static string[] SplitCsvLine(string line)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    cell.Append(c);
                }
            }
            else if (c == '"' && cell.Length == 0)
            {
                quoted = true;
            }
            else if (c == ',')
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        cells.Add(cell.ToString());
        return cells.ToArray();
    }

    /// <summary>Drops everything loaded so far (including <see cref="LastError"/>).</summary>
    public void Clear()
    {
        FilePath = null;
        _columns.Clear();
        _rows.Clear();
        CommentRowsSkipped = 0;
        IncompleteRowsSkipped = 0;
        Layout = CsvFileLayout.BareFrames;
        PacketTypeColumn = 3;
        LastError = null;
    }

    private void DetectLayout(string[] header, string[] lines)
    {
        Layout = CsvFileLayout.BareFrames;
        PacketTypeColumn = 3;

        string[] cell = header.Select(c => c.Trim()).ToArray();
        bool flightLogHeader =
            cell.Length >= 5
            && IsHeaderCell(cell[0], "Team ID")
            && IsHeaderCell(cell[1], "Mission Time")
            && IsHeaderCell(cell[2], "Packet Count")
            && IsHeaderCell(cell[3], "Packet Type");

        if (!flightLogHeader)
            return;

        CsvFileLayout kind = cell[4] switch
        {
            var c when IsHeaderCell(c, "Mode") => CsvFileLayout.ContainerLog,
            var c when IsHeaderCell(c, "SP Altitude") => CsvFileLayout.PayloadLog,
            _ => CsvFileLayout.BareFrames,
        };

        if (kind == CsvFileLayout.BareFrames)
            return;

        // The header alone is not enough: generated files reuse the flight-log header
        // over bare frames. Only when the first data row has the header's width does
        // the file count as a log (the header-only case has nothing to check).
        if (lines.Length > 1)
        {
            string[] first = SplitCsvLine(lines[1]);
            int width = first.Length;
            if (width > 0 && first[width - 1].Length == 0)
                width--; // legacy trailing comma

            if (width != _columns.Count)
                return;
        }

        Layout = kind;
        for (int i = 0; i < header.Length; i++)
        {
            if (IsHeaderCell(header[i].Trim(), "Packet Type"))
            {
                PacketTypeColumn = i;
                return;
            }
        }
    }

    /// <summary>Case-insensitive cell match: hand-edited headers keep working.</summary>
    private static bool IsHeaderCell(string cell, string expected)
        => string.Equals(cell, expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads the file as text: UTF-8 when there is a BOM or the bytes decode strictly
    /// (the generated/ASCII files), Windows-1252 otherwise — the encoding
    /// <c>TelemetryCsvLogger</c> writes the flight logs with.
    /// </summary>
    private static string[] ReadLines(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string text;

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            text = new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
        }
        else
        {
            try
            {
                text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                text = Cp1252.Instance.GetString(bytes);
            }
        }

        using var reader = new StringReader(text);
        var lines = new List<string>();
        string? line;
        while ((line = reader.ReadLine()) is not null)
            lines.Add(line);

        return lines.ToArray();
    }

    private bool Fail(string message)
    {
        LastError = message;
        return false;
    }
}
