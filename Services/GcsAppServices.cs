using System.Globalization;
using System.IO;
using Gcs.Core.Commands;
using Gcs.Core.Health;
using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using Gcs.Core.Storage;
using Gcs.Core.Units;
using Gcs.Logging;
using Gcs.Simulation;
using Gcs.Transport.Links;
using Gcs.Transport.Mqtt;
using Gcs.Transport.Serial;
using Gcs.Transport.Settings;
using Gcs.Transport.Video;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Composition root of the WPF app. Owns every long-lived service and wires the data
/// flow that used to live inside Form1.cs:
///
///   telemetry link line ──▶ TelemetryParser ──▶ TelemetryCsvLogger (container + payload CSVs, opt-in per file)
///                                           └─▶ MqttTelemetryPublisher (opt-in)
///                                           └─▶ FrameAccepted / FrameRejected (UI, via events)
///
///   ReplayEngine tick ──▶ #CMD,&lt;team&gt;,SIMP,&lt;type&gt;~ ──▶ telemetry link
///                       └─▶ console line tagged [REPLAY]
///                       └─▶ local parse stamped Replay when the link is down, so the
///                           map and graphs move without pretending the data is live.
///
/// The physical link (serial, TCP or UDP) is chosen in the settings and owned by a
/// LinkManager; nothing above the services layer learns which one is live.
///
/// No UI types in here. Events are raised on background threads (link reader, replay
/// timer), so view models must marshal to the dispatcher themselves.
/// </summary>
public sealed class GcsAppServices : IDisposable
{
    /// <summary>Marks replay-generated serial lines so they never look like link traffic.</summary>
    private const string ReplayConsolePrefix = "[REPLAY] ";

    private readonly object _gate = new();
    private readonly KeepAwake _awake = new();
    private bool _disposed;

    /// <summary>Swapped when the team id changes (see <see cref="Save"/>).</summary>
    private TelemetryParser _parser;
    private bool _loggerHasStreams;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _streamSeen = new();

    /// <summary>The active link (or failover chain); swapped when the link config changes.</summary>
    private LinkManager _links;

    /// <summary>Path of the CSV last imported for the SIMP replay.</summary>
    private string? _simulationPath;
    private readonly SimulationUplinkGate _uplink = new();

    /// <summary>The file whose rows the replay engine currently holds.</summary>
    public string? SimulationPath => _simulationPath;

    // Event-log edge detectors: one event per real transition, not one per frame.
    private string? _lastMode;
    private string? _lastSoftwareState;
    private DateTimeOffset _lastRejectEventAt = DateTimeOffset.MinValue;
    private int _rejectedSinceEvent;

    // Link lifecycle: _wantLink distinguishes "the operator wants a link" from a manual
    // disconnect, so a fault can trigger an automatic retry without resurrecting a
    // connect the operator explicitly dropped.
    private readonly object _reconnectGate = new();
    private CancellationTokenSource? _reconnectCts;
    private bool _wantLink;

    // Silent-link watchdog: a port/socket can stay open while the radio is dead.
    private readonly SilentLinkMonitor _silentLink = new();
    private readonly Timer _silentLinkTimer;
    private int _silentLinkRestarting;
    private DateTimeOffset _lastSilentRestartAt = DateTimeOffset.MinValue;

    // Sequence-gap logging is throttled like parser rejects; one noisy link must not
    // turn the durable event log into a copy of the telemetry stream.
    private DateTimeOffset _lastGapEventAt = DateTimeOffset.MinValue;
    private long _missingSinceEvent;

    public GcsAppServices()
    {
        GcsDataPaths.Prepare();
        SettingsStore = new AppSettingsStore(new DpapiSecretProtector(), GcsDataPaths.SettingsFile);
        Settings = SettingsStore.Load();

        // Mission profile: the picker's persisted selection wins; otherwise
        // mission-profile.json next to the executable overrides the built-in legacy
        // profile. An unreadable or invalid file falls back to legacy with the reason
        // in ProfileError, never a dead start.
        (Profile, ProfileError) = ResolveProfile(Settings);

        _parser = CreateParser(Settings, Profile);

        Serial = new SerialTelemetrySource();

        // One pipeline for every physical link: the manager owns the active link
        // (serial by default) and relays its lines and faults into the app flow.
        _links = CreateLinkManager(Settings);
        AttachLinkManager(_links);

        CsvLogger = new TelemetryCsvLogger(new CsvLogOptions
        {
            TeamId = Settings.TeamId,
            Directory = GcsDataPaths.LogDataDirectory,

            // One payload log per payload block the mission profile declares.
            PayloadCount = Profile.Payloads.Count,
        }, Profile);
        _loggerHasStreams = Profile.Streams.Count > 0;

        Mqtt = CreatePublisher(Settings);
        Mqtt.Faulted += PublisherFaultedRelay;
        Mqtt.Recovered += PublisherRecovered;

        SimulationSource = new CsvTelemetrySource();
        Replay = new ReplayEngine { TeamId = Settings.TeamId };
        Replay.FrameEmitted += OnReplayFrameEmitted;
        Replay.Finished += (_, _) =>
        {
            _uplink.Disarm();
            ReplayStateChanged?.Invoke(this, EventArgs.Empty);
        };

        RawRecorder = new RawSessionRecorder(
            GcsDataPaths.RawDirectory,
            Settings.TeamId);

        SessionRecorder = new FlightSessionRecorder(
            GcsDataPaths.SessionsDirectory);

        EventLog = new FlightEventRecorder(
            GcsDataPaths.EventsDirectory);
        EventLog.Write(
            FlightEventKind.Note,
            FlightEventSeverity.Info,
            "Station started",
            $"Profile: {Profile.Name}; team: {(Settings.TeamId is int team ? team.ToString() : "none")}; data: {GcsDataPaths.Root}; version: {typeof(GcsAppServices).Assembly.GetName().Version}",
            "station");

        if (GcsDataPaths.LastWarning is { } dataWarning)
        {
            EventLog.Write(
                FlightEventKind.Note,
                FlightEventSeverity.Warning,
                "Station data migration warning",
                dataWarning,
                "station");
        }

        // Video is a transport like any other: the MJPEG reader owns the socket work and
        // hands frames to whoever subscribes (the camera panel view model).
        Camera = new MjpegClient();

        _silentLinkTimer = new Timer(
            _ => CheckSilentLink(),
            state: null,
            dueTime: TimeSpan.FromSeconds(2),
            period: TimeSpan.FromSeconds(2));
    }

    // ----- owned services -------------------------------------------------

    public AppSettingsStore SettingsStore { get; }

    public AppSettings Settings { get; private set; }

    /// <summary>Operator-facing unit system; wire/log data stays canonical metric.</summary>
    public UnitSystem UnitSystem => Units.FromSetting(Settings.Units);

    /// <summary>Active mission profile: wire format, field layout and command table.</summary>
    public MissionProfile Profile { get; private set; }

    /// <summary>Why the profile file was rejected (when it was); legacy profile is active.</summary>
    public string? ProfileError { get; private set; }

    public TelemetryParser Parser => _parser;

    public SerialTelemetrySource Serial { get; }

    /// <summary>Active telemetry link (serial / TCP / UDP), with failover when configured.</summary>
    public LinkManager Links => _links;

    /// <summary>True while the active telemetry link is open.</summary>
    public bool LinkConnected => _links.Active is { IsConnected: true };

    /// <summary>True when the station rides a serial port (the serial section drives its endpoint).</summary>
    public bool IsSerialLink => Settings.Link.IsSerial;

    public TelemetryCsvLogger CsvLogger { get; private set; }

    /// <summary>Opt-in JSONL capture of every raw link/replay line for diagnostics.</summary>
    public RawSessionRecorder RawRecorder { get; }

    /// <summary>Operator-started flight logbook: manifest, live track and exports.</summary>
    public FlightSessionRecorder SessionRecorder { get; }

    /// <summary>Always-on station event log plus the per-session mirror.</summary>
    public FlightEventRecorder EventLog { get; }

    /// <summary>Active alarms and their history across link, limits and recording health.</summary>
    public AlarmRegistry Alarms { get; } = new();

    /// <summary>Local command delivery ledger correlated with telemetry echoes.</summary>
    public CommandLedger Commands { get; } = new();

    /// <summary>Packet-counter continuity for the active mission profile.</summary>
    public PacketSequenceTracker Sequence { get; } = new();

    /// <summary>Last accepted live-link frame; replay frames never overwrite it.</summary>
    public TelemetryPacket? LastLivePacket { get; private set; }

    /// <summary>When the last accepted live-link frame arrived.</summary>
    public DateTimeOffset? LastLiveFrameAt { get; private set; }

    /// <summary>Age of the last live frame, or null before the first one.</summary>
    public TimeSpan? LastLiveFrameAge => LastLiveFrameAt is { } at
        ? DateTimeOffset.UtcNow - at
        : null;

    public MqttTelemetryPublisher Mqtt { get; private set; }

    public CsvTelemetrySource SimulationSource { get; }

    public ReplayEngine Replay { get; }

    /// <summary>MJPEG camera reader behind the floating video panel (raw frames + state).</summary>
    public MjpegClient Camera { get; }

    // ----- events (raised on background threads) --------------------------

    /// <summary>Raw line just read from the active telemetry link (before parsing).</summary>
    public event EventHandler<string>? LineReceived;

    /// <summary>
    /// Frame parsed and accepted for display. The packet's <see cref="TelemetryPacket.Origin"/>
    /// says whether it is link traffic or historical replay data.
    /// </summary>
    public event EventHandler<TelemetryPacket>? FrameAccepted;

    /// <summary>
    /// Every accepted frame of a stream profile, whichever stream it belongs to.
    /// <see cref="FrameAccepted"/> only carries the primary one, so readouts, map and
    /// graphs never mix two sources.
    /// </summary>
    public event EventHandler<TelemetryPacket>? StreamFrameAccepted;

    /// <summary>The last live frame of whichever source reports position.</summary>
    public TelemetryPacket? LastPositionPacket { get; private set; }

    private DateTimeOffset _lastPositionAt;

    public TimeSpan? LastPositionAge
        => LastPositionPacket is null ? null : DateTimeOffset.UtcNow - _lastPositionAt;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TelemetryPacket> _lastStreamPacket = new();

    /// <summary>The last live frame of each second source, as command baselines.</summary>
    public IReadOnlyDictionary<string, SourceBaseline> SecondaryBaselines()
        => _lastStreamPacket.ToDictionary(
            pair => pair.Key,
            pair => new SourceBaseline(
                pair.Value.Container.PacketCount, pair.Value.Container.CmdEcho, pair.Value.Container.Mode));

    /// <summary>Time since the last live frame of a stream; null when never heard.</summary>
    public TimeSpan? StreamAge(string stream)
        => _streamSeen.TryGetValue(stream, out DateTimeOffset at) ? DateTimeOffset.UtcNow - at : null;

    /// <summary>Raised when recorded data is cleared before or after a session review.</summary>
    public event EventHandler? HistoryReset;

    public void ResetHistory() => HistoryReset?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised when the MQTT broker is reached again.</summary>
    public event EventHandler? MqttRecovered;

    /// <summary>Link frame rejected by the parser; carries the reason and the counters.</summary>
    public event EventHandler<ParseResult>? FrameRejected;

    /// <summary>Line the CMD console should append (notices such as the pressure banner).</summary>
    public event EventHandler<string>? ConsoleLine;

    /// <summary>Raw line successfully written to the active link (manual commands only).</summary>
    public event EventHandler<string>? LineTransmitted;

    /// <summary>Replay SIMP line for the serial monitor, prefixed with its origin.</summary>
    public event EventHandler<string>? SerialConsoleLine;

    /// <summary>Telemetry link failure (yanked cable, connection reset, buffer overflow, ...).</summary>
    public event EventHandler<string>? SerialFaulted;

    /// <summary>The active link opened, closed or failed over to another endpoint.</summary>
    public event EventHandler? LinkStateChanged;

    /// <summary>MQTT link failure; the publisher stays alive and counts drops.</summary>
    public event EventHandler<string>? MqttFaulted;

    /// <summary>Raised when Save() swaps the publisher (running state may have changed).</summary>
    public event EventHandler? MqttChanged;

    /// <summary>Raised after ApplyProfile() swaps the mission profile live.</summary>
    public event EventHandler? ProfileChanged;

    /// <summary>Raised when the manual GCS position changes in settings.</summary>
    public event EventHandler? GcsLocationChanged;

    /// <summary>Raised when the operator changes metric/imperial display units.</summary>
    public event EventHandler? UnitsChanged;

    /// <summary>Raised when the saved MapTiler key changes.</summary>
    public event EventHandler? MapSourceChanged;

    /// <summary>Raised when the radial geofence radius changes.</summary>
    public event EventHandler? GeofenceChanged;

    /// <summary>Replay started, stopped or ran out of rows.</summary>
    public event EventHandler? ReplayStateChanged;

    // ----- settings -------------------------------------------------------

    /// <summary>
    /// Applies new settings to every affected service and persists them.
    /// Returns false only when the file could not be written (reason in SettingsStore.LastError);
    /// the in-memory settings are updated either way.
    /// </summary>
    /// <summary>
    /// Saves which readouts are shown. Display only, so the parser, links, loggers and MQTT
    /// of a running flight are left exactly as they are.
    /// </summary>
    public bool SaveReadouts(IReadOnlyDictionary<string, string[]> readouts)
    {
        lock (_gate)
            Settings = Settings with { Readouts = readouts };

        return SettingsStore.Save(Settings);
    }

    public bool Save(AppSettings settings)
    {
        lock (_gate)
        {
            settings = settings.Normalized();

            // Parser: rebuilt so the team id gate follows the new settings.
            _parser = CreateParser(settings, Profile);

            // Telemetry link: rebuilt only when its kind or endpoint actually changed,
            // so a team or MQTT edit never disturbs a live connection.
            if (LinkConfigChanged(settings))
                SwapLink(settings);

            // CSV logger: file names depend on the team id, so active logs are rotated
            // onto files of the new team before continuing.
            if (!RotateLogger(settings))
            {
                // LastError already set by the logger; keep going with the old options.
            }

            // MQTT: options are immutable on the publisher, so swap it out.
            SwapPublisher(settings);

            // Simulation: command prefix uses the team id.
            Replay.TeamId = settings.TeamId;

            // The capture file name follows the station team, but an open capture must
            // keep its original name so a live session is never split by a settings edit.
            if (!RawRecorder.IsRecording)
                RawRecorder.TeamId = settings.TeamId;

            bool locationChanged = Settings.GcsLatitude != settings.GcsLatitude
                || Settings.GcsLongitude != settings.GcsLongitude;
            bool unitsChanged = !string.Equals(
                Settings.Units, settings.Units, StringComparison.OrdinalIgnoreCase);
            bool geofenceChanged = Settings.GeofenceRadiusMeters != settings.GeofenceRadiusMeters;

            bool mapKeyChanged = Settings.MapTilerKey != settings.MapTilerKey
                || Settings.OfflineMapPath != settings.OfflineMapPath
                // A file that failed to open is tried again on the next save.
                || settings.OfflineMapPath.Length > 0;

            Settings = settings;

            if (mapKeyChanged)
                MapSourceChanged?.Invoke(this, EventArgs.Empty);
            if (locationChanged)
                GcsLocationChanged?.Invoke(this, EventArgs.Empty);
            if (unitsChanged)
                UnitsChanged?.Invoke(this, EventArgs.Empty);
            if (geofenceChanged)
                GeofenceChanged?.Invoke(this, EventArgs.Empty);
        }

        return SettingsStore.Save(settings);
    }

    // ----- mission profile --------------------------------------------------

    /// <summary>
    /// Swaps the mission profile live: the parser is rebuilt against the new wire
    /// format, the CSV logger is rotated onto payload files matching the new payload
    /// count (switch states are preserved), the selection is persisted, and
    /// <see cref="ProfileChanged"/> tells the view models to rebuild their
    /// profile-derived collections (payload cards, twin pods, command chips).
    /// Returns false only when the settings file could not be written.
    /// </summary>
    public bool ApplyProfile(MissionProfile profile, string? path, string? error = null)
    {
        lock (_gate)
        {
            Profile = profile;
            ProfileError = error;

            // Parser: rebuilt so the schema matches the new wire format.
            _parser = CreateParser(Settings, profile);
            Sequence.Reset();
            _streamSeen.Clear();
            _lastStreamPacket.Clear();
            LastPositionPacket = null;

            // CSV logger: one payload log per payload block, so the count change
            // forces a rotation onto files that match the new profile.
            if (!RotateLoggerForProfile(profile))
            {
                // LastError already set by the logger; keep going with the old options.
            }

            // Remember the operator's pick for the next run.
            Settings = Settings with { ProfilePath = path };
        }

        bool saved = SettingsStore.Save(Settings);

        ProfileChanged?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    /// <summary>
    /// Profile for this run: the persisted picker selection when its file still
    /// exists, else mission-profile.json next to the executable, else the built-in
    /// legacy profile. A rejected file reports the reason, never a dead start.
    /// </summary>
    private static (MissionProfile Profile, string? Error) ResolveProfile(AppSettings settings)
    {
        var loader = new ProfileLoader();

        // A picked file that vanished degrades to the classic lookup, but says so.
        if (!string.IsNullOrWhiteSpace(settings.ProfilePath))
        {
            if (File.Exists(settings.ProfilePath))
                return (loader.LoadOrDefault(settings.ProfilePath), loader.LastError);

            return (
                loader.LoadOrDefault(Path.Combine(AppContext.BaseDirectory, ProfileLoader.FileName)),
                $"Profile '{settings.ProfilePath}' was not found; using the default.");
        }

        return (
            loader.LoadOrDefault(Path.Combine(AppContext.BaseDirectory, ProfileLoader.FileName)),
            loader.LastError);
    }

    // ----- link ------------------------------------------------------------

    /// <summary>
    /// Opens the telemetry link. For a serial link the given port/baud (the dropdown
    /// selection) become the endpoint; the choice is persisted only once the port is
    /// open, like the legacy GUI which remembered a working link. False with the reason
    /// in <see cref="LinkManager.LastError"/>.
    /// </summary>
    public bool ConnectLink(SerialPortOptions? serial = null)
    {
        if (_disposed)
            return false;

        _wantLink = true;
        _silentLink.Forget();

        if (serial is not null && Settings.Link.IsSerial && Settings.Serial != serial)
        {
            // Swap the adapter first so it opens exactly what the operator just picked.
            SwapLink((Settings with { Serial = serial }).Normalized());
            _wantLink = true;
        }

        bool opened;
        lock (_reconnectGate)
        {
            opened = !_disposed && _links.Open();
        }

        if (!opened)
        {
            EventLog.Write(
                FlightEventKind.Link,
                FlightEventSeverity.Warning,
                "Telemetry link could not open",
                _links.LastError,
                "link");
            ScheduleReconnect("open failed");
            return false;
        }

        CancelReconnect();

        // Remember the working link for the next run.
        SettingsStore.Save(Settings);
        EventLog.Write(
            FlightEventKind.Link,
            FlightEventSeverity.Info,
            "Telemetry link opened",
            _links.Active?.Description,
            "link");
        return true;
    }

    /// <summary>Closes the active link (the configuration stays, so it can reopen).</summary>
    public void DisconnectLink()
    {
        if (_disposed)
            return;

        _wantLink = false;
        _silentLink.Forget();
        CancelReconnect();

        bool wasOpen = LinkConnected;
        lock (_reconnectGate)
        {
            _links.Close();
        }

        // Also when no link was open, for example while waiting to reconnect.
        _awake.Set(false);

        if (wasOpen)
        {
            EventLog.Write(
                FlightEventKind.Link,
                FlightEventSeverity.Warning,
                "Telemetry link closed by the operator",
                source: "link");
        }
    }

    /// <summary>
    /// Opens the saved link after startup when the operator enabled auto-connect.
    /// A missing serial port is not an error; the readiness strip reports it.
    /// </summary>
    public void StartAutoConnect()
    {
        if (_disposed || LinkConnected || !Settings.AutoConnect)
            return;

        if (Settings.Link.IsSerial && string.IsNullOrWhiteSpace(Settings.Serial.PortName))
        {
            EventLog.Write(
                FlightEventKind.Link,
                FlightEventSeverity.Warning,
                "Auto-connect skipped: no serial port saved",
                source: "link");
            return;
        }

        EventLog.Write(
            FlightEventKind.Link,
            FlightEventSeverity.Info,
            $"Auto-connecting the {Settings.Link.Kind} link",
            source: "link");
        ConnectLink();
    }

    private void ScheduleReconnect(string reason)
    {
        if (_disposed || !_wantLink || !Settings.AutoReconnect)
            return;

        lock (_reconnectGate)
        {
            if (_reconnectCts is not null)
                return;

            _reconnectCts = new CancellationTokenSource();
            CancellationToken token = _reconnectCts.Token;
            _ = Task.Run(() => ReconnectLoopAsync(reason, token));
        }
    }

    private async Task ReconnectLoopAsync(string reason, CancellationToken token)
    {
        EventLog.Write(
            FlightEventKind.Link,
            FlightEventSeverity.Warning,
            "Automatic reconnect armed",
            reason,
            "link");

        int[] delays = { 1, 2, 5, 10, 20, 30 };

        try
        {
            for (int attempt = 1; !token.IsCancellationRequested; attempt++)
            {
                int seconds = delays[Math.Min(attempt - 1, delays.Length - 1)];
                await Task.Delay(TimeSpan.FromSeconds(seconds), token).ConfigureAwait(false);

                if (_disposed || !_wantLink || !Settings.AutoReconnect)
                    break;

                EventLog.Write(
                    FlightEventKind.Link,
                    FlightEventSeverity.Info,
                    $"Reconnect attempt {attempt}",
                    Settings.Link.Kind,
                    "link");

                bool opened;
                lock (_reconnectGate)
                {
                    opened = !_disposed && _links.Open();
                }

                // Disconnect pressed while the link was still opening wins.
                if (opened && !_wantLink)
                {
                    _links.Close();
                    break;
                }

                if (opened)
                {
                    EventLog.Write(
                        FlightEventKind.Link,
                        FlightEventSeverity.Info,
                        "Telemetry link restored automatically",
                        _links.Active?.Description,
                        "link");
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Manual disconnect, settings change or shutdown.
        }
        finally
        {
            ClearReconnectState(token);
        }
    }

    private void CancelReconnect()
    {
        CancellationTokenSource? cts;
        lock (_reconnectGate)
        {
            cts = _reconnectCts;
            _reconnectCts = null;
        }

        try
        {
            cts?.Cancel();
            cts?.Dispose();
        }
        catch
        {
            // Best effort.
        }
    }

    private void ClearReconnectState(CancellationToken token)
    {
        lock (_reconnectGate)
        {
            if (_reconnectCts is { } cts && cts.Token == token)
            {
                _reconnectCts = null;
                cts.Dispose();
            }
        }
    }

    /// <summary>Writes a command to the telemetry link. False when nothing is connected.</summary>
    public bool SendToSerial(string data)
    {
        if (_disposed || !_links.Send(data))
            return false;

        RawRecorder.Write(RawLineKind.Tx, data);
        LineTransmitted?.Invoke(this, data);
        return true;
    }

    /// <summary>
    /// Pushes one historical session line through the parse pipeline as replay data.
    /// It never touches the live link, CSV logs, MQTT, session recording or health; it is
    /// only there to drive the map, readouts and charts during post-flight review.
    /// </summary>
    public bool ApplyReplayLine(string line, int? teamId = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(line))
            return false;

        // A session recorded under another team must still parse when the station's
        // team id has changed since then. Use the recorded team only for this line; the
        // live parser is never reconfigured.
        TelemetryParser parser = teamId != Settings.TeamId
            ? new TelemetryParser(Profile.ToParserOptions(teamId), Profile.ToTelemetrySchema())
            : _parser;

        ParseResult result = parser.Parse(line);
        if (!result.Success || result.Packet is null)
            return false;

        TelemetryPacket packet = result.Packet with { Origin = TelemetryOrigin.Replay };
        Announce(packet);
        return true;
    }

    /// <summary>Appends a line to the CMD console (thread-safe: subscribers marshal).</summary>
    public void EmitConsoleLine(string line) => ConsoleLine?.Invoke(this, line);

    // ----- simulation -----------------------------------------------------

    /// <summary>Raised after a CSV import so the CSV Data tab can reload its rows.</summary>
    public event EventHandler? SimulationImported;

    /// <summary>Last simulation/import failure, surfaced by the simulation panel.</summary>
    public string? SimulationError { get; private set; }

    /// <summary>
    /// Imports the simulation CSV (legacy Import button). Kept here so the replay engine
    /// and the CSV Data tab read one source of truth.
    ///
    /// Deviation from the legacy lazy load, on purpose: the rows are bound at import so
    /// the engine replays exactly the file just picked (a second import used to leave the
    /// first file's rows loaded), and a flight log is rebuilt into wire frames through
    /// the mission profile's field definitions right here — a failure surfaces as
    /// <see cref="SimulationError"/> instead of a replay that silently moves nothing.
    /// </summary>
    public bool ImportSimulationCsv(string path)
    {
        if (_disposed)
            return false;

        var ok = SimulationSource.Load(path);
        if (ok)
        {
            IReadOnlyList<CsvRow> rows = SimulationSource.Rows;

            // A flight log (FLIGHT_*_C.csv) replays through the profile: its columns are
            // matched to the field definitions and rebuilt into wire frames, the payload
            // logs joining row by row. Bare frame files replay exactly as they are.
            if (SimulationSource.Layout != CsvFileLayout.BareFrames)
            {
                ReplayRebuildResult rebuilt = LogFrameRebuilder.Rebuild(SimulationSource, Profile, path);
                rows = rebuilt.Rows;
                if (rebuilt.Error is not null)
                {
                    ok = false;
                    SimulationError = rebuilt.Error;
                }
            }

            if (ok)
            {
                // Load rewinds everything; a header-only file clears the engine (its
                // "nothing to replay" error surfaces when the replay is started).
                // A new file needs a new approval before anything from it is sent.
                _uplink.Disarm();
                Replay.Load(rows.Count > 0 ? rows : null);
                Replay.Reset();

                _simulationPath = path;
                SimulationError = null;
            }
        }
        else
        {
            SimulationError = SimulationSource.LastError;
        }

        SimulationImported?.Invoke(this, EventArgs.Empty);
        ReplayStateChanged?.Invoke(this, EventArgs.Empty);
        return ok;
    }

    /// <summary>
    /// Starts the SIMP replay. The "Send" button and the CMD,2722,SIMP,PRESSURE branch
    /// share this. Rows come from the last imported CSV; the pressure-simulated banner is
    /// emitted on the console-line channel once the replay has actually started.
    /// Returns false with <see cref="SimulationError"/> when there is nothing to replay.
    /// </summary>
    public bool StartSimulation(Func<string, bool>? confirmUplink = null)
    {
        if (_disposed)
            return false;

        if (Replay.Count == 0 && !string.IsNullOrEmpty(_simulationPath))
        {
            if (!Replay.Load(SimulationSource))
            {
                SimulationError = Replay.LastError ?? SimulationSource.LastError ?? "No CSV imported.";
                ReplayStateChanged?.Invoke(this, EventArgs.Empty);
                return false;
            }
        }

        if (Replay.Count == 0)
        {
            SimulationError = "Import a CSV file first.";
            ReplayStateChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }

        if (LinkConnected)
        {
            int samples = Replay.Rows.Count(row => PressureProfile.IsPressure(row.PacketType));
            if (samples == 0)
            {
                SimulationError = "This file has no pressure values, so nothing can be sent. "
                    + "Disconnect the link to replay it on the station only.";
                ReplayStateChanged?.Invoke(this, EventArgs.Empty);
                return false;
            }

            if (!_uplink.IsArmed)
            {
                string file = Path.GetFileName(_simulationPath) ?? "the loaded file";
                if (confirmUplink is null || !confirmUplink(
                        $"Transmit {samples} simulated pressure values from {file} to the vehicle?"))
                {
                    SimulationError = "Simulation uplink not approved - nothing was sent.";
                    ReplayStateChanged?.Invoke(this, EventArgs.Empty);
                    return false;
                }

                _uplink.Arm();
                EventLog.Write(
                    FlightEventKind.Command,
                    FlightEventSeverity.Warning,
                    "Simulation uplink started",
                    $"{samples} pressure values from {file}",
                    "command");
            }
        }

        // Pressing Send after a natural finish starts a new run instead of demanding a
        // separate reset; the station has no other affordance for that.
        if (Replay.IsFinished)
            Replay.Reset();

        // Only announce a fresh replay that actually started; resuming a paused or
        // stopped run must not print the pressure banner again.
        bool announce = !Replay.IsRunning && Replay.CurrentIndex == 0;
        var started = Replay.Start();
        SimulationError = started ? null : Replay.LastError;

        if (started && announce)
            EmitConsoleLine(ReplayEngine.SimulationBanner + "\r");

        ReplayStateChanged?.Invoke(this, EventArgs.Empty);
        return started;
    }

    /// <summary>Stops and rewinds the replay (SIM,DISABLE and CR,RESET parity).</summary>
    public void StopSimulation()
    {
        if (_disposed)
            return;

        _uplink.Disarm();
        Replay.Stop();
        Replay.Reset();
        SimulationError = Replay.LastError;
        ReplayStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Suspends a running replay without losing its position or station state.</summary>
    public void PauseSimulation()
    {
        if (_disposed)
            return;

        if (Replay.Pause())
            ReplayStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Resumes a paused replay from its current row.</summary>
    public void ResumeSimulation()
    {
        if (_disposed)
            return;

        if (Replay.Resume())
            ReplayStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Moves the replay play head; the next tick continues from there.</summary>
    public void SeekSimulation(int index)
    {
        if (_disposed)
            return;

        if (Replay.Seek(index))
            ReplayStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Playback speed multiplier mapped onto the engine's tick interval.</summary>
    public void SetReplaySpeed(double speed)
    {
        if (_disposed || speed <= 0)
            return;

        Replay.Interval = (int)Math.Round(ReplayEngine.DefaultIntervalMilliseconds / speed);
        ReplayStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Loop at the end instead of stopping and resetting the station.</summary>
    public void SetReplayLoop(bool loop)
    {
        if (_disposed)
            return;

        Replay.Loop = loop;
        ReplayStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ----- pipeline -------------------------------------------------------

    private void OnLinkLineReceived(object? sender, string line)
    {
        if (_disposed)
            return;

        RawRecorder.Write(RawLineKind.Rx, line);
        LineReceived?.Invoke(this, line);
        ProcessLine(line, TelemetryOrigin.Link);
    }

    private void OnLinkFaulted(object? sender, string message)
    {
        if (_disposed)
            return;

        RawRecorder.Write(RawLineKind.Fault, message);
        EventLog.Write(FlightEventKind.Link, FlightEventSeverity.Danger, "Telemetry link fault", message, "link");
        SerialFaulted?.Invoke(this, message);
        ScheduleReconnect("fault");
    }

    private void ProcessLine(string line, TelemetryOrigin origin)
    {
        ParseResult result = _parser.Parse(line);

        if (result.Success)
        {
            TelemetryPacket packet = origin == TelemetryOrigin.Link
                ? result.Packet!
                : result.Packet! with { Origin = TelemetryOrigin.Replay };

            if (origin == TelemetryOrigin.Link)
            {
                // Logging is a no-op while no log switch is on. Replay rows already came
                // from a CSV; appending them to the live log would falsify that file.
                CsvLogger.Write(packet);
                ReportCsvWrite();
                SessionRecorder.Record(packet);

                // Any stream proves the link is alive; only the primary one proves
                // the vehicle is being heard.
                DateTimeOffset now = DateTimeOffset.UtcNow;
                _silentLink.Progress(now);

                if (packet.Stream is { } source)
                {
                    _streamSeen[source] = now;
                    if (!packet.IsPrimary)
                    {
                        _lastStreamPacket[source] = packet;
                        Commands.Observe(packet.Container, now, packet.Has(FieldRoles.PacketCount), source);
                    }
                }

                if (packet.SuppliesPosition)
                {
                    LastPositionPacket = packet;
                    _lastPositionAt = now;
                }

                if (packet.IsPrimary)
                {
                    LastLivePacket = packet;
                    LastLiveFrameAt = now;
                    bool counted = packet.Stream is null
                        ? _parser.Schema.HasContainerField("packetCount")
                        : packet.Has(FieldRoles.PacketCount);
                    Commands.Observe(packet.Container, now, packet.Has(FieldRoles.PacketCount));

                    if (counted)
                        LogSequenceObservation(Sequence.Observe(packet.Container.PacketCount, now));

                    LogTelemetryTransition(packet);
                }

                if (Mqtt.Enabled)
                    Mqtt.Publish(line);
            }

            Announce(packet);
        }
        else if (origin == TelemetryOrigin.Link)
        {
            // A malformed replay row is not a link reject; it must not move the live
            // health pill or clear a genuine link fault.
            SessionRecorder.RecordReject();
            LogReject(result);
            FrameRejected?.Invoke(this, result);
        }
    }

    /// <summary>A lost CSV row is lost flight data, so it raises an alarm while it lasts.</summary>
    private void ReportCsvWrite()
    {
        if (CsvLogger.WriteError is { } error)
            Alarms.Raise("csv.write", AlarmSeverity.Danger, "CSV LOG WRITE FAILED", error);
        else
            Alarms.Clear("csv.write");
    }

    /// <summary>
    /// Logs mode and software-state edges once each. The first frame establishes the
    /// baseline without an event; subsequent changes are what an incident review needs.
    /// </summary>
    private void Announce(TelemetryPacket packet)
    {
        if (packet.Stream is not null)
            StreamFrameAccepted?.Invoke(this, packet);

        if (packet.IsPrimary)
            FrameAccepted?.Invoke(this, packet);
    }

    private void LogTelemetryTransition(TelemetryPacket packet)
    {
        ContainerTelemetry container = packet.Container;

        if (packet.Has(FieldRoles.Mode) && !string.Equals(_lastMode, container.Mode, StringComparison.Ordinal))
        {
            string? previous = _lastMode;
            _lastMode = container.Mode;
            if (previous is not null)
            {
                EventLog.Write(
                    FlightEventKind.Telemetry,
                    FlightEventSeverity.Info,
                    $"Mode changed: {Display(previous)} -> {Display(container.Mode)}",
                    source: "telemetry");
            }
        }

        if (packet.Has(FieldRoles.State)
            && !string.Equals(_lastSoftwareState, container.SoftwareState, StringComparison.Ordinal))
        {
            string? previous = _lastSoftwareState;
            _lastSoftwareState = container.SoftwareState;
            if (previous is not null)
            {
                EventLog.Write(
                    FlightEventKind.Telemetry,
                    FlightEventSeverity.Info,
                    $"Software state changed: {Display(previous)} -> {Display(container.SoftwareState)}",
                    source: "telemetry");
            }
        }
    }

    /// <summary>
    /// Counts every reject but writes at most one event every five seconds. A noisy
    /// mismatch would otherwise turn the event log into a copy of the raw capture.
    /// </summary>
    private void LogReject(ParseResult result)
    {
        _rejectedSinceEvent++;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (now - _lastRejectEventAt < TimeSpan.FromSeconds(5))
            return;

        int count = _rejectedSinceEvent;
        _rejectedSinceEvent = 0;
        _lastRejectEventAt = now;

        string reason = result.Message ?? result.Error.ToString();
        EventLog.Write(
            FlightEventKind.Telemetry,
            FlightEventSeverity.Warning,
            count == 1 ? $"Frame rejected: {reason}" : $"{count} frames rejected: {reason}",
            source: "telemetry");
    }

    /// <summary>
    /// Logs packet-counter resets immediately and batches forward gaps: a lost frame is
    /// an integrity fact worth keeping, but one noisy link must not flood the event log.
    /// </summary>
    private void LogSequenceObservation(PacketSequenceObservation observation)
    {
        if (observation.IsReset)
        {
            EventLog.Write(
                FlightEventKind.Telemetry,
                FlightEventSeverity.Info,
                $"Packet counter reset to {observation.PacketCount}",
                "The firmware restarted its counter; this is not counted as frame loss.",
                "telemetry");
        }

        if (observation.MissingFrames <= 0)
            return;

        _missingSinceEvent += observation.MissingFrames;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (now - _lastGapEventAt < TimeSpan.FromSeconds(5))
            return;

        long missing = _missingSinceEvent;
        _missingSinceEvent = 0;
        _lastGapEventAt = now;

        EventLog.Write(
            FlightEventKind.Telemetry,
            FlightEventSeverity.Warning,
            missing == 1
                ? "Telemetry gap: 1 frame missing"
                : $"Telemetry gap: {missing} frames missing",
            $"Packet {observation.PacketCount} followed the gap.",
            "telemetry");
    }

    private static string Display(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;

    /// <summary>The bytes of one simulated value: the profile's own command, or the reference one.</summary>
    private string SimulationWire(ReplayFrameEventArgs frame)
    {
        if (Profile.SimulationCommand is not { } template)
            return frame.Command;

        var value = new Dictionary<string, string> { ["value"] = frame.PacketType };
        return Profile.Wire.Frame(
            CommandTemplate.Render(template, ',', Settings.TeamId?.ToString(CultureInfo.InvariantCulture), value));
    }

    /// <summary>The monitor shows what was really sent.</summary>
    private string SimulationConsole(ReplayFrameEventArgs frame, string wire)
        => Profile.SimulationCommand is null ? frame.ConsoleLine : wire.TrimEnd('\r', '\n') + "\n";

    private void OnReplayFrameEmitted(object? sender, ReplayFrameEventArgs e)
    {
        if (_disposed)
            return;

        // Parity with timerSimulation_Tick: the SIMP command goes out on the wire and the
        // console line lands in the serial monitor (legacy wrote it to SerialDataTextBox).
        switch (_uplink.Decide(LinkConnected, e.IsTransmittable))
        {
            case UplinkDecision.Hold:
                // A link came up under a replay the operator never approved for it.
                // Keep the row and wait for Send, which asks first.
                if (Replay.Pause())
                    Replay.Seek(e.Index);
                SerialConsoleLine?.Invoke(this,
                    ReplayConsolePrefix + "Replay paused: link connected. Press Send to transmit.\n");
                ReplayStateChanged?.Invoke(this, EventArgs.Empty);
                return;

            case UplinkDecision.Send:
                string command = SimulationWire(e);
                _links.Send(command);
                RawRecorder.Write(RawLineKind.Replay, command);
                SerialConsoleLine?.Invoke(this, ReplayConsolePrefix + SimulationConsole(e, command));
                break;

            case UplinkDecision.Local:
                string local = SimulationWire(e);
                RawRecorder.Write(RawLineKind.Replay, local);
                SerialConsoleLine?.Invoke(this, ReplayConsolePrefix + SimulationConsole(e, local));
                break;
        }

        // Deviation from the base GUI, on purpose: without hardware the base GUI just
        // showed a silent port. Here the frame is also parsed locally while the link
        // is down, so map markers and graphs move during a pure desktop replay. The
        // Replay origin keeps that data out of live health, CSV logging and MQTT.
        if (!LinkConnected)
            ProcessLine(e.TelemetryLine, TelemetryOrigin.Replay);

        ReplayStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ----- helpers --------------------------------------------------------

    private static TelemetryParser CreateParser(AppSettings settings, MissionProfile profile)
        => new(
            // Envelope, delimiter and field layout come from the mission profile; the
            // team gate is set only for a configured team (a team-less station accepts
            // every frame, and a wire format without a team field ignores the gate).
            profile.ToParserOptions(settings.TeamId),
            profile.ToTelemetrySchema());

    private void AttachLinkManager(LinkManager links)
    {
        links.LineReceived += OnLinkLineReceived;
        links.Faulted += OnLinkFaulted;
        links.ActiveChanged += OnActiveLinkChanged;
    }

    private void DetachLinkManager(LinkManager links)
    {
        links.LineReceived -= OnLinkLineReceived;
        links.Faulted -= OnLinkFaulted;
        links.ActiveChanged -= OnActiveLinkChanged;
    }

    private void OnActiveLinkChanged(object? sender, ITelemetryLink? link)
    {
        if (link is null)
        {
            _uplink.Disarm();
            _silentLink.LinkClosed();
            if (_wantLink && !_disposed)
                ScheduleReconnect("active link lost");
        }
        else
        {
            _silentLink.LinkOpened(DateTimeOffset.UtcNow);
            Interlocked.Exchange(ref _silentLinkRestarting, 0);
        }

        // A sleeping laptop loses the flight.
        _awake.Set(link is not null || (_wantLink && Settings.AutoReconnect && !_disposed));

        LinkStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>True while the station is holding off sleep and screen blanking.</summary>
    public bool KeepsAwake => _awake.IsActive;

    /// <summary>
    /// Restarts an open link that has gone silent. A serial port or TCP socket can stay
    /// "connected" with the radio dead; closing and reopening is the only recovery the
    /// station can perform without operator input. The 30 s cooldown prevents a powered
    /// off vehicle from causing a reconnect loop every few seconds.
    /// </summary>
    private void CheckSilentLink()
    {
        if (_disposed
            || !_wantLink
            || !Settings.AutoReconnect
            || !LinkConnected
            || Settings.SilentLinkTimeoutSeconds <= 0)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _silentLinkRestarting, 1, 0) != 0)
            return;

        try
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            TimeSpan timeout = TimeSpan.FromSeconds(Settings.SilentLinkTimeoutSeconds);
            if (!_silentLink.ShouldRestart(now, timeout))
                return;

            TimeSpan cooldown = TimeSpan.FromSeconds(Math.Max(30, Settings.SilentLinkTimeoutSeconds));
            if (now - _lastSilentRestartAt < cooldown)
                return;

            _lastSilentRestartAt = now;

            EventLog.Write(
                FlightEventKind.Link,
                FlightEventSeverity.Warning,
                "Telemetry link silent; restarting it",
                $"No accepted frame for at least {Settings.SilentLinkTimeoutSeconds} s.",
                "link");

            lock (_reconnectGate)
            {
                _links.Close();
            }

            // Close raises ActiveChanged(null), which schedules the reconnect; calling it
            // here as well is harmless and keeps the path explicit if that ever changes.
            ScheduleReconnect("silent link");
        }
        finally
        {
            Interlocked.Exchange(ref _silentLinkRestarting, 0);
        }
    }

    private LinkManager CreateLinkManager(AppSettings settings)
    {
        var links = new List<ITelemetryLink>
        {
            CreateLink(settings.Link, settings.Serial),
        };

        if (settings.BackupLink is { } backup && !backup.IsSerial)
            links.Add(CreateLink(backup, settings.Serial));

        return new LinkManager(links);
    }

    private ITelemetryLink CreateLink(LinkOptions options, SerialPortOptions serial)
    {
        return options.Kind switch
        {
            LinkOptions.TcpKind => new TcpTelemetryLink(options.TcpHost, options.TcpPort),
            LinkOptions.UdpKind => new UdpTelemetryLink(
                options.UdpListenPort, options.UdpRemoteHost, options.UdpRemotePort,
                options.UdpAllowedSender),

            // Serial wraps the shared source, so the port picker in the status rail
            // and the pipeline see exactly the same connection.
            _ => new SerialTelemetryLink(Serial, serial),
        };
    }

    /// <summary>True when the link kind or its live endpoint would change.</summary>
    private bool LinkConfigChanged(AppSettings next)
        => Settings.Link != next.Link
        || Settings.BackupLink != next.BackupLink
        || (next.Link.IsSerial && Settings.Serial != next.Serial);

    /// <summary>Swaps the link manager for a new configuration and updates <see cref="Settings"/>.</summary>
    private void SwapLink(AppSettings settings)
    {
        _wantLink = false;
        CancelReconnect();

        _silentLink.Forget();

        var previous = _links;
        DetachLinkManager(previous);

        // Any serial swap drops the old connection too: the adapter only unhooks, while
        // the source itself is owned by this service. This prevents an orphaned COM port
        // after a baud/terminator change and matches the "reconnect to apply" notice.
        if (Settings.Link.IsSerial)
            Serial.Disconnect();

        _links = CreateLinkManager(settings);
        AttachLinkManager(_links);

        Settings = settings;
        previous.Dispose();
        LinkStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static MqttTelemetryPublisher CreatePublisher(AppSettings settings)
        // Parity: the legacy station only publishes after MQTTButton_Click, so the
        // publisher is created ready-but-idle; Enabled is the gate for the button.
        => new(settings.EffectiveMqtt);

    private void SwapPublisher(AppSettings settings)
    {
        var previous = Mqtt;
        var wasRunning = previous.IsRunning;
        previous.Faulted -= PublisherFaultedRelay;
        previous.Recovered -= PublisherRecovered;
        Alarms.Clear("mqtt.down");

        Mqtt = CreatePublisher(settings);
        Mqtt.Faulted += PublisherFaultedRelay;
        Mqtt.Recovered += PublisherRecovered;

        // Saving settings must not silently stop a link that is already publishing.
        if (wasRunning && Mqtt.Enabled)
            _ = Mqtt.Start();

        MqttChanged?.Invoke(this, EventArgs.Empty);

        _ = Task.Run(async () =>
        {
            try
            {
                await previous.StopAsync().ConfigureAwait(false);
                await previous.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Swallow: the new publisher is already live.
            }
        });
    }

    private void PublisherFaultedRelay(object? sender, string message)
    {
        Alarms.Raise("mqtt.down", AlarmSeverity.Warning, "MQTT BROKER UNREACHABLE",
            $"{message} Retrying.");
        MqttFaulted?.Invoke(this, message);
    }

    private void PublisherRecovered(object? sender, EventArgs e)
    {
        Alarms.Clear("mqtt.down");
        MqttRecovered?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Re-creates the CSV logger when the team id changed so the file names follow it.
    /// Returns false when a file could not be reopened; LastError carries the reason.
    /// </summary>
    /// <summary>
    /// Sends the CSV logs to one flight's folder, or back to the shared log folder when
    /// <paramref name="directory"/> is null. A failure leaves them where they were.
    /// </summary>
    public void SetLogDirectory(string? directory)
    {
        string target = directory ?? GcsDataPaths.LogDataDirectory;

        if (CsvLogger.MoveTo(target))
        {
            _logDirectory = target;
            Alarms.Clear("csv.folder");
            return;
        }

        Alarms.Raise("csv.folder", AlarmSeverity.Danger, "CSV LOGS NOT MOVED", CsvLogger.LastError ?? target);
    }

    private string _logDirectory = GcsDataPaths.LogDataDirectory;

    private bool RotateLogger(AppSettings settings)
    {
        if (CsvLogger.Options.TeamId == settings.TeamId)
            return true;

        var enabled = CsvLogger.EnabledKinds;

        CsvLogger.Dispose();

        var logger = new TelemetryCsvLogger(new CsvLogOptions
        {
            Directory = _logDirectory,
            TeamId = settings.TeamId,
            PayloadCount = Profile.Payloads.Count,
        }, Profile);
        CsvLogger = logger;

        var ok = true;
        foreach (var kind in enabled)
            ok &= logger.Start(kind);

        return ok;
    }

    private bool RotateLoggerForProfile(MissionProfile profile)
    {
        // Same payload count means same file set; the wire columns of a live flight
        // stay as they were until the operator restarts logging anyway.
        // Stream files and columns belong to one profile, so those always rotate.
        if (CsvLogger.Options.PayloadCount == profile.Payloads.Count
            && profile.Streams.Count == 0
            && !_loggerHasStreams)
        {
            return true;
        }

        _loggerHasStreams = profile.Streams.Count > 0;

        var enabled = CsvLogger.EnabledKinds;

        CsvLogger.Dispose();

        var logger = new TelemetryCsvLogger(new CsvLogOptions
        {
            Directory = _logDirectory,
            TeamId = Settings.TeamId,
            PayloadCount = profile.Payloads.Count,
        }, profile);
        CsvLogger = logger;

        var ok = true;
        foreach (var kind in enabled)
            ok &= logger.Start(kind);

        return ok;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _wantLink = false;
            CancelReconnect();
            _silentLinkTimer.Dispose();
            _silentLink.LinkClosed();

            _links.LineReceived -= OnLinkLineReceived;
            _links.Faulted -= OnLinkFaulted;
            Replay.FrameEmitted -= OnReplayFrameEmitted;

            try
            {
                Replay.Stop();
            }
            catch
            {
                // Best effort on shutdown.
            }

            _links.Dispose();
            _awake.Dispose();
            Serial.Dispose();
            Replay.Dispose();
            CsvLogger.Dispose();
            RawRecorder.Dispose();
            SessionRecorder.Dispose();
            EventLog.Write(
                FlightEventKind.Note,
                FlightEventSeverity.Info,
                "Station stopped",
                source: "station");
            EventLog.Dispose();
            Commands.Dispose();
            Camera.Dispose();

            try
            {
                Mqtt.StopAsync().GetAwaiter().GetResult();
                Mqtt.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            catch
            {
                // Never block app exit on a broker.
            }
        }
    }
}
