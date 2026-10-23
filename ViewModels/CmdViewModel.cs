using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Profile;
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
public sealed partial class CmdViewModel : ObservableObject
{
    /// <summary>Legacy cleared the whole monitor every 50 packets (VerifyData L1231-1235).</summary>
    private const int SerialClearThreshold = 50;

    private const string EndOfPacket = "------------#END OF PACKET DATA------------";

    private readonly GcsAppServices _services;
    private readonly FlightState _state;
    private readonly IAppDialogs _dialogs;
    private int _serialLines;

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
        _services.SerialFaulted += OnSerialFaulted;
    }

    /// <summary>Quick-send palette: every command the mission profile declares.</summary>
    public ObservableCollection<CommandChip> Palette { get; } = new();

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

    /// <summary>Serial monitor (raw downlink + SIMP commands).</summary>
    [ObservableProperty]
    private string serialConsoleText = string.Empty;

    /// <summary>Live input line.</summary>
    [ObservableProperty]
    private string commandInput = string.Empty;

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
            return;
        }

        CommandInput = string.Empty;
        Process(typed);
    }

    [RelayCommand]
    private void Clear()
    {
        CmdConsoleText = string.Empty;
        SerialConsoleText = string.Empty;
        _serialLines = 0;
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

            if (_services.StartSimulation())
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
        var wire = _services.Profile.Wire;
        return wire.Header + command.Render(TeamToken, arguments) + wire.Footer;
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
        var delivered = true;

        for (var i = 0; i < command.SendCount; i++)
            delivered = _services.SendToSerial(payload) && delivered;

        if (!delivered)
            Echo("[link] write failed - command not delivered.");

        return delivered;
    }

    private void Echo(string banner)
        => CmdConsoleText = Append(CmdConsoleText, banner);

    // ----- console feed ---------------------------------------------------

    private void OnConsoleLine(object? sender, string line)
        => OnUi(() => CmdConsoleText = Append(CmdConsoleText, line));

    private void OnSerialConsoleLine(object? sender, string line)
        => OnUi(() => SerialConsoleText = Append(SerialConsoleText, line));

    private void OnLineReceived(object? sender, string line)
        => OnUi(() =>
        {
            SerialConsoleText = Append(SerialConsoleText, line.TrimEnd('\r', '\n') + Environment.NewLine + EndOfPacket);

            // Parity quirk: the legacy monitor wiped itself every 50 packets.
            _serialLines++;
            if (_serialLines >= SerialClearThreshold)
            {
                SerialConsoleText = string.Empty;
                _serialLines = 0;
            }
        });

    private void OnSerialFaulted(object? sender, string message)
        => OnUi(() => SerialConsoleText = Append(SerialConsoleText, $"[link] {message}"));

    private static void OnUi(Action action)
        => System.Windows.Application.Current?.Dispatcher.BeginInvoke(action);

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
