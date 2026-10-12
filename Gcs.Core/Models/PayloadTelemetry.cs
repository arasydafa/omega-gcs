namespace Gcs.Core.Models;

/// <summary>
/// Payload frame, used for both SP1 (split[19..25]) and SP2 (split[26..32]).
/// </summary>
public sealed record PayloadTelemetry
{
    public int TeamId { get; init; }

    /// <summary>Mission clock, e.g. "15:00:10".</summary>
    public string MissionTime { get; init; } = string.Empty;

    public int PacketCount { get; init; }

    /// <summary>"SP1" / "SP2" (base variable comments say "S1"/"S2").</summary>
    public string PacketType { get; init; } = string.Empty;

    public double Altitude { get; init; }

    public double Temperature { get; init; }

    /// <summary>Always stored as an absolute value, matching base Form1.cs.</summary>
    public double RotationRate { get; init; }
}
