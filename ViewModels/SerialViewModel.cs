using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Transport.Serial;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// SERIAL PORT section of the left rail: COM/baud dropdowns plus connect / disconnect /
/// restart, mirroring Form1.cs L394-477.
///
/// Deviations, all on purpose:
/// - connect and disconnect run through the station's link manager, so when the settings
///   select TCP or UDP the same button opens that link instead of a COM port;
/// - the port and baud that actually connected are persisted to appsettings.json, so the
///   station reopens the same link on the next run;
/// - every failure surfaces through <see cref="PortStatusText"/> instead of a MessageBox.
/// </summary>
public sealed partial class SerialViewModel : ObservableObject
{
    private readonly GcsAppServices _services;
    private readonly IAppDialogs _dialogs;

    public SerialViewModel(GcsAppServices services, IAppDialogs dialogs)
    {
        _services = services;
        _dialogs = dialogs;

        foreach (var rate in SerialPortOptions.StandardBaudRates)
            BaudRates.Add(rate.ToString());

        // Baud preselected from settings (legacy left it unselected); COM list is always
        // refreshed from the machine.
        var saved = _services.Settings.Serial;
        SelectedBaud = saved.BaudRate.ToString();
        RefreshPorts(prefer: saved.PortName);
        SetStatus(disconnected: true);

        _services.Serial.Faulted += OnSerialFaulted;

        // Link-level faults (serial, TCP or UDP) arrive through the service: refresh
        // the status text and the connected flag, which reads the active link.
        _services.SerialFaulted += OnLinkFaulted;
        _services.LinkStateChanged += OnLinkStateChanged;
    }

    public ObservableCollection<string> Ports { get; } = new();

    public ObservableCollection<string> BaudRates { get; } = new();

    [ObservableProperty]
    private string? selectedPort;

    [ObservableProperty]
    private string? selectedBaud;

    [ObservableProperty]
    private string portStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectionActionText))]
    private bool isConnected;

    [ObservableProperty]
    private string? lastError;

    /// <summary>Label for the in-place link action: open while offline, close while live.</summary>
    public string ConnectionActionText => IsConnected ? "Disconnect" : "Connect";

    partial void OnSelectedPortChanged(string? value) => UpdateConnectionFlag();

    /// <summary>Refreshes the COM list (Restart button and app start).</summary>
    [RelayCommand]
    public void RefreshPorts(string? prefer = null)
    {
        var current = prefer ?? SelectedPort;
        var available = _services.Serial.RefreshPorts();

        Ports.Clear();
        foreach (var port in available)
            Ports.Add(port);

        SelectedPort = current is not null && available.Contains(current)
            ? current
            : available.FirstOrDefault();
    }

    [RelayCommand]
    private void Connect()
    {
        // Non-serial links take their endpoint from settings; the dropdowns are serial-only.
        if (!_services.IsSerialLink)
        {
            if (_services.ConnectLink())
            {
                PortStatusText = "Telemetry link online";
            }
            else
            {
                LastError = _services.Links.LastError;
                PortStatusText = "Telemetry link unavailable - check the endpoint and retry";
            }

            UpdateConnectionFlag();
            return;
        }

        if (SelectedPort is null)
        {
            LastError = "No serial port selected.";
            PortStatusText = "Serial port unavailable - check the port and retry";
            return;
        }

        if (!int.TryParse(SelectedBaud, out var baud))
            baud = SerialPortOptions.StandardBaudRates[^1];

        // The service swaps the link adapter for the picked endpoint, opens it and
        // persists the choice only on success (legacy remembered a working link).
        var options = new SerialPortOptions
        {
            PortName = SelectedPort,
            BaudRate = baud,
            NewLine = _services.Settings.Serial.NewLine,
            CommandTerminator = _services.Settings.Serial.CommandTerminator,
        };
        var ok = _services.ConnectLink(options);

        if (ok)
        {
            PortStatusText = "Serial port online";
        }
        else
        {
            LastError = _services.Links.LastError ?? _services.Serial.LastError;
            PortStatusText = "Serial port unavailable - check the port and retry";
        }

        UpdateConnectionFlag();
    }

    [RelayCommand]
    private void Disconnect()
    {
        // Dropping the link is not a vehicle command, but it blinds the station. Make
        // the operator confirm while a link is actually up; a no-op click stays silent.
        if (_services.LinkConnected
            && !_dialogs.Confirm(
                "Disconnect the telemetry link?\n\nTelemetry stops arriving. " +
                "The vehicle keeps its current mode and continues its mission.",
                "Disconnect telemetry"))
        {
            return;
        }

        _services.DisconnectLink();
        SetStatus(disconnected: true);
    }

    /// <summary>Operate strip action: one button that opens or closes the configured link.</summary>
    [RelayCommand]
    private void ToggleConnection()
    {
        if (IsConnected)
            Disconnect();
        else
            Connect();
    }

    /// <summary>Restart button: drop the link and re-enumerate both dropdowns (L455-477).</summary>
    [RelayCommand]
    private void RestartPort()
    {
        if (_services.LinkConnected
            && !_dialogs.Confirm(
                "Restart the telemetry link?\n\nThe port closes and both dropdowns are " +
                "rescanned. Telemetry stops until you connect again.",
                "Restart telemetry"))
        {
            return;
        }

        _services.DisconnectLink();
        SetStatus(disconnected: true);
        RefreshPorts(null);
    }

    /// <summary>Builds the options for the current dropdown selection (used by the CMD console).</summary>
    public SerialPortOptions CurrentOptions()
        => new()
        {
            PortName = SelectedPort ?? string.Empty,
            BaudRate = int.TryParse(SelectedBaud, out var baud) ? baud : SerialPortOptions.StandardBaudRates[^1],
            NewLine = _services.Settings.Serial.NewLine,
            CommandTerminator = _services.Settings.Serial.CommandTerminator,
        };

    private void OnSerialFaulted(object? sender, string message)
        => OnUi(() => LastError = message);

    private void OnLinkFaulted(object? sender, string message)
        => OnUi(() =>
        {
            LastError = message;
            RefreshLinkStatus();
        });

    private void OnLinkStateChanged(object? sender, EventArgs e)
        => OnUi(() =>
        {
            // A successful open or failover clears the reason the previous link failed.
            if (_services.LinkConnected)
                LastError = null;

            RefreshLinkStatus();
        });

    private void SetStatus(bool disconnected)
    {
        PortStatusText = LinkStatusText(!disconnected);
        LastError = null;
        UpdateConnectionFlag();
    }

    /// <summary>Moves the text with the flag, without erasing a fault reason.</summary>
    private void RefreshLinkStatus()
    {
        PortStatusText = LinkStatusText(_services.LinkConnected);
        UpdateConnectionFlag();
    }

    private string LinkStatusText(bool connected)
        => (connected, _services.IsSerialLink) switch
        {
            (true, true) => "Serial port online",
            (true, false) => "Telemetry link online",
            (false, true) => "Serial port offline",
            (false, false) => "Telemetry link offline",
        };

    private void UpdateConnectionFlag()
        => IsConnected = _services.LinkConnected;

    private static void OnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }
}
