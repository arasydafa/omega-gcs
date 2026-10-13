using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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

    public SettingsViewModel(GcsAppServices services)
    {
        _services = services;

        var current = _services.Settings;
        TeamId = current.TeamId;
        TeamName = current.TeamName;
        MqttEnabled = current.Mqtt.Enabled;
        Host = current.Mqtt.Host;
        Port = current.Mqtt.Port;
        Username = current.Mqtt.Username;
        Password = current.Mqtt.Password;

        var link = current.Link;
        LinkKind = link.Kind;
        TcpHost = link.TcpHost;
        TcpPort = link.TcpPort;
        UdpListenPort = link.UdpListenPort;
        UdpRemoteHost = link.UdpRemoteHost;
        UdpRemotePort = link.UdpRemotePort;

        Status = _services.SettingsStore.LastError;
    }

    /// <summary>Kept for the window title / validation messages.</summary>
    public AppSettings Current => _services.Settings;

    /// <summary>Active mission profile name (wire format loaded from disk or built in).</summary>
    public string ProfileName => _services.Profile.Name;

    /// <summary>Profile file problem, if any; the built-in legacy profile is active.</summary>
    public string? ProfileError => _services.ProfileError;

    [ObservableProperty]
    private int? teamId;

    [ObservableProperty]
    private string teamName = string.Empty;

    [ObservableProperty]
    private bool mqttEnabled;

    [ObservableProperty]
    private string host = string.Empty;

    [ObservableProperty]
    private int port;

    [ObservableProperty]
    private string username = string.Empty;

    /// <summary>Stored in the local settings file only; never logged, never published.</summary>
    [ObservableProperty]
    private string password = string.Empty;

    [ObservableProperty]
    private string linkKind = LinkOptions.SerialKind;

    [ObservableProperty]
    private string tcpHost = string.Empty;

    [ObservableProperty]
    private int tcpPort;

    [ObservableProperty]
    private int udpListenPort;

    [ObservableProperty]
    private string udpRemoteHost = string.Empty;

    [ObservableProperty]
    private int udpRemotePort;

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

        var updated = _services.Settings with
        {
            TeamId = TeamId,
            TeamName = TeamName?.Trim() ?? string.Empty,
            Link = new LinkOptions
            {
                Kind = LinkKind,
                TcpHost = TcpHost?.Trim() ?? string.Empty,
                TcpPort = TcpPort,
                UdpListenPort = UdpListenPort,
                UdpRemoteHost = UdpRemoteHost?.Trim() ?? string.Empty,
                UdpRemotePort = UdpRemotePort,
            },
            Mqtt = new MqttOptions
            {
                Enabled = MqttEnabled,
                Host = Host?.Trim() ?? string.Empty,
                Port = Port,
                Username = Username ?? string.Empty,
                Password = Password ?? string.Empty,
                TeamId = TeamId,
            },
        };

        var linkChanged = _services.Settings.Link != updated.Link;
        var saved = _services.Save(updated);

        HasError = !saved;
        Status = saved
            ? linkChanged
                ? $"Saved. Topic {updated.MqttTopic}. Reconnect the telemetry link to apply it."
                : $"Saved. Topic {updated.MqttTopic}."
            : $"Applied, but the file could not be written: {_services.SettingsStore.LastError}";
    }
}
