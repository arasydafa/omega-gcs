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
    private bool isConnected;

    [ObservableProperty]
    private string? lastError;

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
                PortStatusText = "Connected To Telemetry Link";
            }
            else
            {
                LastError = _services.Links.LastError;
                PortStatusText = "Can't Connect To Telemetry Link, Try Again!";
            }

            UpdateConnectionFlag();
            return;
        }

        if (SelectedPort is null)
        {
            LastError = "No serial port selected.";
            PortStatusText = "Can't Connect To Serial Port, Try Again!";
            return;
        }

        if (!int.TryParse(SelectedBaud, out var baud))
            baud = SerialPortOptions.StandardBaudRates[^1];

        // The service swaps the link adapter for the picked endpoint, opens it and
        // persists the choice only on success (legacy remembered a working link).
        var options = new SerialPortOptions { PortName = SelectedPort, BaudRate = baud };
        var ok = _services.ConnectLink(options);

        if (ok)
        {
            PortStatusText = "Connected To Serial Port";
        }
        else
        {
            LastError = _services.Links.LastError ?? _services.Serial.LastError;
            PortStatusText = "Can't Connect To Serial Port, Try Again!";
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
        };

    private void OnSerialFaulted(object? sender, string message)
        => LastError = message;

    private void OnLinkFaulted(object? sender, string message)
    {
        LastError = message;
        UpdateConnectionFlag();
    }

    private void SetStatus(bool disconnected)
    {
        PortStatusText = disconnected
            ? (_services.IsSerialLink
                ? "Disconnected From Serial Port"
                : "Disconnected From Telemetry Link")
            : (_services.IsSerialLink
                ? "Connected To Serial Port"
                : "Connected To Telemetry Link");
        LastError = null;
        UpdateConnectionFlag();
    }

    private void UpdateConnectionFlag()
        => IsConnected = _services.LinkConnected;
}
