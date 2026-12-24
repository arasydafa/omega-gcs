using System.Collections.ObjectModel;

namespace Gcs.Core.Parsing;

/// <summary>Semantic type of a canonical telemetry field (drives conversion).</summary>
public enum FieldKind
{
    /// <summary>Carried verbatim (times, mode letters, states, echo strings).</summary>
    Text,

    /// <summary>Parsed as an integer with the invariant culture.</summary>
    Int,

    /// <summary>Parsed as a double with the invariant culture.</summary>
    Double,
}

/// <summary>One canonical field bound to a frame position.</summary>
public sealed class SchemaField
{
    /// <summary>Canonical name, e.g. "altitude" or "rotationRate".</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Absolute zero-based index within the split frame.</summary>
    public int Index { get; init; }

    /// <summary>Wire unit to canonical unit factor (e.g. 0.01 for centimetres to metres).</summary>
    public double Scale { get; init; } = 1.0;

    /// <summary>
    /// Explicit wire type for this binding (custom fields declare theirs in the
    /// profile). Null falls back to <see cref="TelemetrySchema.KindOf"/> — the
    /// canonical kind, or text for names the schema does not know.
    /// </summary>
    public FieldKind? Kind { get; init; }
}

/// <summary>A payload block bound by absolute field positions.</summary>
public sealed class PayloadSchema
{
    /// <summary>Unique block name from the mission profile (e.g. "sp1" or any custom name).</summary>
    public string Name { get; init; } = string.Empty;

    public IReadOnlyList<SchemaField> Fields { get; init; } = Array.Empty<SchemaField>();
}

/// <summary>
/// Field layout of a telemetry wire format: canonical field name to frame position,
/// plus optional unit scaling. The <see cref="Legacy"/> instance reproduces the reference
/// firmware frame exactly (33 fields, team at 0, container GPS at 11/12, payloads at
/// 19..25 and 26..32); other mission profiles bind the same canonical names to whatever
/// positions their firmware uses, so the rest of the app stays format-agnostic.
/// </summary>
public sealed class TelemetrySchema
{
    /// <summary>Packet kinds with their own layouts; empty means the single container frame.</summary>
    public IReadOnlyList<StreamDefinition> Streams { get; init; } = Array.Empty<StreamDefinition>();

    /// <summary>The stream the map and track follow; null if none declares a position.</summary>
    public string? PositionStream { get; init; }

    /// <summary>Canonical container field names (the whole <c>ContainerTelemetry</c> model).</summary>
    public static IReadOnlyList<string> ContainerFieldNames { get; } =
        new ReadOnlyCollection<string>(new List<string>
        {
            "teamId", "missionTime", "packetCount", "packetType", "mode",
            "sp1Released", "sp2Released", "altitude", "temperature", "voltage",
            "gpsTime", "latitude", "longitude", "gpsAltitude", "gpsSatellites",
            "softwareState", "sp1PacketCount", "sp2PacketCount", "cmdEcho",
        });

    /// <summary>Canonical payload field names (the whole <c>PayloadTelemetry</c> model).</summary>
    public static IReadOnlyList<string> PayloadFieldNames { get; } =
        new ReadOnlyCollection<string>(new List<string>
        {
            "teamId", "missionTime", "packetCount", "packetType",
            "altitude", "temperature", "rotationRate",
        });

    private static readonly HashSet<string> ContainerNames =
        new(ContainerFieldNames, StringComparer.Ordinal);

    private static readonly HashSet<string> PayloadNames =
        new(PayloadFieldNames, StringComparer.Ordinal);

    private static readonly Dictionary<string, FieldKind> Kinds = new(StringComparer.Ordinal)
    {
        ["teamId"] = FieldKind.Int,
        ["packetCount"] = FieldKind.Int,
        ["gpsSatellites"] = FieldKind.Int,
        ["sp1PacketCount"] = FieldKind.Int,
        ["sp2PacketCount"] = FieldKind.Int,
        ["altitude"] = FieldKind.Double,
        ["temperature"] = FieldKind.Double,
        ["voltage"] = FieldKind.Double,
        ["latitude"] = FieldKind.Double,
        ["longitude"] = FieldKind.Double,
        ["gpsAltitude"] = FieldKind.Double,
        ["rotationRate"] = FieldKind.Double,
    };

    /// <summary>
    /// Reference firmware layout, in frame order. The default when no mission profile
    /// overrides it, and the parity anchor for the legacy WinForms parser.
    /// </summary>
    public static TelemetrySchema Legacy { get; } = new();

    /// <summary>Container bindings (index order).</summary>
    public IReadOnlyList<SchemaField> Container { get; init; } =
        new ReadOnlyCollection<SchemaField>(new List<SchemaField>
        {
            new() { Name = "teamId", Index = 0 },
            new() { Name = "missionTime", Index = 1 },
            new() { Name = "packetCount", Index = 2 },
            new() { Name = "packetType", Index = 3 },
            new() { Name = "mode", Index = 4 },
            new() { Name = "sp1Released", Index = 5 },
            new() { Name = "sp2Released", Index = 6 },
            new() { Name = "altitude", Index = 7 },
            new() { Name = "temperature", Index = 8 },
            new() { Name = "voltage", Index = 9 },
            new() { Name = "gpsTime", Index = 10 },
            new() { Name = "latitude", Index = 11 },
            new() { Name = "longitude", Index = 12 },
            new() { Name = "gpsAltitude", Index = 13 },
            new() { Name = "gpsSatellites", Index = 14 },
            new() { Name = "softwareState", Index = 15 },
            new() { Name = "sp1PacketCount", Index = 16 },
            new() { Name = "sp2PacketCount", Index = 17 },
            new() { Name = "cmdEcho", Index = 18 },
        });

    /// <summary>Payload blocks in profile order (the reference frame binds sp1 then sp2).</summary>
    public IReadOnlyList<PayloadSchema> Payloads { get; init; } =
        new ReadOnlyCollection<PayloadSchema>(new List<PayloadSchema>
        {
            new()
            {
                Name = "sp1",
                Fields = new ReadOnlyCollection<SchemaField>(new List<SchemaField>
                {
                    new() { Name = "teamId", Index = 19 },
                    new() { Name = "missionTime", Index = 20 },
                    new() { Name = "packetCount", Index = 21 },
                    new() { Name = "packetType", Index = 22 },
                    new() { Name = "altitude", Index = 23 },
                    new() { Name = "temperature", Index = 24 },
                    new() { Name = "rotationRate", Index = 25 },
                }),
            },
            new()
            {
                Name = "sp2",
                Fields = new ReadOnlyCollection<SchemaField>(new List<SchemaField>
                {
                    new() { Name = "teamId", Index = 26 },
                    new() { Name = "missionTime", Index = 27 },
                    new() { Name = "packetCount", Index = 28 },
                    new() { Name = "packetType", Index = 29 },
                    new() { Name = "altitude", Index = 30 },
                    new() { Name = "temperature", Index = 31 },
                    new() { Name = "rotationRate", Index = 32 },
                }),
            },
        });

    /// <summary>Highest bound index in the schema; frames shorter than this cannot exist.</summary>
    public int MaxIndex
    {
        get
        {
            int max = -1;

            foreach (SchemaField bound in Container)
                max = Math.Max(max, bound.Index);

            foreach (PayloadSchema block in Payloads)
            {
                foreach (SchemaField bound in block.Fields)
                    max = Math.Max(max, bound.Index);
            }

            return max;
        }
    }

    /// <summary>True when the schema binds the given canonical container field.</summary>
    public bool HasContainerField(string name)
        => Container.Any(field => string.Equals(field.Name, name, StringComparison.Ordinal));

    /// <summary>True when a payload block with the given name is bound.</summary>
    public bool HasPayloadBlock(string name)
        => Payloads.Any(block => string.Equals(block.Name, name, StringComparison.Ordinal));

    /// <summary>Semantic type of a canonical field; unknown names behave as text.</summary>
    public static FieldKind KindOf(string name)
        => Kinds.TryGetValue(name, out FieldKind kind) ? kind : FieldKind.Text;

    /// <summary>True when <paramref name="name"/> is a canonical container field.</summary>
    public static bool IsKnownContainerField(string name) => ContainerNames.Contains(name);

    /// <summary>True when <paramref name="name"/> is a canonical payload field.</summary>
    public static bool IsKnownPayloadField(string name) => PayloadNames.Contains(name);
}
