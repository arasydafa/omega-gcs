using Gcs.Simulation;

namespace Gcs.Tests;

public sealed class SimulationSafetyTests : IDisposable
{
    private readonly string _directory =
        Directory.CreateTempSubdirectory("omega-sim-safety-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private CsvTelemetrySource Load(params string[] lines)
    {
        string path = Path.Combine(_directory, "profile.csv");
        File.WriteAllLines(path, lines);
        var source = new CsvTelemetrySource();
        Assert.True(source.Load(path), source.LastError);
        return source;
    }

    [Theory]
    [InlineData("101325", true)]
    [InlineData("95000.5", true)]
    [InlineData("C", false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("45", false)]
    [InlineData("-101325", false)]
    [InlineData("NaN", false)]
    public void Only_Plausible_Pressures_Are_Transmittable(string value, bool expected)
        => Assert.Equal(expected, PressureProfile.IsPressure(value));

    [Fact]
    public void One_Value_Per_Line_Keeps_Every_Sample()
    {
        CsvTelemetrySource source = Load("101325", "101000", "", "100500");

        Assert.Equal(new[] { "101325", "101000", "100500" }, source.Rows.Select(r => r.PacketType));
    }

    [Fact]
    public void Command_Lines_Without_A_Header_Keep_The_First_Sample()
    {
        CsvTelemetrySource source = Load("CMD,$,SIMP,101325", "CMD,$,SIMP,101000 # climbing");

        Assert.Equal(new[] { "101325", "101000" }, source.Rows.Select(r => r.PacketType));
    }

    [Fact]
    public void Comment_Lines_Are_Ignored()
    {
        CsvTelemetrySource source = Load("# judges' profile", "CMD,$,SIMP,101325");

        Assert.Single(source.Rows);
    }

    [Fact]
    public void A_Telemetry_File_Is_Not_A_Pressure_Profile()
        => Assert.False(PressureProfile.TryParse(
            new[] { "2722,00:00:01,0001,C,F" }, out _));

    [Fact]
    public void Replaying_Telemetry_Marks_Every_Frame_As_Not_Transmittable()
    {
        using var engine = new ReplayEngine();
        CsvTelemetrySource source = Load("a,b,c,d", "2722,00:00:01,0001,C,F");
        Assert.True(engine.Load(source));
        ReplayFrameEventArgs? frame = null;
        engine.FrameEmitted += (_, e) => frame = e;

        Assert.True(engine.StepOnce());

        Assert.False(frame!.IsTransmittable);
    }

    [Fact]
    public void Replaying_A_Pressure_Profile_Is_Transmittable()
    {
        using var engine = new ReplayEngine { TeamId = 1000 };
        Assert.True(engine.Load(Load("CMD,$,SIMP,101325")));
        ReplayFrameEventArgs? frame = null;
        engine.FrameEmitted += (_, e) => frame = e;

        Assert.True(engine.StepOnce());

        Assert.True(frame!.IsTransmittable);
        Assert.Equal("#CMD,1000,SIMP,101325~", frame.Command);
    }

    [Fact]
    public void Nothing_Is_Sent_Without_Approval()
    {
        var gate = new SimulationUplinkGate();

        Assert.Equal(UplinkDecision.Hold, gate.Decide(linkConnected: true, transmittable: true));
    }

    [Fact]
    public void An_Approved_Uplink_Sends_Pressure_And_Skips_The_Rest()
    {
        var gate = new SimulationUplinkGate();
        gate.Arm();

        Assert.Equal(UplinkDecision.Send, gate.Decide(true, true));
        Assert.Equal(UplinkDecision.Skip, gate.Decide(true, false));
    }

    [Fact]
    public void Losing_The_Link_Withdraws_The_Approval()
    {
        var gate = new SimulationUplinkGate();
        gate.Arm();

        Assert.Equal(UplinkDecision.Local, gate.Decide(false, true));
        Assert.Equal(UplinkDecision.Hold, gate.Decide(true, true));
    }
}
