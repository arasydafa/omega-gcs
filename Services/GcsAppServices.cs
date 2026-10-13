using System.IO;
using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using Gcs.Logging;
using Gcs.Simulation;
using Gcs.Transport.Mqtt;
using Gcs.Transport.Serial;
using Gcs.Transport.Settings;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Composition root of the WPF app. Owns every long-lived service and wires the data
/// flow that used to live inside Form1.cs:
///
///   serial line ──▶ TelemetryParser ──▶ TelemetryCsvLogger (3 CSVs, opt-in per file)
///                                   └─▶ MqttTelemetryPublisher (opt-in)
///                                   └─▶ FrameAccepted / FrameRejected (UI, via events)
///
///   ReplayEngine tick ──▶ #CMD,&lt;team&gt;,SIMP,&lt;type&gt;~ ──▶ serial port
///                       └─▶ console line (CMD window)
///                       └─▶ local parse when the serial port is down, so the map and
///                           the graphs still move while replaying without hardware.
///
/// No UI types in here. Events are raised on background threads (serial reader, replay
/// timer), so view models must marshal to the dispatcher themselves.
/// </summary>
public sealed class GcsAppServices : IDisposable
{
    private readonly object _gate = new();
    private bool _disposed;

    /// <summary>Swapped when the team id changes (see <see cref="Save"/>).</summary>
    private TelemetryParser _parser;

    /// <summary>Path of the CSV last imported for the SIMP replay.</summary>
    private string? _simulationPath;

    public GcsAppServices()
    {
        SettingsStore = new AppSettingsStore();
        Settings = SettingsStore.Load();

        // Mission profile: wire format plus command table. mission-profile.json next to
        // the executable overrides the built-in legacy profile; an unreadable or invalid
        // file falls back to legacy with the reason in ProfileError, never a dead start.
        var profileLoader = new ProfileLoader();
        Profile = profileLoader.LoadOrDefault(
            Path.Combine(AppContext.BaseDirectory, ProfileLoader.FileName));
        ProfileError = profileLoader.LastError;

        _parser = CreateParser(Settings, Profile);

        Serial = new SerialTelemetrySource();
        Serial.LineReceived += OnSerialLineReceived;
        Serial.Faulted += (_, message) => SerialFaulted?.Invoke(this, message);

        CsvLogger = new TelemetryCsvLogger(new CsvLogOptions
        {
            TeamId = Settings.TeamId,
        });

        Mqtt = CreatePublisher(Settings);
        Mqtt.Faulted += PublisherFaultedRelay;

        SimulationSource = new CsvTelemetrySource();
        Replay = new ReplayEngine { TeamId = Settings.TeamId };
        Replay.FrameEmitted += OnReplayFrameEmitted;
        Replay.Finished += (_, _) => ReplayStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ----- owned services -------------------------------------------------

    public AppSettingsStore SettingsStore { get; }

    public AppSettings Settings { get; private set; }

    /// <summary>Active mission profile: wire format, field layout and command table.</summary>
    public MissionProfile Profile { get; }

    /// <summary>Why the profile file was rejected (when it was); legacy profile is active.</summary>
    public string? ProfileError { get; }

    public TelemetryParser Parser => _parser;

    public SerialTelemetrySource Serial { get; }

    public TelemetryCsvLogger CsvLogger { get; private set; }

    public MqttTelemetryPublisher Mqtt { get; private set; }

    public CsvTelemetrySource SimulationSource { get; }

    public ReplayEngine Replay { get; }

    // ----- events (raised on background threads) --------------------------

    /// <summary>Raw line just read from the serial port (before parsing).</summary>
    public event EventHandler<string>? LineReceived;

    /// <summary>Frame parsed and accepted: display it, log it, publish it.</summary>
    public event EventHandler<TelemetryPacket>? FrameAccepted;

    /// <summary>Frame rejected by the parser; carries the reason and the counters.</summary>
    public event EventHandler<ParseResult>? FrameRejected;

    /// <summary>Line the CMD console should append (notices such as the pressure banner).</summary>
    public event EventHandler<string>? ConsoleLine;

    /// <summary>Line the serial monitor should append (replay SIMP commands).</summary>
    public event EventHandler<string>? SerialConsoleLine;

    /// <summary>Serial port level failure (yanked cable, buffer overflow, ...).</summary>
    public event EventHandler<string>? SerialFaulted;

    /// <summary>MQTT link failure; the publisher stays alive and counts drops.</summary>
    public event EventHandler<string>? MqttFaulted;

    /// <summary>Raised when Save() swaps the publisher (running state may have changed).</summary>
    public event EventHandler? MqttChanged;

    /// <summary>Replay started, stopped or ran out of rows.</summary>
    public event EventHandler? ReplayStateChanged;

    // ----- settings -------------------------------------------------------

    /// <summary>
    /// Applies new settings to every affected service and persists them.
    /// Returns false only when the file could not be written (reason in SettingsStore.LastError);
    /// the in-memory settings are updated either way.
    /// </summary>
    public bool Save(AppSettings settings)
    {
        lock (_gate)
        {
            settings = settings.Normalized();

            // Parser: rebuilt so the team id gate follows the new settings.
            _parser = CreateParser(settings, Profile);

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

            Settings = settings;
        }

        return SettingsStore.Save(settings);
    }

    // ----- serial ---------------------------------------------------------

    /// <summary>Writes a command to the telemetry link. False when nothing is connected.</summary>
    public bool SendToSerial(string data) => !_disposed && Serial.Send(data);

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
    /// </summary>
    public bool ImportSimulationCsv(string path)
    {
        if (_disposed)
            return false;

        var ok = SimulationSource.Load(path);
        if (ok)
        {
            _simulationPath = path;
            SimulationError = null;

            // A new file means a fresh replay (legacy timerCSV = 0).
            Replay.Stop();
            Replay.Reset();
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
    /// emitted on the console-line channel first, exactly where the legacy GUI appended it.
    /// Returns false with <see cref="SimulationError"/> when there is nothing to replay.
    /// </summary>
    public bool StartSimulation()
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

        EmitConsoleLine(ReplayEngine.SimulationBanner + "\r");

        var started = Replay.Start();
        SimulationError = started ? null : Replay.LastError;
        ReplayStateChanged?.Invoke(this, EventArgs.Empty);
        return started;
    }

    /// <summary>Stops and rewinds the replay (SIM,DISABLE and CR,RESET parity).</summary>
    public void StopSimulation()
    {
        if (_disposed)
            return;

        Replay.Stop();
        Replay.Reset();
        SimulationError = Replay.LastError;
        ReplayStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ----- pipeline -------------------------------------------------------

    private void OnSerialLineReceived(object? sender, string line)
    {
        if (_disposed)
            return;

        LineReceived?.Invoke(this, line);
        ProcessLine(line, fromSerial: true);
    }

    private void ProcessLine(string line, bool fromSerial)
    {
        ParseResult result = _parser.Parse(line);

        if (result.Success)
        {
            // Logging is a no-op while all three files are stopped.
            CsvLogger.Write(result.Packet!);

            if (fromSerial && Mqtt.Enabled)
                Mqtt.Publish(line);

            FrameAccepted?.Invoke(this, result.Packet!);
        }
        else
        {
            FrameRejected?.Invoke(this, result);
        }
    }

    private void OnReplayFrameEmitted(object? sender, ReplayFrameEventArgs e)
    {
        if (_disposed)
            return;

        // Parity with timerSimulation_Tick: the SIMP command goes out on the wire and the
        // console line lands in the serial monitor (legacy wrote it to SerialDataTextBox).
        Serial.Send(e.Command);
        SerialConsoleLine?.Invoke(this, e.ConsoleLine);

        // Deviation from the base GUI, on purpose: without hardware the base GUI just
        // showed a silent port. Here the frame is also parsed locally while the serial
        // port is down, so map markers and graphs move during a pure desktop replay.
        if (!Serial.IsConnected)
            ProcessLine(e.TelemetryLine, fromSerial: false);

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

    private static MqttTelemetryPublisher CreatePublisher(AppSettings settings)
        // Parity: the legacy station only publishes after MQTTButton_Click, so the
        // publisher is created ready-but-idle; Enabled is the gate for the button.
        => new(settings.EffectiveMqtt);

    private void SwapPublisher(AppSettings settings)
    {
        var previous = Mqtt;
        var wasRunning = previous.IsRunning;
        previous.Faulted -= PublisherFaultedRelay;

        Mqtt = CreatePublisher(settings);
        Mqtt.Faulted += PublisherFaultedRelay;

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
        => MqttFaulted?.Invoke(this, message);

    /// <summary>
    /// Re-creates the CSV logger when the team id changed so the file names follow it.
    /// Returns false when a file could not be reopened; LastError carries the reason.
    /// </summary>
    private bool RotateLogger(AppSettings settings)
    {
        if (CsvLogger.Options.TeamId == settings.TeamId)
            return true;

        var enabled = Enum.GetValues<CsvLogKind>()
            .Where(CsvLogger.IsEnabled)
            .ToArray();

        CsvLogger.Dispose();

        var logger = new TelemetryCsvLogger(new CsvLogOptions { TeamId = settings.TeamId });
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

            Serial.LineReceived -= OnSerialLineReceived;
            Replay.FrameEmitted -= OnReplayFrameEmitted;

            try
            {
                Replay.Stop();
            }
            catch
            {
                // Best effort on shutdown.
            }

            Serial.Dispose();
            Replay.Dispose();
            CsvLogger.Dispose();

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
