using Gcs.Core.Profile;
using Gcs.Core.Health;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Parsing;
using Gcs.Core.Geo;
using Gcs.Core.Models;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Operate readiness strip and the one-action flight lifecycle.
///
/// <see cref="ToggleFlightCommand"/> starts the session, arms every CSV stream and starts
/// MQTT when configured; the same action ends the flight and closes everything again. The
/// checklist is deliberately explicit: link, live data, GPS and disk are required; logs
/// and the session are shown as "will start" so the operator can see what the action does.
/// </summary>
public sealed partial class PreflightViewModel : ObservableObject, IDisposable
{
    private const long MinimumFreeBytes = 200L * 1024 * 1024;
    private const int MinimumSatellites = 3;

    private readonly GcsAppServices _services;
    private readonly TelemetryHealthViewModel _telemetry;
    private readonly SessionsViewModel _sessions;
    private readonly LogViewModel _logs;
    private readonly IAppDialogs _dialogs;
    private readonly DispatcherTimer _timer;
    private bool _disposed;

    public PreflightViewModel(
        GcsAppServices services,
        TelemetryHealthViewModel telemetry,
        SessionsViewModel sessions,
        LogViewModel logs,
        IAppDialogs dialogs)
    {
        _services = services;
        _telemetry = telemetry;
        _sessions = sessions;
        _logs = logs;
        _dialogs = dialogs;

        LinkCheck = new PreflightCheckViewModel("Link", required: true);
        DataCheck = new PreflightCheckViewModel("Telemetry", required: true);
        GpsCheck = new PreflightCheckViewModel("GPS", required: true);
        SourcesCheck = new PreflightCheckViewModel("Sources", required: false);
        LogsCheck = new PreflightCheckViewModel("Logs", required: false);
        SessionCheck = new PreflightCheckViewModel("Session", required: false);
        DiskCheck = new PreflightCheckViewModel("Disk", required: true);

        Checks = new ObservableCollection<PreflightCheckViewModel>
        {
            LinkCheck,
            DataCheck,
            GpsCheck, SourcesCheck,
            LogsCheck,
            SessionCheck,
            DiskCheck,
        };

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
        _timer.Start();

        Refresh();
    }

    private void OnTick(object? sender, EventArgs e) => Refresh();

    public ObservableCollection<PreflightCheckViewModel> Checks { get; }

    public PreflightCheckViewModel LinkCheck { get; }

    public PreflightCheckViewModel DataCheck { get; }

    public PreflightCheckViewModel GpsCheck { get; }

    public PreflightCheckViewModel SourcesCheck { get; }

    public PreflightCheckViewModel LogsCheck { get; }

    public PreflightCheckViewModel SessionCheck { get; }

    public PreflightCheckViewModel DiskCheck { get; }

    [ObservableProperty]
    private string status = "Checking readiness…";

    [ObservableProperty]
    private bool canAct;

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private string? error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionLabel))]
    private bool isFlightActive;

    public string ActionLabel => IsFlightActive ? "End flight" : "Start flight";

    /// <summary>Starts or ends the flight; one button, one explicit action.</summary>
    [RelayCommand]
    private async Task ToggleFlightAsync()
    {
        if (IsBusy)
            return;

        Error = null;

        if (IsFlightActive)
        {
            await EndFlightAsync();
            return;
        }

        await StartFlightAsync();
    }

    private async Task StartFlightAsync()
    {
        if (!CanAct)
        {
            Error = $"Not ready: {FirstBlocker()}";
            Status = Error;
            return;
        }

        IsBusy = true;
        try
        {
            if (!_logs.ArmAll())
            {
                Error = $"Could not open every CSV log: {_services.CsvLogger.LastError}";
                Status = Error;
                _services.EventLog.Write(
                    FlightEventKind.Session,
                    FlightEventSeverity.Danger,
                    "Flight start aborted: logging could not be armed",
                    _services.CsvLogger.LastError,
                    "session");
                return;
            }

            if (!_sessions.StartSession())
            {
                _logs.DisarmAll();
                Error = _sessions.Error ?? "The flight session could not start.";
                Status = Error;
                return;
            }

            _logs.StartMqttForFlight(out bool mqttStarted);
            string mqttText = mqttStarted
                ? "MQTT running"
                : _logs.MqttConfigured ? "MQTT failed to start" : "MQTT disabled";

            _services.EventLog.Write(
                FlightEventKind.Session,
                FlightEventSeverity.Info,
                "Flight started",
                $"Logs armed; {mqttText}",
                "session");

            // An error keeps the readiness row on screen, also on a short window.
            Error = !mqttStarted && _logs.MqttConfigured
                ? "MQTT failed to start. The flight is recording without it."
                : null;
            Status = mqttStarted
                ? "Flight started: session recording, logs armed, MQTT running."
                : $"Flight started: session recording and logs armed; {mqttText}.";
            Refresh();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task EndFlightAsync()
    {
        if (!_dialogs.Confirm(
                "End the flight?\n\nThe flight session closes, CSV logs stop and MQTT publishing stops.",
                "End flight"))
        {
            return;
        }

        IsBusy = true;
        try
        {
            _services.EventLog.Write(
                FlightEventKind.Session,
                FlightEventSeverity.Info,
                "Flight ending",
                source: "session");

            await _logs.StopMqttForFlightAsync();
            FlightSessionManifest? manifest = _sessions.StopSession();
            _logs.DisarmAll();

            Status = manifest is null
                ? "Flight ended; no session manifest was available."
                : $"Flight ended: {manifest.Id} · {manifest.Frames:N0} frames saved.";
            Error = manifest is null
                ? "No session manifest was available to save."
                : null;
            Refresh();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Re-samples every readiness check and the action state.</summary>
    public void Refresh()
    {
        bool link = _services.LinkConnected;
        LinkCheck.Set(link ? "ok" : "bad", link
            ? $"Connected ({_services.Settings.Link.Kind})"
            : "Telemetry link closed");

        TimeSpan? age = _services.LastLiveFrameAge;
        bool data = link && (age is { } liveAge ? liveAge <= TimeSpan.FromSeconds(3) : false);
        DataCheck.Set(data ? "ok" : "bad", data
            ? $"Live · last frame {age!.Value.TotalSeconds:0.0} s ago"
            : link ? "No live frame in the last 3 s" : "Waiting for the link");

        MissionProfile profile = _services.Profile;
        string? positionStream = profile.PositionStream();
        StreamDefinition? declared = profile.Streams.FirstOrDefault(stream => stream.Name == positionStream);
        TelemetryPacket? position = _services.LastPositionPacket;
        ContainerTelemetry? fix = position?.Container;

        GpsVerdict gpsVerdict = GpsReadiness.Evaluate(
            new GpsInput(
                MissionHasPosition: profile.Streams.Count > 0
                    ? declared is not null
                    : profile.PrimaryReports(FieldRoles.Latitude, "latitude"),
                Source: positionStream,
                SourceIsPrimary: declared is null || declared == profile.Streams[0],
                Age: link ? _services.LastPositionAge : null,
                HasFix: fix is not null && GeoDistance.HasFix(fix.Latitude, fix.Longitude),
                ReportsSatellites: declared is null
                    ? profile.PrimaryReports(FieldRoles.Satellites, "gpsSatellites")
                    : declared.Fields.Any(field => field.Role == FieldRoles.Satellites),
                Satellites: fix?.GpsSatellites ?? 0),
            MinimumSatellites);
        GpsCheck.Set(gpsVerdict.State, gpsVerdict.Detail);
        bool gps = gpsVerdict.State != "bad";

        // Each declared source by itself: the vehicle can be heard while a second is silent.
        var sources = _services.Profile.Streams
            .Select(stream => (stream.Name, Age: _services.StreamAge(stream.Name)))
            .ToList();
        bool allHeard = sources.All(item => item.Age is { } heard && heard <= TimeSpan.FromSeconds(3));
        SourcesCheck.Set(allHeard ? "ok" : "warn", sources.Count == 0
            ? "Single telemetry source"
            : string.Join(" · ", sources.Select(item => item.Age is { } heard
                ? $"{item.Name} {heard.TotalSeconds:0.0} s ago"
                : $"{item.Name} not heard")));

        int streams = _logs.Switches.Count;
        int armed = _logs.Switches.Count(item => item.LogOn);
        bool logs = streams > 0 && armed == streams;
        LogsCheck.Set(
            logs ? "ok" : "warn",
            logs ? $"{armed}/{streams} streams armed" : $"Will arm {streams} stream(s)");

        bool recording = _sessions.IsRecording;
        SessionCheck.Set(
            recording ? "ok" : "warn",
            recording ? "Recording" : "Will start a new session");

        (bool disk, string diskText) = CheckDisk();
        DiskCheck.Set(disk ? "ok" : "bad", diskText);

        bool replaying = _services.Replay.IsRunning || _sessions.Playback.IsReviewActive;
        bool required = link && data && gps && disk;
        IsFlightActive = recording;
        CanAct = !IsBusy && (recording || (required && !replaying));

        if (recording)
        {
            Status = _sessions.ActiveStatus;
        }
        else if (replaying)
        {
            Status = "A replay owns the station. Close it before starting a flight.";
        }
        else if (required)
        {
            Status = $"Ready. Start flight arms {streams} log stream(s) and opens a session.";
        }
        else
        {
            Status = $"Not ready: {FirstBlocker()}";
        }
    }

    private (bool Ok, string Text) CheckDisk()
    {
        try
        {
            string directory = _sessions.SessionsDirectory;
            string? root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrWhiteSpace(root))
                return (false, "Cannot resolve the session drive");

            var drive = new DriveInfo(root);
            long free = drive.AvailableFreeSpace;
            string text = $"{free / (1024.0 * 1024.0 * 1024.0):0.0} GB free";
            return (free >= MinimumFreeBytes, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (false, "Session drive is not readable");
        }
    }

    private string FirstBlocker()
    {
        foreach (PreflightCheckViewModel check in Checks)
        {
            if (check.Required && check.State == "bad")
                return $"{check.Label} — {check.Detail}";
        }

        return "required checks are still pending";
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}

/// <summary>One readiness row: label, current detail and ok/warn/bad state.</summary>
public sealed partial class PreflightCheckViewModel : ObservableObject
{
    public PreflightCheckViewModel(string label, bool required)
    {
        Label = label;
        Required = required;
    }

    public string Label { get; }

    /// <summary>Required checks can block Start flight; advisory checks only explain.</summary>
    public bool Required { get; }

    [ObservableProperty]
    private string detail = "Checking…";

    /// <summary>ok / warn / bad — the view maps it onto the palette.</summary>
    [ObservableProperty]
    private string state = "warn";

    public void Set(string state, string detail)
    {
        State = state;
        Detail = detail;
    }
}
