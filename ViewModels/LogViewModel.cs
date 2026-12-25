using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Models;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Operate workspace: the CSV switches (container + one per declared payload) + MQTT
/// button (LogDataPanel).
///
/// Parity: switches start/stop FLIGHT_&lt;team&gt;_C/_SP1/_SP2.csv and flip their indicator
/// green/red (Form1.cs L1513-1922); MQTT only runs while every switch is on (L523)
/// and stops itself when the software state reaches LANDED (L585-589). Deviations: the
/// switches are not gated on an open serial port (desktop replay can log too), and MQTT
/// publishes live downlink lines instead of re-reading the CSV files from disk.
///
/// Topology: the container switch always comes first (the container is the mandatory
/// member), followed by one switch per payload block the mission profile declares —
/// 0..N payloads render with no code change.
/// </summary>
public sealed partial class LogViewModel : ObservableObject
{
    private readonly GcsAppServices _services;
    private string? _mqttError;

    public LogViewModel(GcsAppServices services)
    {
        _services = services;
        Switches = new ObservableCollection<LogSwitchViewModel>();

        // The container switch is mandatory; each item seeds itself from the logger
        // before Toggled is subscribed, so no handler runs during construction.
        AddSwitch(CsvLogKind.Container, ContainerSwitchLabel, "Icon.Box");

        for (int i = 0; i < services.Profile.Payloads.Count; i++)
        {
            AddSwitch(
                CsvLogKind.Payload(i),
                services.Profile.Payloads[i].DisplayLabel(i),
                "Icon.Dish");
        }

        MqttRunning = _services.Mqtt.IsRunning;

        _services.FrameAccepted += OnFrameAccepted;
        _services.MqttFaulted += OnMqttFaulted;
        _services.MqttRecovered += (_, _) => Mutate(() =>
        {
            HasError = false;
            Status = $"MQTT publishing to {_services.Settings.MqttTopic}";
        });
        _services.MqttChanged += OnMqttChanged;
        _services.ProfileChanged += OnProfileChanged;
    }

    /// <summary>Groups the CSV switches in profile order: container, then each payload.</summary>
    public ObservableCollection<LogSwitchViewModel> Switches { get; }

    /// <summary>
    /// Arms every CSV stream (container + all payloads) for a flight start. Returns false
    /// when any stream could not open; the successfully opened streams stay open so the
    /// operator can see exactly which one failed.
    /// </summary>
    public bool ArmAll()
    {
        bool all = true;

        foreach (LogSwitchViewModel item in Switches)
        {
            if (_services.CsvLogger.IsEnabled(item.Kind))
            {
                item.SyncFromLogger(true);
                continue;
            }

            bool started = _services.CsvLogger.Start(item.Kind);
            item.SyncFromLogger(started);
            all &= started;
        }

        SetStatus(
            all,
            all
                ? $"Flight logging armed: {Switches.Count} stream(s)."
                : $"Some logs could not open: {_services.CsvLogger.LastError}");

        return all;
    }

    /// <summary>Closes every CSV stream and reports the result.</summary>
    public void DisarmAll()
    {
        foreach (LogSwitchViewModel item in Switches)
        {
            _services.CsvLogger.Stop(item.Kind);
            item.SyncFromLogger(false);
        }

        SetStatus(true, "Flight logging stopped.");
    }

    /// <summary>True when a broker is configured; the flight start reports disabled separately.</summary>
    public bool MqttConfigured => _services.Settings.EffectiveMqtt.Enabled;

    /// <summary>Starts MQTT when configured; true when disabled or started, false on failure.</summary>
    public bool StartMqttForFlight(out bool started)
    {
        started = false;

        if (!MqttConfigured)
            return true;

        if (MqttRunning)
        {
            started = true;
            return true;
        }

        _services.Mqtt.Start();
        MqttRunning = _services.Mqtt.IsRunning;
        started = MqttRunning;
        HasError = !MqttRunning;
        Status = MqttRunning
            ? $"MQTT publishing to {_services.Settings.MqttTopic}"
            : "MQTT failed to start; the flight can continue without it.";
        return MqttRunning;
    }

    /// <summary>Stops MQTT if this station started it; safe when already stopped.</summary>
    public async Task StopMqttForFlightAsync()
    {
        if (MqttRunning)
            await StopMqttAsync();
    }

    [ObservableProperty]
    private bool mqttRunning;

    [ObservableProperty]
    private string? status;

    [ObservableProperty]
    private bool hasError;

    /// <summary>With streams, this one switch records every stream.</summary>
    private string ContainerSwitchLabel => _services.Profile.Streams.Count > 0 ? "All streams" : "Container";

    private void AddSwitch(CsvLogKind kind, string label, string iconKey)
    {
        var item = new LogSwitchViewModel(_services, kind, label, iconKey);
        item.Toggled += (_, value) => Toggle(kind, value);
        Switches.Add(item);
    }

    /// <summary>
    /// The mission profile was swapped live: the switch row follows the new payload
    /// block list. Each new switch seeds itself from the rotated logger, which kept
    /// the previously enabled streams running.
    /// </summary>
    private void OnProfileChanged(object? sender, EventArgs e)
    {
        Switches.Clear();

        AddSwitch(CsvLogKind.Container, ContainerSwitchLabel, "Icon.Box");

        for (int i = 0; i < _services.Profile.Payloads.Count; i++)
        {
            AddSwitch(
                CsvLogKind.Payload(i),
                _services.Profile.Payloads[i].DisplayLabel(i),
                "Icon.Dish");
        }
    }

    private void Toggle(CsvLogKind kind, bool enabled)
    {
        var ok = enabled ? _services.CsvLogger.Start(kind) : _services.CsvLogger.Stop(kind);

        if (!ok && enabled)
            Switches.FirstOrDefault(item => item.Kind == kind)?.SyncFromLogger(false);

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

    /// <summary>True when the container switch and every payload switch are on.</summary>
    private bool AllLogsOn => Switches.All(static item => item.LogOn);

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

        if (!AllLogsOn)
        {
            // Parity L523: every flight log must be running.
            SetStatus(false, "Turn on all CSV switches before starting MQTT.");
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
                ? $"MQTT publishing to {_services.Settings.MqttTopic}"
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

        _services.Alarms.Clear("mqtt.down");
        Mutate(() => MqttRunning = _services.Mqtt.IsRunning);
    }

    private void OnMqttFaulted(object? sender, string message)
    {
        _mqttError = message;
        Mutate(() =>
        {
            MqttRunning = _services.Mqtt.IsRunning;
            HasError = true;
            Status = $"MQTT: {message} Retrying.";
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
        // Historical replay must never stop a live MQTT publish or move live state.
        if (packet.Origin != TelemetryOrigin.Link)
            return;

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

/// <summary>
/// One CSV switch in the Operate log strip (container or payload): label, source icon,
/// indicator dot (green while recording), toggle and file-path tooltip.
/// </summary>
public sealed partial class LogSwitchViewModel : ObservableObject
{
    private readonly GcsAppServices _services;
    private readonly CsvLogKind _kind;

    public LogSwitchViewModel(GcsAppServices services, CsvLogKind kind, string label, string iconKey)
    {
        _services = services;
        _kind = kind;

        Label = label;
        IconStyle = Application.Current?.TryFindResource(iconKey) as Style;

        // Seed straight from the logger; Toggled has no subscribers yet at this point.
        LogOn = services.CsvLogger.IsEnabled(kind);
    }

    /// <summary>Display name: "Container", "Payload 1" or a custom profile label.</summary>
    public string Label { get; }

    /// <summary>The stream this switch controls (used by the flight-arm action).</summary>
    public CsvLogKind Kind => _kind;

    /// <summary>Absolute path of this stream's CSV, shown as a tooltip.</summary>
    public string FilePath => _services.CsvLogger.FilePath(_kind);

    /// <summary>Source icon style ("Icon.Box" for the container, "Icon.Dish" for payloads).</summary>
    public Style? IconStyle { get; }

    [ObservableProperty]
    private bool logOn;

    /// <summary>Raised when the operator flips the switch (never during seeding).</summary>
    public event EventHandler<bool>? Toggled;

    /// <summary>
    /// Mirrors a model-side change (flight arm/disarm, failed open) without re-entering
    /// the operator toggle path.
    /// </summary>
    public void SyncFromLogger(bool on)
    {
        if (LogOn == on)
            return;

        _syncingFromModel = true;
        try
        {
            LogOn = on;
        }
        finally
        {
            _syncingFromModel = false;
        }
    }

    private bool _syncingFromModel;

    partial void OnLogOnChanged(bool value)
    {
        if (!_syncingFromModel)
            Toggled?.Invoke(this, value);
    }
}
