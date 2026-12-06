using Gcs.Transport.Serial;

namespace Gcs.Tests;

/// <summary>
/// Serial link behaviour that can be verified without radio hardware.
/// </summary>
public class SerialTransportTests
{
    [Fact]
    public void Standard_Baud_Rates_Match_The_Base_GUI_Dropdown()
    {
        Assert.Equal(
            new[] { 2400, 4800, 9600, 19200, 38400, 57600, 74880, 115200 },
            SerialPortOptions.StandardBaudRates);
    }

    [Fact]
    public void Defaults_Match_The_Reference_Firmware()
    {
        var options = new SerialPortOptions();

        Assert.Equal(115200, options.BaudRate);
        Assert.Equal("\n\r", options.NewLine); // base GUI: serialPort.NewLine = "\n\r"
        Assert.Equal("\n\r", options.EffectiveFrameTerminator);
        Assert.Equal("\n\r", new SerialPortOptions { NewLine = "" }.EffectiveFrameTerminator);
        Assert.Equal(string.Empty, options.CommandTerminator);
        Assert.Equal(string.Empty, options.PortName);
    }

    [Fact]
    public void RefreshPorts_Never_Throws()
    {
        using var source = new SerialTelemetrySource();

        IReadOnlyList<string> ports = source.RefreshPorts();

        Assert.NotNull(ports);
        Assert.All(ports, static p => Assert.False(string.IsNullOrWhiteSpace(p)));
        Assert.False(source.IsConnected);
        Assert.Null(source.ActivePortName);
    }

    [Fact]
    public void Connecting_With_No_Port_Selected_Fails_Softly()
    {
        using var source = new SerialTelemetrySource();

        Assert.False(source.Connect(new SerialPortOptions()));
        Assert.False(source.IsConnected);
        Assert.NotNull(source.LastError);
    }

    [Fact]
    public void Connecting_To_A_Port_That_Does_Not_Exist_Reports_Instead_Of_Throwing()
    {
        using var source = new SerialTelemetrySource();

        bool connected = source.Connect(new SerialPortOptions
        {
            PortName = "COM_GCS_NOPE",
            BaudRate = 115200,
        });

        Assert.False(connected);
        Assert.False(source.IsConnected);
        Assert.Null(source.ActivePortName);
        Assert.NotNull(source.LastError);
    }

    [Fact]
    public void Sending_While_Disconnected_Returns_False()
    {
        using var source = new SerialTelemetrySource();

        Assert.False(source.Send("#CMD,2722,CX,ON~"));
        Assert.NotNull(source.LastError);
    }

    [Fact]
    public void Disconnect_And_Dispose_Are_Safe_To_Call_Repeatedly()
    {
        var source = new SerialTelemetrySource();

        source.Disconnect();
        source.Disconnect();
        source.Dispose();
        source.Dispose();

        Assert.False(source.IsConnected);
    }

    [Fact]
    public void Restart_On_A_Bad_Port_Leaves_The_Source_Disconnected_But_Usable()
    {
        using var source = new SerialTelemetrySource();

        Assert.False(source.Restart(new SerialPortOptions { PortName = "COM_GCS_NOPE" }));
        Assert.False(source.IsConnected);
        Assert.NotNull(source.LastError);

        // Still usable afterwards: a fresh scan works and a clean request fails politely.
        Assert.NotNull(source.RefreshPorts());
        Assert.False(source.Send("anything"));
    }
}
