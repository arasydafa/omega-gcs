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
/// Deviations, both on purpose:
/// - the port and baud that actually connected are persisted to appsettings.json, so the
///   station reopens the same link on the next run;
/// - every failure surfaces through <see cref="PortStatusText"/> instead of a MessageBox.
/// </summary>
public sealed partial class SerialViewModel : ObservableObject
{
    private readonly GcsAppServices _services;

    public SerialViewModel(GcsAppServices services)
    {
        _services = services;

        foreach (var rate in SerialPortOptions.StandardBaudRates)
            BaudRates.Add(rate.ToString());

        // Baud preselected from settings (legacy left it unselected); COM list is always
        // refreshed from the machine.
        var saved = _services.Settings.Serial;
        SelectedBaud = saved.BaudRate.ToString();
        RefreshPorts(prefer: saved.PortName);
        SetStatus(disconnected: true);

        _services.Serial.Faulted += OnSerialFaulted;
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
        if (SelectedPort is null)
        {
            LastError = "No serial port selected.";
            PortStatusText = "Can't Connect To Serial Port, Try Again!";
            return;
        }

        if (!int.TryParse(SelectedBaud, out var baud))
            baud = SerialPortOptions.StandardBaudRates[^1];

        var options = new SerialPortOptions { PortName = SelectedPort, BaudRate = baud };
        var ok = _services.Serial.Connect(options);

        if (ok)
        {
            // Remember the working link for the next run.
            _ = _services.Save(_services.Settings with
            {
                Serial = _services.Settings.Serial with { PortName = options.PortName, BaudRate = options.BaudRate },
            });
            PortStatusText = "Connected To Serial Port";
        }
        else
        {
            LastError = _services.Serial.LastError;
            PortStatusText = "Can't Connect To Serial Port, Try Again!";
        }

        UpdateConnectionFlag();
    }

    [RelayCommand]
    private void Disconnect()
    {
        _services.Serial.Disconnect();
        SetStatus(disconnected: true);
    }

    /// <summary>Restart button: drop the link and re-enumerate both dropdowns (L455-477).</summary>
    [RelayCommand]
    private void RestartPort()
    {
        _services.Serial.Disconnect();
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

    private void SetStatus(bool disconnected)
    {
        PortStatusText = disconnected
            ? "Disconnected From Serial Port"
            : "Connected To Serial Port";
        LastError = null;
        UpdateConnectionFlag();
    }

    private void UpdateConnectionFlag()
        => IsConnected = _services.Serial.IsConnected;
}
