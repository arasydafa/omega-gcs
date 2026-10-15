namespace Gcs.Core.Models;

/// <summary>
/// One payload frame. The same model covers every payload block of the mission
/// profile: the legacy wire carries two (split[19..25] and split[26..32]), a profile
/// may declare zero or many.
/// </summary>
public sealed record PayloadTelemetry
{
    /// <summary>Profile block name this payload came from, e.g. "sp1" or "science".</summary>
    public string Block { get; init; } = string.Empty;

    public int TeamId { get; init; }

    /// <summary>Mission clock, e.g. "15:00:10".</summary>
    public string MissionTime { get; init; } = string.Empty;

    public int PacketCount { get; init; }

    /// <summary>Wire packet type, e.g. "SP1" / "SP2" (base variable comments say "S1"/"S2").</summary>
    public string PacketType { get; init; } = string.Empty;

    public double Altitude { get; init; }

    public double Temperature { get; init; }

    /// <summary>Always stored as an absolute value, matching base Form1.cs.</summary>
    public double RotationRate { get; init; }

    /// <summary>
    /// Profile-declared custom fields of this block in wire order (empty for the
    /// legacy payload, which binds only canonical fields).
    /// </summary>
    public IReadOnlyList<CustomFieldValue> CustomFields { get; init; } = Array.Empty<CustomFieldValue>();
}
