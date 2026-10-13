using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// CMD console + serial monitor of the Flight Data tab.
///
/// Parity: the command list, the byte-exact echo banners and the serial payloads are
/// copied from Form1.cs <c>CMDTextBox_KeyPress</c> (L1926-2331). Deviations, all on
/// purpose:
/// - the legacy control mixed input and output in one RichTextBox and re-read line 0 on
///   every key press; here input and output are separate boxes (the typed command is
///   echoed into the console so the transcript stays readable);
/// - the team token must match the configured team id instead of being hard-coded 2722;
/// - "port closed" is reported in the console instead of silently doing nothing.
/// Sounds (.wav per command) are not ported.
/// </summary>
public sealed partial class CmdViewModel : ObservableObject
{
    /// <summary>Legacy cleared the whole monitor every 50 packets (VerifyData L1231-1235).</summary>
    private const int SerialClearThreshold = 50;

    private const string EndOfPacket = "------------#END OF PACKET DATA------------";

    private readonly GcsAppServices _services;
    private readonly FlightState _state;
    private int _serialLines;

    public CmdViewModel(GcsAppServices services, FlightState state)
    {
        _services = services;
        _state = state;

        _services.ConsoleLine += OnConsoleLine;
        _services.SerialConsoleLine += OnSerialConsoleLine;
        _services.LineReceived += OnLineReceived;
        _services.SerialFaulted += OnSerialFaulted;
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
        CommandInput = string.Empty;

        // Parity: the whole handler only runs while the port is open (L1928).
        if (!_services.Serial.IsConnected)
        {
            CmdConsoleText = Append(CmdConsoleText, "Serial port is closed - command not sent.");
            return;
        }

        Process(typed);
    }

    [RelayCommand]
    private void Clear()
    {
        CmdConsoleText = string.Empty;
        SerialConsoleText = string.Empty;
        _serialLines = 0;
    }

    // ----- command table (Form1.cs L1926-2331) ---------------------------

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

        var parts = typed.Split(',');
        var configuredTeam = _services.Settings.TeamId;

        // A station configured with a team expects CMD,<team>,A,B and validates the team
        // token against its own id (legacy table); a team-less station accepts CMD,A,B.
        string a;
        string b;
        if (configuredTeam is int expectedTeam)
        {
            if (parts.Length < 4
                || !parts[0].Trim().Equals("CMD", StringComparison.Ordinal)
                || !int.TryParse(parts[1].Trim(), out var team)
                || team != expectedTeam)
            {
                // Unknown command: legacy printed nothing at all (L2290).
                return;
            }

            a = parts[2].Trim();
            b = parts[3].Trim();
        }
        else
        {
            if (parts.Length != 3
                || !parts[0].Trim().Equals("CMD", StringComparison.Ordinal))
            {
                return;
            }

            a = parts[1].Trim();
            b = parts[2].Trim();
        }

        CmdConsoleText = Append(CmdConsoleText, typed);

        // Team-independent key so the chip updates below match whatever team (or none)
        // the station is configured for (legacy hard-coded 2722).
        var key = $"{a},{b}";
        var utc = DateTime.UtcNow.ToString("HH:mm:ss");

        switch (key)
        {
            case "CX,ON":
                SendMany(Command("CX", "ON"), 5);
                Echo("\r--------------------Container Telemetry ON---------------------");
                break;

            case "CX,OFF":
                SendMany(Command("CX", "OFF"), 5);
                Echo("--------------------Container Telemetry OFF--------------------\r");
                break;

            case "SP1X,ON":
                SendMany(Command("SP1X", "ON"), 5);
                Echo("--------------------Payload 1 Telemetry ON---------------------\r");
                break;

            case "SP1X,OFF":
                SendMany(Command("SP1X", "OFF"), 5);
                Echo("--------------------Payload 1 Telemetry OFF--------------------\r");
                break;

            case "SP2X,ON":
                SendMany(Command("SP2X", "ON"), 5);
                Echo("--------------------Payload 2 Telemetry ON---------------------\r");
                break;

            case "SP2X,OFF":
                SendMany(Command("SP2X", "OFF"), 5);
                Echo("--------------------Payload 2 Telemetry OFF--------------------\r");
                break;

            case "SIM,ENABLE":
                SendMany(Command("SIM", "ENABLE"), 5);
                Echo("--------------------Simulation Mode Enabled--------------------\r");
                _state.ApplyCommand(key);
                break;

            case "SIM,ACTIVATE":
                SendMany(Command("SIM", "ACTIVATE"), 5);
                Echo("-------------------Simulation Mode Activated-------------------\r");
                _state.ApplyCommand(key);
                break;

            case "SIM,DISABLE":
                SendMany(Command("SIM", "DISABLE"), 5);
                Echo("-------------------Simulation Mode Disabled--------------------\r");
                _state.ApplyCommand(key);
                // L2156-2157: stop the replay and rewind the tick counter.
                _services.StopSimulation();
                break;

            case "SIMP,PRESSURE":
                // L2167-2171 delegates to button1_Click: banner + chips + replay start.
                Echo("-------------------Pressure Simulated--------------------\r");
                _state.SimulationStarted();
                _ = _services.StartSimulation();
                break;

            case "ST,UTCTIME":
                // L2198-2205: recomputed UTC stamp, written once (legacy writes it 1x).
                SendMany(Command("ST", utc), 1);
                Echo($"-------------------TIME SET TO {utc}--------------------");
                break;

            case "CR,RESET":
                SendMany(Command("CR", "RESET"), 5);
                Echo("------------------------COUNT RESET----------------------------\r");
                // L2235-2236: stop the replay and rewind the tick counter.
                _services.StopSimulation();
                break;

            case "TES,ON":
                SendMany(Command("TES", "ON"), 5);
                Echo("------------------------TES ON----------------------------\r");
                break;

            case "TES,OFF":
                SendMany(Command("TES", "OFF"), 5);
                Echo("------------------------TES OFF----------------------------\r");
                break;
        }
    }

    /// <summary>Builds the framed payload: #CMD,&lt;team&gt;,part,part~; team-less: #CMD,part,part~.</summary>
    private string Command(string a, string b)
        => _services.Settings.TeamId is int team
            ? $"#CMD,{team},{a},{b}~"
            : $"#CMD,{a},{b}~";

    /// <summary>Every accepted command is written N times (legacy loop: 5, ST = 1).</summary>
    private void SendMany(string payload, int times)
    {
        for (var i = 0; i < times; i++)
            _services.SendToSerial(payload);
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
        => OnUi(() => SerialConsoleText = Append(SerialConsoleText, $"[serial] {message}"));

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
