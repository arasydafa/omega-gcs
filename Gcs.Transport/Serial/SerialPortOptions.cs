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
    /// Frames are terminated with LF CR, which is what the reference firmware prints
    /// (base GUI set serialPort.NewLine = "\n\r" so ReadLine splits on that sequence).
    /// </summary>
    public string NewLine { get; init; } = "\n\r";
}
