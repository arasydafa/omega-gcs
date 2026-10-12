namespace Gcs.Simulation;

/// <summary>
/// Everything one simulation tick produced in the legacy GUI.
///
/// base Form1.cs <c>timerSimulation_Tick</c> (line 715) did three things per tick:
/// wrote the framed command to the serial port, appended the unframed command to a
/// console text box, and incremented the row counter. The telemetry row itself is added
/// here so the app can also forward / display it.
/// </summary>
public sealed class ReplayFrameEventArgs : EventArgs
{
    public ReplayFrameEventArgs(
        int index,
        string telemetryLine,
        string packetType,
        string command,
        string consoleLine)
    {
        Index = index;
        TelemetryLine = telemetryLine;
        PacketType = packetType;
        Command = command;
        ConsoleLine = consoleLine;
    }

    /// <summary>0-based row position — the legacy <c>timerCSV</c> counter, before it was incremented.</summary>
    public int Index { get; }

    /// <summary>The CSV row exactly as loaded: feed it to <c>TelemetryParser</c> as-is.</summary>
    public string TelemetryLine { get; }

    /// <summary>The packet-type column (<c>values[3]</c>, the legacy <c>Col4</c> entry).</summary>
    public string PacketType { get; }

    /// <summary><c>#CMD,2722,SIMP,&lt;value&gt;~</c> — what the legacy GUI wrote to the serial port.</summary>
    public string Command { get; }

    /// <summary><c>CMD,2722,SIMP,&lt;value&gt;\n</c> — what the legacy GUI appended to its console.</summary>
    public string ConsoleLine { get; }
}
