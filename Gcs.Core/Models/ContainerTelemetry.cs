namespace Gcs.Core.Models;

/// <summary>
/// Container (C) telemetry frame. Field order mirrors the legacy WinForms parser
/// (base repo: Form1.cs <c>CheckTelemetryData</c>) which maps split[0..18].
/// </summary>
public sealed record ContainerTelemetry
{
    public int TeamId { get; init; }

    /// <summary>Mission clock, e.g. "15:00:10".</summary>
    public string MissionTime { get; init; } = string.Empty;

    public int PacketCount { get; init; }

    /// <summary>"C" for container frames.</summary>
    public string PacketType { get; init; } = string.Empty;

    /// <summary>"F" flight / "S" simulation.</summary>
    public string Mode { get; init; } = string.Empty;

    /// <summary>"R" released / "N" not released.</summary>
    public string Sp1Released { get; init; } = string.Empty;

    /// <summary>"R" released / "N" not released.</summary>
    public string Sp2Released { get; init; } = string.Empty;

    public double Altitude { get; init; }

    public double Temperature { get; init; }

    public double Voltage { get; init; }

    /// <summary>GPS clock, e.g. "03:00:10".</summary>
    public string GpsTime { get; init; } = string.Empty;

    /// <summary>split[11] — the legacy GUI never assigned this, so its map marker stayed at 0,0.</summary>
    public double Latitude { get; init; }

    /// <summary>split[12] — see <see cref="Latitude"/>.</summary>
    public double Longitude { get; init; }

    public double GpsAltitude { get; init; }

    public int GpsSatellites { get; init; }

    public string SoftwareState { get; init; } = string.Empty;

    public int Sp1PacketCount { get; init; }

    public int Sp2PacketCount { get; init; }

    public string CmdEcho { get; init; } = string.Empty;

    /// <summary>
    /// Profile-declared custom fields in wire order (empty for the legacy frame, which
    /// binds only canonical fields).
    /// </summary>
    public IReadOnlyList<CustomFieldValue> CustomFields { get; init; } = Array.Empty<CustomFieldValue>();
}
