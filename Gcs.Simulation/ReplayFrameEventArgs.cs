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

    /// <summary>
    /// The line to feed to <c>TelemetryParser</c>: the row itself for bare frame files,
    /// the frame rebuilt from the field definitions for flight-log rows.
    /// </summary>
    public string TelemetryLine { get; }

    /// <summary>
    /// The packet-type column (the legacy <c>Col4</c> entry: <c>values[3]</c> for bare
    /// rows, the header position of "Packet Type" for flight-log rows).
    /// </summary>
    public string PacketType { get; }

    /// <summary><c>#CMD,2722,SIMP,&lt;value&gt;~</c> — what the legacy GUI wrote to the serial port.</summary>
    public string Command { get; }

    /// <summary>True only when the replayed value is a plausible barometric pressure.</summary>
    public bool IsTransmittable => PressureProfile.IsPressure(PacketType);

    /// <summary><c>CMD,2722,SIMP,&lt;value&gt;\n</c> — what the legacy GUI appended to its console.</summary>
    public string ConsoleLine { get; }
}
