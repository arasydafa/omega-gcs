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

    /// <summary>The data rows that survived the legacy skip rules, in file order.</summary>
    public IReadOnlyList<CsvRow> Rows => _rows;

    /// <summary>Rows dropped because they contained '#' anywhere (base Form1.cs line 660).</summary>
    public int CommentRowsSkipped { get; private set; }

    /// <summary>
    /// Rows dropped because at least one field was the empty string (base Form1.cs line
    /// 664). This also drops blank lines, and it drops rows that end with a trailing
    /// comma — which is every row the legacy GUI itself writes to FLIGHT_*.csv.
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

            string[] lines = File.ReadAllLines(path);
            if (lines.Length == 0 || (lines.Length == 1 && string.IsNullOrWhiteSpace(lines[0])))
                return Fail($"CSV file is empty: {path}");

            // Row 0 is the header, exactly like base Form1.cs BindData (line 615).
            string[] header = lines[0].Split(',');
            _columns.AddRange(header);

            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];

                if (line.Contains('#'))
                {
                    CommentRowsSkipped++;
                    continue;
                }

                string[] fields = line.Split(',');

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

    /// <summary>Drops everything loaded so far (including <see cref="LastError"/>).</summary>
    public void Clear()
    {
        FilePath = null;
        _columns.Clear();
        _rows.Clear();
        CommentRowsSkipped = 0;
        IncompleteRowsSkipped = 0;
        LastError = null;
    }

    private bool Fail(string message)
    {
        LastError = message;
        return false;
    }
}
