namespace Gcs.Core.Models;

/// <summary>
/// One fully parsed telemetry frame plus the raw material it was built from.
///
/// Topology is profile-driven: the container block is always present, and
/// <see cref="Payloads"/> carries one entry per payload block the mission profile
/// declares (zero for a container-only wire format, N for a multi-payload one).
/// </summary>
public sealed record TelemetryPacket
{
    public required ContainerTelemetry Container { get; init; }

    /// <summary>Name of the profile stream this frame belongs to; null for single-frame profiles.</summary>
    public string? Stream { get; init; }

    /// <summary>
    /// False for the second and later streams: they are recorded and shown as streams,
    /// but do not drive the main readouts, which follow one vehicle.
    /// </summary>
    public bool IsPrimary { get; init; } = true;

    /// <summary>Whether the map and the recorded track take their position from this frame.</summary>
    public bool SuppliesPosition { get; init; } = true;

    /// <summary>Every declared value of a stream frame, in wire order.</summary>
    public IReadOnlyList<StreamValue> Values { get; init; } = Array.Empty<StreamValue>();

    /// <summary>Stream values by role; a blank or unbound role is absent.</summary>
    public IReadOnlyDictionary<string, StreamValue> Roles { get; init; } =
        new Dictionary<string, StreamValue>();

    /// <summary>
    /// Whether this frame really carries a role. Consumers must ask before reading the
    /// matching <see cref="Container"/> property, which is 0 or empty when absent.
    /// Single-frame profiles answer through their schema, so they always say yes here.
    /// </summary>
    public bool Has(string role) => Stream is null || Roles.ContainsKey(role);

    /// <summary>Payload blocks in profile order; empty when the wire format has none.</summary>
    public IReadOnlyList<PayloadTelemetry> Payloads { get; init; } = Array.Empty<PayloadTelemetry>();

    /// <summary>The line as received, after line terminators were stripped.</summary>
    public required string RawLine { get; init; }

    /// <summary>The individual fields, in wire order (33 entries for the canonical format).</summary>
    public required IReadOnlyList<string> RawFields { get; init; }

    /// <summary>
    /// Link or local replay. Defaults to <see cref="TelemetryOrigin.Link"/> because the
    /// parser only knows the line; the service that receives it stamps the real origin.
    /// </summary>
    public TelemetryOrigin Origin { get; init; } = TelemetryOrigin.Link;

    public DateTimeOffset ReceivedAt { get; init; } = DateTimeOffset.UtcNow;
}
