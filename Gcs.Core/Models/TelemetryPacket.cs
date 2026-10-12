namespace Gcs.Core.Models;

/// <summary>
/// One fully parsed telemetry frame plus the raw material it was built from.
/// </summary>
public sealed record TelemetryPacket
{
    public required ContainerTelemetry Container { get; init; }

    public required PayloadTelemetry Sp1 { get; init; }

    public required PayloadTelemetry Sp2 { get; init; }

    /// <summary>The line as received, after line terminators were stripped.</summary>
    public required string RawLine { get; init; }

    /// <summary>The individual fields, in wire order (33 entries for the canonical format).</summary>
    public required IReadOnlyList<string> RawFields { get; init; }

    public DateTimeOffset ReceivedAt { get; init; } = DateTimeOffset.UtcNow;
}
