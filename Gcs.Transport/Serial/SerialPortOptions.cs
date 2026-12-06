namespace Gcs.Transport.Serial;

/// <summary>Connection settings for the telemetry serial port.</summary>
public sealed record SerialPortOptions
{
    /// <summary>Ports offered by the base GUI dropdown, in order.</summary>
    public static IReadOnlyList<int> StandardBaudRates { get; } =
        new[] { 2400, 4800, 9600, 19200, 38400, 57600, 74880, 115200 };

    public string PortName { get; init; } = string.Empty;

    public int BaudRate { get; init; } = 115200;

    /// <summary>
    /// RX frame separator. The reference firmware terminates frames with LF CR
    /// (the base GUI set <c>serialPort.NewLine = "\n\r"</c>); an empty value falls back
    /// to LF so a hand-edited settings file cannot wedge the reader.
    /// </summary>
    public string NewLine { get; init; } = "\n\r";

    /// <summary>
    /// Optional bytes appended to every command write (for example "\n" or "\r\n").
    /// Empty keeps the legacy behaviour: the profile footer (usually '~') is the only
    /// terminator. The station never appends the RX separator to commands implicitly.
    /// </summary>
    public string CommandTerminator { get; init; } = string.Empty;

    /// <summary>Returns the RX separator that should actually be used.</summary>
    public string EffectiveFrameTerminator
        => string.IsNullOrEmpty(NewLine) ? "\n" : NewLine;
}
