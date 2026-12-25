using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Commands;
using Gcs.Core.Models;
using Gcs.Core.Profile;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// CMD console + serial monitor (Operate workspace, bottom strip).
///
/// Parity: the byte-exact echo banners and the serial payload framing are copied from
/// Form1.cs <c>CMDTextBox_KeyPress</c> (L1926-2331). The command table itself comes from
/// the active mission profile (templates, send counts); the built-in legacy profile
/// reproduces the legacy command set exactly. Deviations, all on
/// purpose:
/// - the legacy control mixed input and output in one RichTextBox and re-read line 0 on
///   every key press; here input and output are separate boxes (the typed command is
///   echoed into the console so the transcript stays readable);
/// - the team token must match the configured team id instead of being hard-coded 2722;
/// - "port closed" is reported in the console instead of silently doing nothing;
/// - a command the app has no special reaction for is still sent (the profile owns the
///   wire, the app only adds its chip/banner side effects), the profile's confirm flag
///   opens a dialog before the write, a rejected write reports in the console, and the
///   palette chips draft a line into the input — they never send on their own.
/// Sounds (.wav per command) are not ported.
/// </summary>
public sealed partial class CmdViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// Structured transcript limit. The legacy monitor wiped itself every 50 packets;
    /// 2.0 keeps history instead, capped so a long live link cannot grow memory forever.
    /// </summary>
    private const int LinkEntryLimit = 1500;

    /// <summary>Buffered lines while the console is paused; oldest are dropped first.</summary>
    private const int PausedEntryLimit = 500;

    private readonly GcsAppServices _services;
    private readonly FlightState _state;
    private readonly IAppDialogs _dialogs;
    private readonly List<LinkConsoleEntry> _pausedEntries = new();
    private readonly List<string> _commandHistory = new();
    private int _historyIndex = -1;
    private string _historyDraft = string.Empty;
    private readonly DispatcherTimer _commandClock;
    private readonly Dictionary<long, CommandOutcomeState> _seenCommandStates = new();
    private bool _disposed;

    public CmdViewModel(GcsAppServices services, FlightState state, IAppDialogs dialogs)
    {
        _services = services;
        _state = state;
        _dialogs = dialogs;

        // Palette: one chip per profile command (legacy set + any mission-defined one).
        // The chip only drafts the typed line; sending always stays a manual step.
        RebuildPalette();
        _services.ProfileChanged += (_, _) => RebuildPalette();

        _services.ConsoleLine += OnConsoleLine;
        _services.SerialConsoleLine += OnSerialConsoleLine;
        _services.LineReceived += OnLineReceived;
        _services.LineTransmitted += OnLineTransmitted;
        _services.SerialFaulted += OnSerialFaulted;

        IsRawRecording = _services.RawRecorder.IsRecording;
        RawRecordingPath = _services.RawRecorder.CurrentPath;

        _services.Commands.Changed += OnCommandLedgerChanged;
        _commandClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _commandClock.Tick += OnCommandClockTick;
        _commandClock.Start();
    }

    /// <summary>Quick-send palette: every command the mission profile declares.</summary>
    public ObservableCollection<CommandChip> Palette { get; } = new();

    /// <summary>Newest four command-ledger entries with local delivery state.</summary>
    public ObservableCollection<CommandLedgerRow> RecentCommands { get; } = new();

    /// <summary>Rebuilds the palette from the active profile (startup and live swap).</summary>
    private void RebuildPalette()
    {
        Palette.Clear();

        foreach (CommandDefinition command in _services.Profile.Commands)
        {
            Palette.Add(new CommandChip(
                command,
                string.IsNullOrWhiteSpace(command.Label) ? command.Id : command.Label,
                command.Template));
        }
    }

    /// <summary>CMD output box (echoes, notices).</summary>
    [ObservableProperty]
    private string cmdConsoleText = string.Empty;

    /// <summary>Structured link transcript: timestamp, origin and the exact raw line.</summary>
    public ObservableCollection<LinkConsoleEntry> LinkEntries { get; } = new();

    /// <summary>Freeze the visible transcript while still capturing raw traffic.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LinkPauseLabel))]
    private bool isLinkConsolePaused;

    /// <summary>Lines waiting behind a paused transcript.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LinkPauseLabel))]
    private int pendingLinkCount;

    /// <summary>True while the raw JSONL capture is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RawRecordLabel))]
    [NotifyPropertyChangedFor(nameof(RawRecordHint))]
    private bool isRawRecording;

    /// <summary>Open capture path, or the last one written after Stop.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RawRecordHint))]
    private string? rawRecordingPath;

    public string LinkPauseLabel
        => IsLinkConsolePaused
            ? (PendingLinkCount > 0 ? $"Resume ({PendingLinkCount})" : "Resume")
            : "Pause";

    public string RawRecordLabel => IsRawRecording ? "Stop rec" : "Record";

    public string RawRecordHint => IsRawRecording
        ? $"Recording raw lines to {RawRecordingPath}"
        : "Write every TX/RX line to a JSONL capture";

    /// <summary>Live input line.</summary>
    [ObservableProperty]
    private string commandInput = string.Empty;

    /// <summary>Local outcome of the last wire write; not a protocol acknowledgement.</summary>
    [ObservableProperty]
    private string lastCommandStatus = "No command sent this run.";

    [RelayCommand]
    private void Submit()
    {
        var typed = (CommandInput ?? string.Empty).Trim();

        // Parity: the whole handler only runs while the link is open (L1928).
        // Keep the draft: an offline click must not make the operator retype the
        // line they just built from a palette chip or from memory.
        if (!_services.LinkConnected)
        {
            CommandInput = typed;
            CmdConsoleText = Append(CmdConsoleText, "Telemetry link is closed - command not sent.");
            _services.EventLog.Write(
                Gcs.Logging.FlightEventKind.Command,
                Gcs.Logging.FlightEventSeverity.Warning,
                "Command not sent: link closed",
                typed,
                "command");
            return;
        }

        // A connected link is not the same as current telemetry. Sending flight or
        // release commands on a silent link is how a station commands blind data.
        if (typed.Length == 0)
        {
            Process(typed);
            return;
        }

        if (StaleTelemetryReason() is { } staleReason
            && !_dialogs.Confirm(
                $"{staleReason}\n\nSend the command anyway?\n\n{typed}",
                "Send with stale telemetry"))
        {
            CommandInput = typed;
            CmdConsoleText = Append(CmdConsoleText, "Command not sent - telemetry is stale.");
            _services.EventLog.Write(
                Gcs.Logging.FlightEventKind.Command,
                Gcs.Logging.FlightEventSeverity.Warning,
                "Command cancelled: telemetry stale",
                typed,
                "command");
            return;
        }

        CommandInput = string.Empty;
        AddHistory(typed);
        Process(typed);
    }

    private void AddHistory(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return;

        if (_commandHistory.Count == 0
            || !string.Equals(_commandHistory[^1], command, StringComparison.Ordinal))
        {
            _commandHistory.Add(command);
            if (_commandHistory.Count > 100)
                _commandHistory.RemoveAt(0);
        }

        _historyIndex = -1;
        _historyDraft = string.Empty;
    }

    /// <summary>Recalls the previous submitted command (Up).</summary>
    [RelayCommand]
    private void HistoryPrevious()
    {
        if (_commandHistory.Count == 0)
            return;

        if (_historyIndex < 0)
        {
            _historyDraft = CommandInput ?? string.Empty;
            _historyIndex = _commandHistory.Count;
        }

        if (_historyIndex > 0)
            _historyIndex--;

        CommandInput = _commandHistory[_historyIndex];
    }

    /// <summary>Moves forward in the submitted-command history (Down), restoring the draft at the end.</summary>
    [RelayCommand]
    private void HistoryNext()
    {
        if (_historyIndex < 0)
            return;

        if (_historyIndex < _commandHistory.Count - 1)
        {
            _historyIndex++;
            CommandInput = _commandHistory[_historyIndex];
            return;
        }

        _historyIndex = -1;
        CommandInput = _historyDraft;
    }

    [RelayCommand]
    private void Clear()
    {
        CmdConsoleText = string.Empty;
        LinkEntries.Clear();
        _pausedEntries.Clear();
        PendingLinkCount = 0;
    }

    /// <summary>
    /// Freezes the visible transcript but keeps buffering (and recording) traffic, so the
    /// operator can read a fault without losing what happened next.
    /// </summary>
    [RelayCommand]
    private void ToggleLinkPause()
    {
        if (IsLinkConsolePaused)
        {
            foreach (LinkConsoleEntry entry in _pausedEntries)
                AddEntryCore(entry);

            _pausedEntries.Clear();
            PendingLinkCount = 0;
            IsLinkConsolePaused = false;
            AddEntryCore(new LinkConsoleEntry(DateTimeOffset.Now, "SYS", "Transcript resumed."));
            return;
        }

        AddEntryCore(new LinkConsoleEntry(DateTimeOffset.Now, "SYS", "Transcript paused; lines are buffered."));
        IsLinkConsolePaused = true;
    }

    /// <summary>Starts or stops the raw JSONL capture without interrupting the link.</summary>
    [RelayCommand]
    private void ToggleRawRecording()
    {
        RawSessionRecorder recorder = _services.RawRecorder;

        if (recorder.IsRecording)
        {
            string? path = recorder.CurrentPath;
            long lines = recorder.LinesWritten;
            bool stopped = recorder.Stop();

            IsRawRecording = false;
            RawRecordingPath = path;
            AddEntryCore(new LinkConsoleEntry(
                DateTimeOffset.Now,
                stopped ? "SYS" : "ERR",
                stopped
                    ? $"Raw capture saved: {path} ({lines} lines)"
                    : recorder.LastError ?? "Could not stop raw capture."));
            return;
        }

        recorder.TeamId = _services.Settings.TeamId;
        if (!recorder.Start())
        {
            IsRawRecording = false;
            AddEntryCore(new LinkConsoleEntry(
                DateTimeOffset.Now,
                "ERR",
                recorder.LastError ?? "Could not start raw capture."));
            return;
        }

        IsRawRecording = true;
        RawRecordingPath = recorder.CurrentPath;
        AddEntryCore(new LinkConsoleEntry(
            DateTimeOffset.Now,
            "SYS",
            $"Raw capture started: {recorder.CurrentPath}"));
    }

    /// <summary>Copies the visible transcript in a time-ordered, plain-text form.</summary>
    [RelayCommand]
    private void CopyLinkConsole()
    {
        if (LinkEntries.Count == 0)
            return;

        string text = string.Join(
            Environment.NewLine,
            LinkEntries.Select(e => $"{e.Time} {e.Kind,-3} {e.Text}"));

        try
        {
            Clipboard.SetText(text);
            AddEntryCore(new LinkConsoleEntry(
                DateTimeOffset.Now,
                "SYS",
                $"Copied {LinkEntries.Count} transcript lines."));
        }
        catch (Exception ex)
        {
            AddEntryCore(new LinkConsoleEntry(
                DateTimeOffset.Now,
                "ERR",
                $"Clipboard unavailable: {ex.Message}"));
        }
    }

    /// <summary>
    /// Palette chip: fills the input with this command's draft line (team token placed,
    /// parameter slots empty). Deliberately does not send — one stray click must never
    /// put a command on the wire.
    /// </summary>
    [RelayCommand]
    private void UseCommand(CommandChip? chip)
        => CommandInput = chip?.Command.Draft(TeamToken) ?? string.Empty;

    // ----- command table (Form1.cs L1926-2331) ---------------------------

    /// <summary>Team token as the wire spells it; null for a team-less station.</summary>
    private string? TeamToken
        => _services.Settings.TeamId?.ToString(CultureInfo.InvariantCulture);

    private void Process(string typed)
    {
        if (typed.Length == 0)
        {
            // L1941-1944: empty first line.
            CmdConsoleText = Append(CmdConsoleText, "-----------------------ENTER COMMAND!!!------------------------");
            return;
        }

        if (typed == "Q")
        {
            // L2286-2288: Q clears the console.
            CmdConsoleText = string.Empty;
            return;
        }

        // The mission profile owns the command table: templates such as CMD,{team},CX,ON
        // are matched against the typed line (team token validated when a team is
        // configured; the short form CMD,A,B for a team-less station).
        if (TryMatchCommand(typed, out var command, out var arguments))
        {
            CmdConsoleText = Append(CmdConsoleText, typed);

            // A required slot left blank would put an invalid command on the wire.
            // Keep the typed line in the input so the operator can fill it in.
            if (!command!.ArgumentsValid(arguments!))
            {
                CommandInput = typed;
                Echo($"Command not sent - {command.Label} requires: {RequiredParameters(command)}.");
                return;
            }

            Execute(command, arguments!, typed);
            return;
        }

        if (IsPressureShortcut(typed))
        {
            // L2167-2171 delegates to button1_Click: banner + chips + replay start.
            // The service emits the banner only after Replay.Start() succeeds; chips
            // follow the same rule instead of flipping before a failed start.
            CmdConsoleText = Append(CmdConsoleText, typed);

            if (_services.StartSimulation(message => _dialogs.Confirm(message, "Simulation uplink")))
                _state.SimulationStarted();
            else
                Echo($"Replay not started - {_services.SimulationError ?? "no replay data loaded."}");

            return;
        }

        // Unknown command: legacy printed nothing at all (L2290). Keep the line so
        // the operator can correct a typo instead of losing it, and say why.
        CommandInput = typed;
        Echo("Command not recognized by the active mission profile - not sent.");
    }

    /// <summary>Matches the typed line against the profile command table.</summary>
    private bool TryMatchCommand(
        string typed,
        out CommandDefinition? command,
        out Dictionary<string, string> arguments)
    {
        foreach (var candidate in _services.Profile.Commands)
        {
            if (candidate.TryMatch(typed, TeamToken, out var captured))
            {
                command = candidate;
                arguments = captured;
                return true;
            }
        }

        command = null;
        arguments = new Dictionary<string, string>(StringComparer.Ordinal);
        return false;
    }

    /// <summary>
    /// The SIM,PRESSURE operator shortcut (legacy table row without a wire payload):
    /// the station starts the replay locally after the pressure banner. Team stations
    /// still validate the team token.
    /// </summary>
    private bool IsPressureShortcut(string typed)
    {
        var parts = typed.Split(',');

        if (_services.Settings.TeamId is int team)
        {
            return parts.Length >= 4
                && parts[0].Trim().Equals("CMD", StringComparison.Ordinal)
                && int.TryParse(parts[1].Trim(), out var typedTeam)
                && typedTeam == team
                && parts[2].Trim().Equals("SIMP", StringComparison.Ordinal)
                && parts[3].Trim().Equals("PRESSURE", StringComparison.Ordinal);
        }

        return parts.Length == 3
            && parts[0].Trim().Equals("CMD", StringComparison.Ordinal)
            && parts[1].Trim().Equals("SIMP", StringComparison.Ordinal)
            && parts[2].Trim().Equals("PRESSURE", StringComparison.Ordinal);
    }

    /// <summary>Runs a matched profile command: wire send(s), banner and chip updates.</summary>
    private void Execute(CommandDefinition command, Dictionary<string, string> arguments, string typed)
    {
        // ST stamps the station's current UTC, not whatever the operator typed; resolve
        // it before the confirmation so the preview is the exact line that will go out.
        if (command.Id == "setTime")
            arguments["time"] = DateTime.UtcNow.ToString("HH:mm:ss");

        // Flight, release and reset always confirm, even in an older profile file that
        // still says "confirm": false; mission-defined commands opt in via the profile.
        // The operator OKs the exact wire line; a cancel restores it for editing.
        if (CommandSafety.RequiresConfirmation(command))
        {
            string label = string.IsNullOrWhiteSpace(command.Label) ? command.Id : command.Label;
            string writes = command.SendCount == 1 ? "once" : $"{command.SendCount} times";
            if (!_dialogs.Confirm(
                    $"Send \"{label}\" now?\n\n{Preview(command, arguments)}\n\n" +
                    $"This writes the line {writes}.",
                    label))
            {
                CommandInput = typed;
                Echo("Cancelled - command not sent.");
                _services.EventLog.Write(
                    FlightEventKind.Command,
                    FlightEventSeverity.Info,
                    $"Command cancelled: {label}",
                    Preview(command, arguments),
                    "command");
                return;
            }
        }

        switch (command.Id)
        {
            case "flightOn":
                Send(command, arguments);
                Echo("\r--------------------Container Telemetry ON---------------------");
                break;

            case "flightOff":
                Send(command, arguments);
                Echo("--------------------Container Telemetry OFF--------------------\r");
                break;

            case "sp1xOn":
                Send(command, arguments);
                Echo("--------------------Payload 1 Telemetry ON---------------------\r");
                break;

            case "sp1xOff":
                Send(command, arguments);
                Echo("--------------------Payload 1 Telemetry OFF--------------------\r");
                break;

            case "sp2xOn":
                Send(command, arguments);
                Echo("--------------------Payload 2 Telemetry ON---------------------\r");
                break;

            case "sp2xOff":
                Send(command, arguments);
                Echo("--------------------Payload 2 Telemetry OFF--------------------\r");
                break;

            case "simEnable":
                Send(command, arguments);
                Echo("--------------------Simulation Mode Enabled--------------------\r");
                _state.ApplyCommand("SIM,ENABLE");
                break;

            case "simActivate":
                Send(command, arguments);
                Echo("-------------------Simulation Mode Activated-------------------\r");
                _state.ApplyCommand("SIM,ACTIVATE");
                break;

            case "simDisable":
                Send(command, arguments);
                Echo("-------------------Simulation Mode Disabled--------------------\r");
                _state.ApplyCommand("SIM,DISABLE");
                // L2156-2157: stop the replay and rewind the tick counter.
                _services.StopSimulation();
                break;

            case "setTime":
            {
                // L2198-2205: the typed value is only a trigger; the station stamped the
                // current UTC before the confirmation and writes it once (legacy ST 1x).
                string utc = arguments["time"];
                Send(command, arguments);
                Echo($"-------------------TIME SET TO {utc}--------------------");
                break;
            }

            case "reset":
                Send(command, arguments);
                Echo("------------------------COUNT RESET----------------------------\r");
                // L2235-2236: stop the replay and rewind the tick counter.
                _services.StopSimulation();
                break;

            case "testOn":
                Send(command, arguments);
                Echo("------------------------TES ON----------------------------\r");
                break;

            case "testOff":
                Send(command, arguments);
                Echo("------------------------TES OFF----------------------------\r");
                break;

            default:
                // The profile owns the wire: a command the app has no special reaction
                // for (mission-defined CMD entries) still goes out, echoed as the exact
                // framed payload with its send count. This is what makes custom commands
                // work without touching code. The attempt is logged first, so a rejected
                // write (Send's console notice) reads as the outcome of this line.
                Echo($"[tx x{command.SendCount}] {Preview(command, arguments)}");
                Send(command, arguments);
                break;
        }
    }

    /// <summary>Labels of the command's mandatory slots, for the "not sent" notice.</summary>
    private static string RequiredParameters(CommandDefinition command)
        => string.Join(", ", command.Parameters
            .Where(p => p.Required)
            .Select(p => string.IsNullOrWhiteSpace(p.Label) ? p.Name : p.Label));

    /// <summary>The framed wire payload of a command (profile envelope included).</summary>
    private string Preview(CommandDefinition command, IReadOnlyDictionary<string, string> arguments)
    {
        return _services.Profile.Wire.Frame(command.Render(TeamToken, arguments));
    }

    /// <summary>
    /// Frames the command with the profile envelope and writes it SendCount times
    /// (legacy loop: 5, ST = 1); the team segment vanishes for a team-less station.
    /// False when any write was rejected (reported once in the console — legacy dropped
    /// failed writes silently, same deviation as the port-closed notice above).
    /// </summary>
    private bool Send(CommandDefinition command, IReadOnlyDictionary<string, string> arguments)
    {
        var payload = Preview(command, arguments);
        string label = string.IsNullOrWhiteSpace(command.Label) ? command.Id : command.Label;
        return Deliver(label, payload, command.SendCount);
    }

    /// <summary>
    /// Re-sends the newest ledger payload after an explicit confirmation. Useful when
    /// the first attempt stayed unconfirmed because the echo was lost, without making
    /// the operator retype a long parameterised command.
    /// </summary>
    [RelayCommand]
    private void ResendLast()
    {
        CommandLedgerEntry? entry = _services.Commands.Entries.FirstOrDefault();
        if (entry is null)
        {
            Echo("Nothing to resend yet.");
            return;
        }

        CommandDefinition? setTime = _services.Profile.Commands.FirstOrDefault(c => c.Id == "setTime");
        if (setTime is not null && entry.Label == setTime.Label)
        {
            Echo("Set Time is not resent: it would write the old time. Send it again instead.");
            return;
        }

        string blind = StaleTelemetryReason() is { } reason ? $"{reason}\n\n" : string.Empty;
        if (!_dialogs.Confirm(
                $"{blind}Resend the last command?\n\n{entry.Payload}\n\n" +
                $"This writes the line {entry.SendCount} time(s).",
                $"Resend {entry.Label}"))
        {
            Echo("Resend cancelled.");
            return;
        }

        Echo($"[resend x{entry.SendCount}] {entry.Payload}");
        Deliver(entry.Label, entry.Payload, entry.SendCount);
    }

    /// <summary>Why a command would be sent blind, or null when telemetry is current.</summary>
    private string? StaleTelemetryReason()
        => _services.LastLiveFrameAge switch
        {
            null => "No telemetry frame has arrived yet.",
            { TotalSeconds: > 5 } age => $"The last telemetry frame was {age.TotalSeconds:0} s ago.",
            _ => null,
        };

    /// <summary>One delivery path for new commands and resends: spacing, logging, ledger.</summary>
    private bool Deliver(string label, string payload, int sendCount)
    {
        int attempts = Math.Max(1, sendCount);
        bool delivered = true;

        for (int i = 0; i < attempts; i++)
        {
            if (!_services.SendToSerial(payload))
            {
                delivered = false;
                break;
            }

            // Let the firmware breathe between repeated writes; a five-write burst at
            // 115200 baud can arrive as one unbroken chunk on a slow radio.
            if (i < attempts - 1)
                Thread.Sleep(30);
        }

        if (!delivered)
            Echo("[link] write failed - command not delivered.");

        _services.EventLog.Write(
            FlightEventKind.Command,
            delivered ? FlightEventSeverity.Info : FlightEventSeverity.Danger,
            delivered
                ? $"Command sent: {label}"
                : $"Command write failed: {label}",
            payload,
            "command");

        LastCommandStatus = delivered
            ? $"Last TX {DateTime.Now:HH:mm:ss} - {label}"
            : $"Last TX failed - {label}";

        ContainerTelemetry? last = _services.LastLivePacket?.Container;
        int baseline = last?.PacketCount ?? 0;
        if (delivered)
        {
            _services.Commands.RecordSent(
                label,
                payload,
                attempts,
                baseline,
                DateTimeOffset.UtcNow,
                last?.CmdEcho,
                last?.Mode,
                _services.SecondaryBaselines());
        }
        else
        {
            _services.Commands.RecordWriteFailure(
                label,
                payload,
                attempts,
                baseline,
                DateTimeOffset.UtcNow,
                last?.CmdEcho,
                last?.Mode);
        }

        return delivered;
    }
    private void Echo(string banner)
        => CmdConsoleText = Append(CmdConsoleText, banner);

    // ----- console feed ---------------------------------------------------

    private void OnConsoleLine(object? sender, string line)
        => OnUi(() => CmdConsoleText = Append(CmdConsoleText, line));

    private void OnSerialConsoleLine(object? sender, string line)
        => OnUi(() => AddEntry(new LinkConsoleEntry(DateTimeOffset.Now, "RPL", line.TrimEnd('\r', '\n'))));

    private void OnLineReceived(object? sender, string line)
        => OnUi(() => AddEntry(new LinkConsoleEntry(
            DateTimeOffset.Now,
            "RX",
            line.TrimEnd('\r', '\n'))));

    private void OnLineTransmitted(object? sender, string line)
        => OnUi(() => AddEntry(new LinkConsoleEntry(DateTimeOffset.Now, "TX", line)));

    private void OnSerialFaulted(object? sender, string message)
        => OnUi(() => AddEntry(new LinkConsoleEntry(DateTimeOffset.Now, "ERR", message)));

    /// <summary>
    /// Adds one transcript line, or buffers it while paused. Called on the UI thread.
    /// </summary>
    private void AddEntry(LinkConsoleEntry entry)
    {
        if (IsLinkConsolePaused)
        {
            if (_pausedEntries.Count >= PausedEntryLimit)
                _pausedEntries.RemoveAt(0);

            _pausedEntries.Add(entry);
            PendingLinkCount = _pausedEntries.Count;
            return;
        }

        AddEntryCore(entry);
    }

    private void AddEntryCore(LinkConsoleEntry entry)
    {
        LinkEntries.Add(entry);

        while (LinkEntries.Count > LinkEntryLimit)
            LinkEntries.RemoveAt(0);
    }

    private void OnCommandLedgerChanged(object? sender, EventArgs e) => OnUi(RefreshRecentCommands);

    private void RefreshRecentCommands()
    {
        if (_disposed)
            return;

        IReadOnlyList<CommandLedgerEntry> entries = _services.Commands.Entries;

        RecentCommands.Clear();
        foreach (CommandLedgerEntry entry in entries.Take(4))
            RecentCommands.Add(new CommandLedgerRow(entry));

        foreach (CommandLedgerEntry entry in entries)
        {
            if (!_seenCommandStates.TryGetValue(entry.Id, out CommandOutcomeState previous))
            {
                _seenCommandStates[entry.Id] = entry.State;
                continue;
            }

            if (previous == entry.State)
                continue;

            _seenCommandStates[entry.Id] = entry.State;

            if (entry.State is CommandOutcomeState.Confirmed
                or CommandOutcomeState.Unconfirmed
                or CommandOutcomeState.WriteFailed)
            {
                _services.EventLog.Write(
                    FlightEventKind.Command,
                    entry.State == CommandOutcomeState.Confirmed
                        ? FlightEventSeverity.Info
                        : FlightEventSeverity.Warning,
                    entry.State switch
                    {
                        CommandOutcomeState.Confirmed => $"Command echo seen: {entry.Label}",
                        CommandOutcomeState.Unconfirmed => $"Command unconfirmed: {entry.Label}",
                        _ => $"Command write failed: {entry.Label}",
                    },
                    entry.Evidence,
                    "command");
            }
        }
    }

    private void OnCommandClockTick(object? sender, EventArgs e)
        => _services.Commands.Sweep(DateTimeOffset.UtcNow);

    private static void OnUi(Action action)
        => System.Windows.Application.Current?.Dispatcher.BeginInvoke(action);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _commandClock.Stop();
        _commandClock.Tick -= OnCommandClockTick;
        _services.Commands.Changed -= OnCommandLedgerChanged;
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Appends one legacy banner/line: '\r' is the WinForms line break and becomes a real
    /// newline. Leading breaks are dropped (the transcript is already line separated) and
    /// the result always ends with a newline so the next append starts fresh.
    /// </summary>
    private static string Append(string current, string raw)
    {
        var text = raw.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n');
        if (text.Length == 0)
            return current;

        var builder = new StringBuilder(current);
        if (builder.Length > 0 && builder[^1] != '\n')
            builder.Append(Environment.NewLine);

        builder.Append(text);
        builder.Append(Environment.NewLine);
        return builder.ToString();
    }
}

/// <summary>
/// One palette chip: the profile command itself plus display text — label for the
/// button, the raw template as the tooltip syntax hint.
/// </summary>
public sealed record CommandChip(CommandDefinition Command, string Label, string Hint);

/// <summary>Display projection of one command-ledger entry.</summary>
public sealed record CommandLedgerRow(CommandLedgerEntry Entry)
{
    public string Label => Entry.Label;

    public string Status => Entry.State switch
    {
        CommandOutcomeState.Confirmed => "ok",
        CommandOutcomeState.Pending => "pending",
        CommandOutcomeState.Unconfirmed => "warn",
        _ => "danger",
    };

    public string StatusText => Entry.State switch
    {
        CommandOutcomeState.Confirmed => "ECHO SEEN",
        CommandOutcomeState.Pending => "PENDING",
        CommandOutcomeState.Unconfirmed => "UNCONFIRMED",
        _ => "WRITE FAILED",
    };

    public string TimeText => Entry.SentAt.ToLocalTime()
        .ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public string Evidence => Entry.Evidence ?? string.Empty;
}

/// <summary>One line in the structured link transcript.</summary>
public sealed record LinkConsoleEntry(DateTimeOffset At, string Kind, string Text)
{
    /// <summary>Local wall-clock time with milliseconds, for correlating with a capture file.</summary>
    public string Time => At.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

    public override string ToString() => $"{Time} {Kind} {Text}";
}
