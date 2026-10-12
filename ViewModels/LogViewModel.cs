using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Models;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Flight Data tab: the three CSV switches + MQTT button (LogDataPanel).
///
/// Parity: switches start/stop FLIGHT_&lt;team&gt;_C/_SP1/_SP2.csv and flip their indicator
/// green/red (Form1.cs L1513-1922); MQTT only runs while all three switches are on (L523)
/// and stops itself when the software state reaches LANDED (L585-589). Deviations: the
/// switches are not gated on an open serial port (desktop replay can log too), and MQTT
/// publishes live downlink lines instead of re-reading the CSV files from disk.
/// </summary>
public sealed partial class LogViewModel : ObservableObject
{
    private readonly GcsAppServices _services;
    private bool _mutating;
    private string? _mqttError;

    public LogViewModel(GcsAppServices services)
    {
        _services = services;

        // Seed from the logger's actual state without re-running the switch handlers.
        _mutating = true;
        ContainerLogOn = _services.CsvLogger.IsEnabled(CsvLogKind.Container);
        Sp1LogOn = _services.CsvLogger.IsEnabled(CsvLogKind.Payload1);
        Sp2LogOn = _services.CsvLogger.IsEnabled(CsvLogKind.Payload2);
        MqttRunning = _services.Mqtt.IsRunning;
        _mutating = false;

        _services.FrameAccepted += OnFrameAccepted;
        _services.MqttFaulted += OnMqttFaulted;
        _services.MqttChanged += OnMqttChanged;
    }

    [ObservableProperty]
    private bool containerLogOn;

    [ObservableProperty]
    private bool sp1LogOn;

    [ObservableProperty]
    private bool sp2LogOn;

    [ObservableProperty]
    private bool mqttRunning;

    [ObservableProperty]
    private string? status;

    [ObservableProperty]
    private bool hasError;

    /// <summary>Absolute path of the container CSV, shown as a tooltip.</summary>
    public string ContainerFilePath => _services.CsvLogger.FilePath(CsvLogKind.Container);

    public string Payload1FilePath => _services.CsvLogger.FilePath(CsvLogKind.Payload1);

    public string Payload2FilePath => _services.CsvLogger.FilePath(CsvLogKind.Payload2);

    partial void OnContainerLogOnChanged(bool value) => Toggle(CsvLogKind.Container, value);

    partial void OnSp1LogOnChanged(bool value) => Toggle(CsvLogKind.Payload1, value);

    partial void OnSp2LogOnChanged(bool value) => Toggle(CsvLogKind.Payload2, value);

    private void Toggle(CsvLogKind kind, bool enabled)
    {
        if (_mutating)
            return;

        var ok = enabled ? _services.CsvLogger.Start(kind) : _services.CsvLogger.Stop(kind);

        SetStatus(
            ok,
            ok
                ? enabled
                    ? $"Logging {kind} -> {Path.GetFileName(_services.CsvLogger.FilePath(kind))}"
                    : $"Stopped {kind} log."
                : $"Could not {(enabled ? "open" : "close")} the {kind} log: {_services.CsvLogger.LastError}");

        // Legacy: losing one switch stops the MQTT thread (L523).
        if (!enabled && MqttRunning)
            _ = StopMqttAsync();
    }

    [RelayCommand]
    private async Task ToggleMqttAsync()
    {
        if (MqttRunning)
        {
            await StopMqttAsync();
            SetStatus(true, "MQTT publishing stopped.");
            return;
        }

        if (!_services.Settings.EffectiveMqtt.Enabled)
        {
            SetStatus(false, "MQTT is disabled - open Settings to configure the broker.");
            return;
        }

        if (!(ContainerLogOn && Sp1LogOn && Sp2LogOn))
        {
            // Parity L523: all three flight logs must be running.
            SetStatus(false, "Turn on all three CSV switches before starting MQTT.");
            return;
        }

        _mqttError = null;
        _services.Mqtt.Start();

        var running = _services.Mqtt.IsRunning;
        Mutate(() =>
        {
            MqttRunning = running;
            HasError = !running;
            Status = running
                ? $"MQTT publishing to teams/{_services.Settings.TeamId}"
                : $"MQTT failed: {_mqttError ?? "broker not reachable"}";
        });
    }

    private async Task StopMqttAsync()
    {
        try
        {
            await _services.Mqtt.StopAsync();
        }
        catch
        {
            // Stopping is best effort; IsRunning below reflects the truth.
        }

        Mutate(() => MqttRunning = _services.Mqtt.IsRunning);
    }

    private void OnMqttFaulted(object? sender, string message)
    {
        _mqttError = message;
        Mutate(() =>
        {
            MqttRunning = _services.Mqtt.IsRunning;
            HasError = true;
            Status = $"MQTT: {message}";
        });
    }

    /// <summary>Save() swapped the publisher: the button state may have changed with it.</summary>
    private void OnMqttChanged(object? sender, EventArgs e)
    {
        var running = _services.Mqtt.IsRunning;
        Mutate(() => MqttRunning = running);
    }

    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
    {
        if (packet.Container?.SoftwareState != "LANDED")
            return;

        // Parity L585-589: the MQTT thread exits once the payload has landed.
        if (!MqttRunning)
            return;

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(async () =>
        {
            await StopMqttAsync();
            SetStatus(true, "LANDED - MQTT publishing stopped.");
        });
    }

    /// <summary>Sets the status strip. <paramref name="ok"/> false = red (error) strip.</summary>
    private void SetStatus(bool ok, string text)
        => Mutate(() =>
        {
            HasError = !ok;
            Status = text;
        });

    /// <summary>Mutates observable state on the UI thread (events arrive from worker threads).</summary>
    private void Mutate(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }
}
