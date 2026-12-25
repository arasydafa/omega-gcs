using System.Text.Json.Serialization;
using Gcs.Transport.Links;
using Gcs.Transport.Mqtt;
using Gcs.Transport.Serial;

namespace Gcs.Transport.Settings;

/// <summary>
/// Root of appsettings.json: everything the app remembers between runs.
/// Lives next to the transport options because that is what needs persisting
/// (broker, credentials, serial port); the WPF layer only reads/writes it.
/// </summary>
public sealed record AppSettings
{
    /// <summary>
    /// Station team id used for the MQTT topic, the CSV file names and the command
    /// templates. Null means a mission-agnostic station: no team segment in commands,
    /// session-stamped log names and the team-less MQTT topic.
    /// </summary>
    public int? TeamId { get; init; }

    /// <summary>Cosmetic team label shown in the UI; not used in file names or topics.</summary>
    public string TeamName { get; init; } = string.Empty;

    public SerialPortOptions Serial { get; init; } = new();

    /// <summary>Which link carries telemetry: serial (default), tcp or udp.</summary>
    public LinkOptions Link { get; init; } = new();

    /// <summary>
    /// Optional lower-priority link. LinkManager opens it when the primary cannot open or
    /// faults. Null means no backup. The settings UI configures a TCP backup; the model
    /// accepts any non-serial LinkOptions.
    /// </summary>
    public LinkOptions? BackupLink { get; init; }

    /// <summary>Open the saved link when the station starts; off for a deliberate cold start.</summary>
    public bool AutoConnect { get; init; }

    /// <summary>Retry the last link after a fault until the operator disconnects.</summary>
    public bool AutoReconnect { get; init; } = true;

    /// <summary>
    /// Restart an open but silent link after this many seconds without an accepted
    /// telemetry frame. 0 disables the watchdog (a link fault can still reconnect).
    /// A radio can die while the serial port or TCP socket stays open, so fault-driven
    /// reconnect alone is not enough in the field.
    /// </summary>
    public int SilentLinkTimeoutSeconds { get; init; } = 15;

    /// <summary>A raster MBTiles file for use without an internet connection; empty means none.</summary>
    public string OfflineMapPath { get; init; } = string.Empty;

    /// <summary>Readout tiles chosen on Operate, by mission profile name.</summary>
    public IReadOnlyDictionary<string, string[]> Readouts { get; init; } = new Dictionary<string, string[]>();

    /// <summary>Optional manual GCS latitude; both coordinates are required to use it.</summary>
    public double? GcsLatitude { get; init; }

    /// <summary>Optional manual GCS longitude; both coordinates are required to use it.</summary>
    public double? GcsLongitude { get; init; }

    /// <summary>Optional radial geofence around the GCS in metres; 0 disables it.</summary>
    public double GeofenceRadiusMeters { get; init; }

    public MqttOptions Mqtt { get; init; } = new();

    /// <summary>
    /// The operator's MapTiler API key. Empty keeps the Google map. Encrypted on disk.
    /// </summary>
    public string MapTilerKey { get; init; } = string.Empty;

    /// <summary>
    /// Full path of the mission profile the operator picked in the Config workspace.
    /// Null (the default) means the classic resolution: mission-profile.json next to
    /// the executable, else the built-in legacy profile.
    /// </summary>
    public string? ProfilePath { get; init; }

    /// <summary>
    /// UI palette picked up on the next start: "light" (default) or "dark". A string
    /// rather than a flag so a hand-edited or older file falls back to light instead
    /// of failing; <see cref="Normalized"/> enforces the two accepted values.
    /// </summary>
    public string Theme { get; init; } = "light";

    /// <summary>Operator-facing units: "metric" (default) or "imperial". Logs stay metric.</summary>
    public string Units { get; init; } = Gcs.Core.Units.Units.MetricSetting;

    /// <summary>
    /// Single source of truth for the team id: forces <see cref="MqttOptions.TeamId"/> to
    /// match <see cref="TeamId"/> so the topic can never drift from the rest of the app.
    /// </summary>
    [JsonIgnore]
    public MqttOptions EffectiveMqtt
        => Mqtt.TeamId == TeamId ? Mqtt : Mqtt with { TeamId = TeamId };

    /// <summary>Auto-derived MQTT topic: teams/{TeamId}, or the team-less station topic.</summary>
    [JsonIgnore]
    public string MqttTopic => EffectiveMqtt.Topic;

    /// <summary>Clamps values the UI may have left in a bad state. Never throws.</summary>
    public AppSettings Normalized()
    {
        var teamId = TeamId is > 0 ? TeamId : null;
        var mqtt = Mqtt.TeamId == teamId ? Mqtt : Mqtt with { TeamId = teamId };
        mqtt = mqtt with
        {
            Port = mqtt.Port is > 0 and <= 65535 ? mqtt.Port : 1883,
            Host = string.IsNullOrWhiteSpace(mqtt.Host) ? "broker.hivemq.com" : mqtt.Host.Trim(),
        };
        var serial = Serial with
        {
            BaudRate = SerialPortOptions.StandardBaudRates.Contains(Serial.BaudRate)
                ? Serial.BaudRate
                : 115200,
            PortName = Serial.PortName.Trim(),
        };
        LinkOptions? backup = BackupLink?.Normalized();
        if (backup is not null && backup.IsSerial)
            backup = null;
        var theme = Theme is not null
            && string.Equals(Theme.Trim(), "dark", StringComparison.OrdinalIgnoreCase)
                ? "dark"
                : "light";
        var units = Gcs.Core.Units.Units.FromSetting(Units);
        double geofence = GeofenceRadiusMeters is > 0 and <= 1_000_000
            ? GeofenceRadiusMeters
            : 0;
        double? gcsLatitude = GcsLatitude is >= -90 and <= 90 ? GcsLatitude : null;
        double? gcsLongitude = GcsLongitude is >= -180 and <= 180 ? GcsLongitude : null;
        if (gcsLatitude is null || gcsLongitude is null)
        {
            gcsLatitude = null;
            gcsLongitude = null;
        }

        // 0 means "watchdog off"; any other value is clamped to a useful field range.
        int silentTimeout = SilentLinkTimeoutSeconds <= 0
            ? 0
            : Math.Clamp(SilentLinkTimeoutSeconds, 5, 3600);

        return this with
        {
            MapTilerKey = MapTilerKey?.Trim() ?? string.Empty,
            TeamId = teamId,
            TeamName = TeamName.Trim(),
            ProfilePath = string.IsNullOrWhiteSpace(ProfilePath) ? null : ProfilePath.Trim(),
            Theme = theme,
            Units = Gcs.Core.Units.Units.ToSetting(units),
            GcsLatitude = gcsLatitude,
            GcsLongitude = gcsLongitude,
            GeofenceRadiusMeters = geofence,
            SilentLinkTimeoutSeconds = silentTimeout,
            Mqtt = mqtt,
            Serial = serial,
            Link = Link.Normalized(),
            BackupLink = backup,
        };
    }

}
