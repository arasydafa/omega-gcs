using System.Globalization;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using Gcs.Logging;

namespace Gcs.Simulation;

/// <summary>
/// Turns imported flight logs (FLIGHT_*_C.csv plus its payload siblings) into wire
/// frames the mission profile understands — "replay matching the field definitions".
///
/// Every CSV column is matched to a field definition: the operator's display label (or
/// wire name) first, then the canonical flight-log column names the logger writes. The
/// matched cell is written back into the frame position, envelope, delimiter and scale
/// the profile declares, so a recorded flight replays through the normal parse pipeline
/// exactly like a live frame — custom fields, remapped positions and non-comma
/// delimiters included.
///
/// Rows that cannot fill every numeric field the profile binds (missing payload rows,
/// non-numeric cells) are skipped instead of emitted as frames the parser would reject.
///
/// Bare frame files never reach this class: their rows already are wire frames and stay
/// on the raw-line path untouched.
/// </summary>
public static class LogFrameRebuilder
{
    /// <summary>
    /// Canonical flight-log column header → profile field name (both the container log
    /// and the payload logs use these names for their fixed columns; the payload
    /// alternatives simply never occur in a file of the other block).
    /// </summary>
    private static readonly (string Header, string Field)[] CanonicalColumns =
    [
        ("Team ID", "teamId"),
        ("Mission Time", "missionTime"),
        ("Packet Count", "packetCount"),
        ("Packet Type", "packetType"),
        ("Mode", "mode"),
        ("SP1 Released", "sp1Released"),
        ("SP2 Released", "sp2Released"),
        ("Altitude", "altitude"),
        ("Temperature", "temperature"),
        ("Voltage", "voltage"),
        ("GPS Time", "gpsTime"),
        ("GPS Latitude", "latitude"),
        ("GPS Longitude", "longitude"),
        ("GPS Altitude", "gpsAltitude"),
        ("GPS Satellites", "gpsSatellites"),
        ("Software State", "softwareState"),
        ("SP1 Packet Count", "sp1PacketCount"),
        ("SP2 Packet Count", "sp2PacketCount"),
        ("CMD Echo", "cmdEcho"),
        ("SP Altitude", "altitude"),
        ("SP Temperature", "temperature"),
        ("SP Rotation Rate", "rotationRate"),
    ];

    /// <summary>
    /// Rebuilds one replayable wire frame per container-log row. <paramref name="container"/>
    /// must be loaded and of layout <see cref="CsvFileLayout.ContainerLog"/>; the payload
    /// logs are discovered from the container file name (FLIGHT_2722_C.csv →
    /// FLIGHT_2722_SP1.csv …) and joined row by row.
    /// </summary>
    public static ReplayRebuildResult Rebuild(
        CsvTelemetrySource container,
        MissionProfile profile,
        string containerPath)
    {
        if (container.Layout == CsvFileLayout.PayloadLog)
        {
            return new ReplayRebuildResult
            {
                Error =
                    $"Import the container log (…_C.csv); its payload logs join it automatically — "
                    + $"'{Path.GetFileName(containerPath)}' is a payload log.",
            };
        }

        if (container.Layout == CsvFileLayout.BareFrames)
        {
            return new ReplayRebuildResult
            {
                Error = $"'{Path.GetFileName(containerPath)}' has no flight-log header; "
                    + "bare frame files replay exactly as they are.",
            };
        }

        // ----- payload siblings -------------------------------------------------
        var payloadSources = new List<CsvTelemetrySource>(profile.Payloads.Count);
        string containerFolder = Path.GetDirectoryName(Path.GetFullPath(containerPath))
            ?? AppContext.BaseDirectory;

        for (int i = 0; i < profile.Payloads.Count; i++)
        {
            string? name = CsvLogOptions.PayloadFileName(Path.GetFileName(containerPath), i);
            if (name is null)
            {
                return new ReplayRebuildResult
                {
                    Error =
                        $"Cannot derive payload logs from '{Path.GetFileName(containerPath)}'; "
                        + "expected a …_C.csv flight log.",
                };
            }

            var source = new CsvTelemetrySource();
            if (!source.Load(Path.Combine(containerFolder, name)))
            {
                return new ReplayRebuildResult
                {
                    Error = $"Payload log '{name}': {source.LastError}",
                };
            }

            if (source.Layout != CsvFileLayout.PayloadLog)
            {
                return new ReplayRebuildResult
                {
                    Error = $"Payload log '{name}' does not carry a flight-log header.",
                };
            }

            payloadSources.Add(source);
        }

        // ----- column → binding maps -------------------------------------------
        var schema = profile.ToTelemetrySchema();
        Dictionary<int, int> containerMap = MapColumns(container.ColumnNames, profile.Container);

        var payloadMaps = new List<Dictionary<int, int>>(payloadSources.Count);
        for (int i = 0; i < payloadSources.Count; i++)
            payloadMaps.Add(MapColumns(payloadSources[i].ColumnNames, profile.Payloads[i].Fields));

        ParserOptions options = profile.ToParserOptions();
        int width = Math.Max(schema.MaxIndex + 1, options.RequireFieldCount);
        string delimiterText = string.IsNullOrEmpty(profile.Wire.Delimiter)
            ? ","
            : profile.Wire.Delimiter;
        char delimiter = delimiterText[0];

        var rows = new List<CsvRow>(container.Rows.Count);
        int skipped = 0;

        for (int r = 0; r < container.Rows.Count; r++)
        {
            CsvRow containerRow = container.Rows[r];
            var slots = new string[width];
            Array.Fill(slots, string.Empty);

            bool complete = FillBlock(
                slots, profile.Container, containerRow.Fields, containerMap, schema.Container);

            for (int b = 0; complete && b < payloadSources.Count; b++)
            {
                // The payload logs are written in lockstep with the container log; a
                // shorter one means the row cannot be rebuilt as a full frame.
                if (r >= payloadSources[b].Rows.Count)
                {
                    complete = false;
                    break;
                }

                complete = FillBlock(
                    slots,
                    profile.Payloads[b].Fields,
                    payloadSources[b].Rows[r].Fields,
                    payloadMaps[b],
                    schema.Payloads[b].Fields);
            }

            if (!complete)
            {
                skipped++;
                continue;
            }

            string line = profile.Wire.Header
                + string.Join(delimiter, slots)
                + profile.Wire.Footer;

            rows.Add(new CsvRow(containerRow.RawLine, containerRow.Fields, line, container.PacketTypeColumn));
        }

        if (rows.Count == 0)
        {
            return new ReplayRebuildResult
            {
                SkippedRows = skipped,
                Error = skipped > 0
                    ? $"No replayable rows: {skipped} row(s) did not match the profile's field "
                        + "definitions (missing, non-numeric, or short payload rows)."
                    : $"The flight log has no data rows: {Path.GetFileName(containerPath)}",
            };
        }

        return new ReplayRebuildResult { Rows = rows, SkippedRows = skipped };
    }

    /// <summary>
    /// Maps each binding of one block to its header column: the display label / wire
    /// name first (the profile's custom fields), then the canonical logger names.
    /// A column is claimed at most once — the first binding wins.
    /// </summary>
    internal static Dictionary<int, int> MapColumns(
        IReadOnlyList<string> header,
        IReadOnlyList<FieldBinding> bindings)
    {
        string[] cells = header.Select(c => c.Trim()).ToArray();
        var map = new Dictionary<int, int>();
        var used = new HashSet<int>();

        for (int b = 0; b < bindings.Count; b++)
        {
            int col = IndexOfCell(cells, bindings[b].DisplayLabel());

            if (col < 0)
            {
                foreach ((string head, string field) in CanonicalColumns)
                {
                    if (!string.Equals(field, bindings[b].Field, StringComparison.Ordinal))
                        continue;

                    col = IndexOfCell(cells, head);
                    if (col >= 0)
                        break;
                }
            }

            if (col >= 0 && used.Add(col))
                map[b] = col;
        }

        return map;
    }

    /// <summary>Case-insensitive header lookup: hand-edited columns keep working.</summary>
    private static int IndexOfCell(string[] cells, string name)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            if (string.Equals(cells[i], name, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    /// <summary>
    /// Fills the frame slots of one block from a row. Returns false when a bound
    /// numeric field has no usable cell — such a row is skipped rather than replayed
    /// into a frame the parser would reject. Log cells carry canonical values, so a
    /// binding with a scale writes the wire value back (canonical / scale).
    /// </summary>
    private static bool FillBlock(
        string[] slots,
        IReadOnlyList<FieldBinding> bindings,
        IReadOnlyList<string> cells,
        Dictionary<int, int> map,
        IReadOnlyList<SchemaField> fields)
    {
        for (int b = 0; b < bindings.Count; b++)
        {
            SchemaField field = fields[b];
            string value = map.TryGetValue(b, out int col) && col < cells.Count
                ? cells[col]
                : string.Empty;

            FieldKind kind = field.Kind ?? TelemetrySchema.KindOf(field.Name);
            switch (kind)
            {
                case FieldKind.Int:
                {
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                        return false;

                    if (field.Scale is not (0.0 or 1.0))
                    {
                        value = (number / field.Scale).ToString("R", CultureInfo.InvariantCulture);
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                            return false;
                    }

                    slots[field.Index] = value;
                    break;
                }

                case FieldKind.Double:
                {
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
                        return false;

                    if (field.Scale is not (0.0 or 1.0))
                        value = (number / field.Scale).ToString("R", CultureInfo.InvariantCulture);

                    slots[field.Index] = value;
                    break;
                }

                default:
                    slots[field.Index] = value;
                    break;
            }
        }

        return true;
    }
}

/// <summary>Outcome of one <see cref="LogFrameRebuilder.Rebuild"/> pass.</summary>
public sealed record ReplayRebuildResult
{
    /// <summary>The rebuilt rows to replay; empty when <see cref="Error"/> is set.</summary>
    public IReadOnlyList<CsvRow> Rows { get; init; } = Array.Empty<CsvRow>();

    /// <summary>Why nothing (or this file) could be rebuilt; null on success.</summary>
    public string? Error { get; init; }

    /// <summary>Container rows skipped because the frame could not be filled completely.</summary>
    public int SkippedRows { get; init; }
}
