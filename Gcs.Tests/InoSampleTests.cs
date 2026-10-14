using Gcs.Core.Parsing;
using Xunit.Abstractions;

namespace Gcs.Tests;

/// <summary>
/// End-to-end parse of the reference firmware line: every Container / payload field.
/// </summary>
public class InoSampleTests
{
    public InoSampleTests(ITestOutputHelper output) => this.output = output;

    private readonly ITestOutputHelper output;

    [Fact]
    public void Parses_Every_Container_Field_From_The_Ino_Sample()
    {
        var result = new TelemetryParser().Parse(TestData.InoLine8);

        Assert.True(result.Success, result.Message);
        var c = result.Packet!.Container;

        Assert.Equal(2722, c.TeamId);
        Assert.Equal("15:00:10", c.MissionTime);
        Assert.Equal(100, c.PacketCount);          // wire value "0100"
        Assert.Equal("C", c.PacketType);
        Assert.Equal("F", c.Mode);                 // flight mode
        Assert.Equal("N", c.Sp1Released);
        Assert.Equal("N", c.Sp2Released);
        Assert.Equal(380d, c.Altitude);
        Assert.Equal(29.5d, c.Temperature);
        Assert.Equal(1.06d, c.Voltage);
        Assert.Equal("03:00:10", c.GpsTime);
        Assert.Equal(62.8d, c.GpsAltitude);
        Assert.Equal(6, c.GpsSatellites);
        Assert.Equal("SP2Release", c.SoftwareState);
        Assert.Equal(45, c.Sp1PacketCount);        // wire value "0045"
        Assert.Equal(20, c.Sp2PacketCount);        // wire value "0020"
        Assert.Equal("SP2XON", c.CmdEcho);
    }

    [Fact]
    public void Gps_Latitude_And_Longitude_Come_From_Field_11_And_12()
    {
        // The legacy GUI read split[13]/split[14] only, so its lat/lon stayed at 0,0.
        var result = new TelemetryParser().Parse(TestData.InoLine8);

        Assert.True(result.Success, result.Message);
        Assert.Equal(-7.2802d, result.Packet!.Container.Latitude);
        Assert.Equal(112.7831d, result.Packet!.Container.Longitude);
    }

    [Fact]
    public void Parses_Every_Payload_Block_Field()
    {
        var result = new TelemetryParser().Parse(TestData.InoLine8);

        Assert.True(result.Success, result.Message);

        // The reference frame carries two payload blocks, in profile order.
        Assert.Equal(2, result.Packet!.Payloads.Count);
        var sp1 = result.Packet.Payloads[0];
        var sp2 = result.Packet.Payloads[1];

        Assert.Equal("sp1", sp1.Block);
        Assert.Equal("sp2", sp2.Block);

        Assert.Equal(2722, sp1.TeamId);
        Assert.Equal("15:00:10", sp1.MissionTime);
        Assert.Equal(45, sp1.PacketCount);
        Assert.Equal("SP1", sp1.PacketType);
        Assert.Equal(435d, sp1.Altitude);
        Assert.Equal(29.7d, sp1.Temperature);
        Assert.Equal(37d, sp1.RotationRate);

        Assert.Equal(2722, sp2.TeamId);
        Assert.Equal("15:00:10", sp2.MissionTime);
        Assert.Equal(20, sp2.PacketCount);
        Assert.Equal("SP2", sp2.PacketType);
        Assert.Equal(400d, sp2.Altitude);
        Assert.Equal(30d, sp2.Temperature);
        Assert.Equal(35d, sp2.RotationRate);
    }

    [Fact]
    public void Exposes_All_33_Raw_Fields_In_Wire_Order()
    {
        var result = new TelemetryParser().Parse(TestData.InoLine8);

        Assert.True(result.Success, result.Message);
        Assert.Equal(33, result.Packet!.RawFields.Count);
        Assert.Equal("2722", result.Packet.RawFields[0]);
        Assert.Equal("35", result.Packet.RawFields[32]);
        Assert.Equal(33, result.Fields!.Count);
    }

    [Fact]
    public void Strips_The_NonStandard_NL_CR_Line_Terminator()
    {
        var result = new TelemetryParser().Parse(TestData.InoLine8 + "\n\r");

        Assert.True(result.Success, result.Message);
        Assert.False(result.RawLine.EndsWith('\n'));
        Assert.False(result.RawLine.EndsWith('\r'));
        Assert.Equal(-7.2802d, result.Packet!.Container.Latitude);
    }

    [Fact]
    public void Negative_Rotation_Rate_Is_Stored_As_An_Absolute_Value()
    {
        string line = TestData.WithField(TestData.InoLine8, 25, "-37");

        var result = new TelemetryParser().Parse(line);

        Assert.True(result.Success, result.Message);
        Assert.Equal(37d, result.Packet!.Payloads[0].RotationRate);
    }

    [Fact]
    public void Rejects_A_Frame_Whose_Sp1_Packet_Count_Is_Not_Numeric()
    {
        string line = TestData.WithField(TestData.InoLine8, 25, "spin");

        var result = new TelemetryParser().Parse(line);

        Assert.False(result.Success);
        Assert.Equal(ParseError.NumericError, result.Error);
        Assert.Contains("Field 25", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Matches_The_Base_Repo_Ino_File_When_It_Is_Available()
    {
        // The base repo is read-only and lives outside this solution; when present we
        // assert the embedded fixture has not drifted from the real firmware output.
        if (!File.Exists(TestData.DefaultInoFilePath))
        {
            output.WriteLine($"Skipped (file not found): {TestData.DefaultInoFilePath}");
            return;
        }

        string? printLine = File.ReadLines(TestData.DefaultInoFilePath)
            .FirstOrDefault(static l => l.Contains("Serial.print(\"2722,", StringComparison.Ordinal));

        Assert.NotNull(printLine);

        // Pull the quoted payload out of:   Serial.print("2722,...,35\n\r");
        string payload = printLine[
            (printLine.IndexOf('"') + 1)..printLine.LastIndexOf('"')];

        // In the firmware source the terminator is written as the C escapes \n \r
        // (4 literal characters here; the device sends real 0x0A 0x0D bytes).
        Assert.Equal(TestData.InoLine8 + "\\n\\r", payload);
    }
}
