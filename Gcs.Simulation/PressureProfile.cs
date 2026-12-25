using System.Globalization;

namespace Gcs.Simulation;

/// <summary>
/// What may go on the wire as a simulated pressure, and the two file shapes a pressure
/// profile comes in: one value per line, or a command line such as
/// <c>CMD,$,SIMP,101325</c>. Anything else in the packet-type column (a telemetry file
/// replayed by mistake) is never a pressure and is never transmitted.
/// </summary>
public static class PressureProfile
{
    /// <summary>Lowest value accepted as a barometric pressure in pascals (about 30 km up).</summary>
    public const double MinPascals = 1_000;

    /// <summary>Highest value accepted as a barometric pressure in pascals.</summary>
    public const double MaxPascals = 120_000;

    public static bool IsPressure(string? value)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double pascals)
            && pascals >= MinPascals
            && pascals <= MaxPascals;

    /// <summary>
    /// Reads <paramref name="lines"/> as a pressure profile. Succeeds only when every
    /// line that is not blank and not a <c>#</c> comment is a pressure line, so a
    /// telemetry file or a flight log is never mistaken for one.
    /// </summary>
    public static bool TryParse(IReadOnlyList<string> lines, out IReadOnlyList<CsvRow> rows)
    {
        var parsed = new List<CsvRow>();
        rows = parsed;

        foreach (string line in lines)
        {
            int comment = line.IndexOf('#');
            string content = (comment < 0 ? line : line[..comment]).Trim();
            if (content.Length == 0)
                continue;

            string[] cells = content.Split(',').Select(cell => cell.Trim()).ToArray();
            int valueIndex;
            if (cells.Length == 1)
                valueIndex = 0;
            else if (cells.Length == 4
                && cells[0].Equals("CMD", StringComparison.OrdinalIgnoreCase)
                && cells[2].Equals("SIMP", StringComparison.OrdinalIgnoreCase))
                valueIndex = 3;
            else
                return false;

            if (!IsPressure(cells[valueIndex]))
                return false;

            parsed.Add(new CsvRow(content, cells, content, valueIndex));
        }

        return parsed.Count > 0;
    }
}
