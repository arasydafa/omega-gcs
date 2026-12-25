using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Logging;
using Gcs.Core.Storage;
using Gcs.Transport.Links;
using Gcs.Transport.Mqtt;
using Gcs.Transport.Settings;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Settings window view model: team identity, the telemetry link (serial / TCP / UDP)
/// and the optional MQTT publishing. The MQTT topic is always derived from the team id
/// ("teams/{id}"), never typed by hand, and everything is persisted to appsettings.json
/// through <see cref="GcsAppServices.Save"/>.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly GcsAppServices _services;
    private readonly IAppDialogs _dialogs;

    public SettingsViewModel(GcsAppServices services, IAppDialogs dialogs)
    {
        _services = services;
        _dialogs = dialogs;

        var current = _services.Settings;
        TeamId = current.TeamId;
        TeamName = current.TeamName;
        Theme = current.Theme;
        Units = current.Units;
        MqttEnabled = current.Mqtt.Enabled;
        Host = current.Mqtt.Host;
        Port = current.Mqtt.Port;
        MqttTls = current.Mqtt.UseTls;
        Username = current.Mqtt.Username;
        Password = current.Mqtt.Password;
        MapTilerKey = current.MapTilerKey;

        var link = current.Link;
        LinkKind = link.Kind;
        SerialFrameTerminator = DisplayTerminator(current.Serial.NewLine);
        SerialCommandTerminator = DisplayTerminator(current.Serial.CommandTerminator);
        TcpHost = link.TcpHost;
        TcpPort = link.TcpPort;
        UdpListenPort = link.UdpListenPort;
        UdpRemoteHost = link.UdpRemoteHost;
        UdpAllowedSender = link.UdpAllowedSender;
        UdpRemotePort = link.UdpRemotePort;
        AutoConnect = current.AutoConnect;
        AutoReconnect = current.AutoReconnect;
        SilentLinkTimeoutSeconds = current.SilentLinkTimeoutSeconds;
        BackupEnabled = current.BackupLink is not null;
        BackupHost = current.BackupLink?.TcpHost ?? "127.0.0.1";
        BackupPort = current.BackupLink?.TcpPort ?? 5000;
        OfflineMapPath = current.OfflineMapPath;
        GcsLatitudeText = current.GcsLatitude?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;
        GcsLongitudeText = current.GcsLongitude?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;
        GeofenceRadiusMeters = current.GeofenceRadiusMeters;

        Status = _services.SettingsStore.LastError;
        HasError = !string.IsNullOrEmpty(Status);
    }

    /// <summary>Kept for the window title / validation messages.</summary>
    public AppSettings Current => _services.Settings;

    /// <summary>Where CSV logs, raw captures, sessions, events and crash reports live.</summary>
    public string DataDirectory => GcsDataPaths.LogDataDirectory;

    public string VersionText => typeof(SettingsViewModel).Assembly.GetName().Version?.ToString() ?? "unknown";

    [RelayCommand]
    private void CleanDiagnostics()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddDays(-90);
        RetentionResult scan = LogRetention.ScanDiagnostics(DataDirectory, cutoff);

        if (scan.Files == 0)
        {
            StorageStatus = "No diagnostic files older than 90 days.";
            return;
        }

        if (!_dialogs.Confirm(
                $"Delete {scan.Files} diagnostic files ({LogRetention.FormatBytes(scan.Bytes)}) older than 90 days?\n\n" +
                "Raw captures, daily event logs and crash reports are removed. " +
                "Flight sessions and CSV logs are untouched.",
                "Clean diagnostics"))
        {
            return;
        }

        RetentionResult result = LogRetention.CleanDiagnostics(DataDirectory, cutoff);
        StorageStatus = result.HasErrors
            ? $"Deleted {result.Files} files ({LogRetention.FormatBytes(result.Bytes)}); {result.Errors.Count} could not be removed."
            : $"Deleted {result.Files} files ({LogRetention.FormatBytes(result.Bytes)}).";
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            Process.Start(new ProcessStartInfo(DataDirectory) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            HasError = true;
            Status = $"Could not open {DataDirectory}: {ex.Message}";
        }
    }

    [ObservableProperty]
    private int? teamId;

    [ObservableProperty]
    private string teamName = string.Empty;

    /// <summary>Palette for the next start: "light" or "dark" (see <see cref="AppSettings.Theme"/>).</summary>
    [ObservableProperty]
    private string theme = "light";

    /// <summary>Display units: "metric" or "imperial". Wire/log data stays metric.</summary>
    [ObservableProperty]
    private string units = Gcs.Core.Units.Units.MetricSetting;

    [ObservableProperty]
    private bool mqttEnabled;

    [ObservableProperty]
    private string host = string.Empty;

    [ObservableProperty]
    private int port;

    [ObservableProperty]
    private bool mqttTls;

    [ObservableProperty]
    private string username = string.Empty;

    /// <summary>Stored as DPAPI ciphertext in the local settings file; never logged, never published.</summary>
    [ObservableProperty]
    private string password = string.Empty;

    /// <summary>Stored as DPAPI ciphertext like the password; empty keeps the Google map.</summary>
    [ObservableProperty]
    private string offlineMapPath = string.Empty;

    [ObservableProperty]
    private string mapTilerKey = string.Empty;

    [ObservableProperty]
    private string linkKind = LinkOptions.SerialKind;

    /// <summary>Escaped RX separator; the reference firmware sends LF CR.</summary>
    [ObservableProperty]
    private string serialFrameTerminator = "\\n\\r";

    /// <summary>Escaped suffix appended to serial commands (empty = profile footer only).</summary>
    [ObservableProperty]
    private string serialCommandTerminator = string.Empty;

    [ObservableProperty]
    private string tcpHost = string.Empty;

    [ObservableProperty]
    private int tcpPort;

    [ObservableProperty]
    private int udpListenPort;

    [ObservableProperty]
    private string udpRemoteHost = string.Empty;

    [ObservableProperty]
    private string udpAllowedSender = string.Empty;

    [ObservableProperty]
    private int udpRemotePort;

    /// <summary>Reopen the saved link on the next station start.</summary>
    [ObservableProperty]
    private bool autoConnect;

    /// <summary>Retry after a link fault until the operator disconnects.</summary>
    [ObservableProperty]
    private bool autoReconnect = true;

    /// <summary>Restart an open but silent link after this many seconds; 0 disables it.</summary>
    [ObservableProperty]
    private int silentLinkTimeoutSeconds = 15;

    /// <summary>Enable the optional backup TCP link.</summary>
    [ObservableProperty]
    private bool backupEnabled;

    [ObservableProperty]
    private string backupHost = "127.0.0.1";

    [ObservableProperty]
    private int backupPort = 5000;

    /// <summary>Manual GCS latitude; empty uses the Windows location service.</summary>
    [ObservableProperty]
    private string gcsLatitudeText = string.Empty;

    /// <summary>Manual GCS longitude; empty uses the Windows location service.</summary>
    [ObservableProperty]
    private string gcsLongitudeText = string.Empty;

    /// <summary>Radial geofence around the GCS in metres; 0 disables it.</summary>
    [ObservableProperty]
    private double geofenceRadiusMeters;

    public bool IsSerialLink => LinkKind == LinkOptions.SerialKind;

    public bool IsTcpLink => LinkKind == LinkOptions.TcpKind;

    public bool IsUdpLink => LinkKind == LinkOptions.UdpKind;

    partial void OnLinkKindChanged(string value)
    {
        OnPropertyChanged(nameof(IsSerialLink));
        OnPropertyChanged(nameof(IsTcpLink));
        OnPropertyChanged(nameof(IsUdpLink));
    }

    [ObservableProperty]
    private string? status;

    [ObservableProperty]
    private bool hasError;

    /// <summary>Result of the last diagnostic retention action.</summary>
    [ObservableProperty]
    private string? storageStatus;

    /// <summary>Auto-derived topic: teams/{TeamId}; team-less stations use gcs/telemetry.</summary>
    public string Topic => new AppSettings { TeamId = TeamId }.MqttTopic;

    partial void OnTeamIdChanged(int? value) => OnPropertyChanged(nameof(Topic));

    [RelayCommand]
    private void Save()
    {
        if (TeamId is <= 0)
        {
            HasError = true;
            Status = "Team ID must be a positive number, or empty for a station without a team.";
            return;
        }

        if (Port is < 1 or > 65535)
        {
            HasError = true;
            Status = "Broker port must be between 1 and 65535.";
            return;
        }

        if (MqttEnabled && string.IsNullOrWhiteSpace(Host))
        {
            HasError = true;
            Status = "Broker host is required while MQTT is enabled.";
            return;
        }

        if (LinkKind == LinkOptions.TcpKind && TcpPort is < 1 or > 65535)
        {
            HasError = true;
            Status = "TCP port must be between 1 and 65535.";
            return;
        }

        if (LinkKind == LinkOptions.UdpKind
            && (UdpListenPort is < 0 or > 65535
                || (!string.IsNullOrWhiteSpace(UdpRemoteHost) && UdpRemotePort is < 1 or > 65535)))
        {
            HasError = true;
            Status = "UDP listen port must be between 0 and 65535 (0 = automatic); "
                + "the uplink port between 1 and 65535 when an uplink host is set.";
            return;
        }

        if (LinkKind == LinkOptions.UdpKind
            && !string.IsNullOrWhiteSpace(UdpAllowedSender)
            && !System.Net.IPAddress.TryParse(UdpAllowedSender.Trim(), out _))
        {
            HasError = true;
            Status = "The allowed UDP sender must be an IP address, or empty to accept any.";
            return;
        }

        if (BackupEnabled
            && (string.IsNullOrWhiteSpace(BackupHost) || BackupPort is < 1 or > 65535))
        {
            HasError = true;
            Status = "The backup TCP link needs a host and a port between 1 and 65535.";
            return;
        }

        if (GeofenceRadiusMeters is < 0 or > 1_000_000)
        {
            HasError = true;
            Status = "Geofence radius must be between 0 (off) and 1,000,000 metres.";
            return;
        }

        bool latitudeEmpty = string.IsNullOrWhiteSpace(GcsLatitudeText);
        bool longitudeEmpty = string.IsNullOrWhiteSpace(GcsLongitudeText);
        if (latitudeEmpty != longitudeEmpty)
        {
            HasError = true;
            Status = "Enter both GCS coordinates, or leave both empty to use Windows location.";
            return;
        }

        double? gcsLatitude = null;
        double? gcsLongitude = null;

        if (!latitudeEmpty)
        {
            if (!TryCoordinate(GcsLatitudeText, -90, 90, out double latitude)
                || !TryCoordinate(GcsLongitudeText, -180, 180, out double longitude))
            {
                HasError = true;
                Status = "GCS latitude must be -90..90 and longitude -180..180.";
                return;
            }

            gcsLatitude = latitude;
            gcsLongitude = longitude;
        }

        var updated = _services.Settings with
        {
            TeamId = TeamId,
            TeamName = TeamName?.Trim() ?? string.Empty,
            Theme = Theme == "dark" ? "dark" : "light",
            Units = Gcs.Core.Units.Units.ToSetting(Gcs.Core.Units.Units.FromSetting(Units)),
            AutoConnect = AutoConnect,
            AutoReconnect = AutoReconnect,
            SilentLinkTimeoutSeconds = SilentLinkTimeoutSeconds,
            Serial = _services.Settings.Serial with
            {
                NewLine = ParseTerminator(SerialFrameTerminator),
                CommandTerminator = ParseTerminator(SerialCommandTerminator),
            },
            OfflineMapPath = OfflineMapPath.Trim().Trim('"'),
            GcsLatitude = gcsLatitude,
            GcsLongitude = gcsLongitude,
            GeofenceRadiusMeters = GeofenceRadiusMeters,
            Link = new LinkOptions
            {
                Kind = LinkKind,
                TcpHost = TcpHost?.Trim() ?? string.Empty,
                TcpPort = TcpPort,
                UdpListenPort = UdpListenPort,
                UdpRemoteHost = UdpRemoteHost?.Trim() ?? string.Empty,
                UdpRemotePort = UdpRemotePort,
                UdpAllowedSender = UdpAllowedSender?.Trim() ?? string.Empty,
            },
            BackupLink = BackupEnabled
                ? new LinkOptions
                {
                    Kind = LinkOptions.TcpKind,
                    TcpHost = BackupHost?.Trim() ?? string.Empty,
                    TcpPort = BackupPort,
                }
                : null,
            MapTilerKey = MapTilerKey?.Trim() ?? string.Empty,
            Mqtt = new MqttOptions
            {
                Enabled = MqttEnabled,
                Host = Host?.Trim() ?? string.Empty,
                Port = Port,
                UseTls = MqttTls,
                Username = Username ?? string.Empty,
                Password = Password ?? string.Empty,
                TeamId = TeamId,
            },
        };

        var linkChanged = _services.Settings.Link != updated.Link
            || _services.Settings.Serial != updated.Serial;
        var themeChanged = _services.Settings.Theme != updated.Theme;
        var saved = _services.Save(updated);

        var themeNote = themeChanged ? " Restart the station to apply the new appearance." : string.Empty;
        HasError = !saved;
        Status = saved
            ? linkChanged
                ? $"Saved. Topic {updated.MqttTopic}. Reconnect the telemetry link to apply it.{themeNote}"
                : $"Saved. Topic {updated.MqttTopic}.{themeNote}"
            : $"Applied, but the file could not be written: {_services.SettingsStore.LastError}";
    }

    private static bool TryCoordinate(string? text, double minimum, double maximum, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && value >= minimum
            && value <= maximum;

    /// <summary>Shows control characters as escapes so the settings textbox stays readable.</summary>
    private static string DisplayTerminator(string? value)
        => (value ?? string.Empty)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);

    /// <summary>Turns the escaped form back into the bytes written after a command.</summary>
    private static string ParseTerminator(string? text)
        => (text ?? string.Empty)
            .Replace("\\r", "\r", StringComparison.Ordinal)
            .Replace("\\n", "\n", StringComparison.Ordinal)
            .Replace("\\t", "\t", StringComparison.Ordinal);
}
