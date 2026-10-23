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
