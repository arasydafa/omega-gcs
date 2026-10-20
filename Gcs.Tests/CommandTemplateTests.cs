using Gcs.Core.Profile;
using Xunit;

namespace Gcs.Tests;

/// <summary>
/// Command template rendering and recognition: profile-defined templates replace
/// hard-coded command strings, including the team-less station behavior.
/// </summary>
public class CommandTemplateTests
{
    private const string FlightOn = "CMD,{team},CX,ON";

    // ----- rendering ---------------------------------------------------------

    [Fact]
    public void Render_Substitutes_The_Team_Token()
        => Assert.Equal("CMD,2722,CX,ON", CommandTemplate.Render(FlightOn, ',', "2722"));

    [Fact]
    public void Render_Drops_The_Team_Segment_When_The_Station_Has_No_Team()
        => Assert.Equal("CMD,CX,ON", CommandTemplate.Render(FlightOn, ',', string.Empty));

    [Fact]
    public void Render_Substitutes_Parameter_Values()
        => Assert.Equal(
            "CMD,2722,ST,15:00:10",
            CommandTemplate.Render("CMD,{team},ST,{time}", ',', "2722",
                new Dictionary<string, string> { ["time"] = "15:00:10" }));

    [Fact]
    public void Render_Drops_Parameters_Without_A_Value()
        => Assert.Equal("CMD,2722,ST", CommandTemplate.Render("CMD,{team},ST,{time}", ',', "2722"));

    // ----- matching ----------------------------------------------------------

    [Fact]
    public void A_Exact_Typed_Command_Matches()
    {
        bool ok = CommandTemplate.TryMatch(FlightOn, ',', "CMD,2722,CX,ON", "2722", out var args);

        Assert.True(ok);
        Assert.Empty(args);
    }

    [Fact]
    public void Parameters_Are_Captured_On_Match()
    {
        bool ok = CommandTemplate.TryMatch("CMD,{team},ST,{time}", ',', "CMD,2722,ST,15:00:10", "2722", out var args);

        Assert.True(ok);
        Assert.Equal("15:00:10", args["time"]);
    }

    [Fact]
    public void A_Wrong_Team_Does_Not_Match()
        => Assert.False(CommandTemplate.TryMatch(FlightOn, ',', "CMD,9999,CX,ON", "2722", out _));

    [Fact]
    public void A_Team_Less_Station_Matches_The_Short_Form()
        => Assert.True(CommandTemplate.TryMatch(FlightOn, ',', "CMD,CX,ON", string.Empty, out _));

    [Fact]
    public void A_Team_Less_Station_Rejects_A_Team_Stamped_Line()
        => Assert.False(CommandTemplate.TryMatch(FlightOn, ',', "CMD,2722,CX,ON", string.Empty, out _));

    [Fact]
    public void Trailing_Junk_Does_Not_Match()
        => Assert.False(CommandTemplate.TryMatch(FlightOn, ',', "CMD,2722,CX,ON,JUNK", "2722", out _));

    [Fact]
    public void An_Unknown_Command_Does_Not_Match()
        => Assert.False(CommandTemplate.TryMatch(FlightOn, ',', "CMD,2722,CX,MAYBE", "2722", out _));

    [Fact]
    public void An_Empty_Parameter_Segment_Does_Not_Match()
        => Assert.False(CommandTemplate.TryMatch("CMD,{team},ST,{time}", ',', "CMD,2722,ST,", "2722", out _));

    // ----- placeholders ------------------------------------------------------

    [Fact]
    public void Placeholders_Are_Listed_In_Template_Order()
        => Assert.Equal(
            new[] { "team", "time" },
            CommandTemplate.PlaceholderNames("CMD,{team},ST,{time}", ','));

    [Fact]
    public void Literal_Segments_Are_Not_Placeholders()
        => Assert.False(CommandTemplate.IsPlaceholder("CX", out _));

    [Fact]
    public void Malformed_Placeholders_Are_Not_Placeholders()
    {
        Assert.False(CommandTemplate.IsPlaceholder("{}", out _));
        Assert.False(CommandTemplate.IsPlaceholder("{unclosed", out _));
        Assert.False(CommandTemplate.IsPlaceholder("{two words}", out _));
        Assert.False(CommandTemplate.IsPlaceholder("{a,b}", out _));
    }

    [Fact]
    public void A_Well_Formed_Placeholder_Yields_Its_Bare_Name()
    {
        Assert.True(CommandTemplate.IsPlaceholder("{speed}", out string name));
        Assert.Equal("speed", name);
    }

    // ----- definition object -------------------------------------------------

    [Fact]
    public void The_Legacy_FlightOn_Definition_Renders_And_Matches()
    {
        var command = LegacyMissionProfile.Commands().Single(c => c.Id == "flightOn");

        Assert.Equal("CMD,2722,CX,ON", command.Render("2722"));
        Assert.True(command.TryMatch("CMD,2722,CX,ON", "2722", out var args));
        Assert.Empty(args);
        Assert.True(command.ArgumentsValid(args));
    }

    [Fact]
    public void SetTime_Requires_Its_Time_Parameter()
    {
        var command = LegacyMissionProfile.Commands().Single(c => c.Id == "setTime");

        Assert.True(command.TryMatch("CMD,2722,ST,12:00:00", "2722", out var args));
        Assert.True(command.ArgumentsValid(args));

        Assert.False(command.ArgumentsValid(new Dictionary<string, string>()));
        Assert.False(command.ArgumentsValid(new Dictionary<string, string> { ["time"] = "  " }));
    }

    [Fact]
    public void Every_Legacy_Command_Sends_The_Legacy_Number_Of_Times()
    {
        var commands = LegacyMissionProfile.Commands();

        Assert.All(commands.Where(c => c.Id != "setTime"), c => Assert.Equal(5, c.SendCount));
        Assert.Equal(1, commands.Single(c => c.Id == "setTime").SendCount);
    }

    [Fact]
    public void Flight_Release_And_Reset_Commands_Require_Confirmation()
    {
        var commands = LegacyMissionProfile.Commands();

        string[] guarded =
        [
            "flightOn", "flightOff",
            "sp1xOn", "sp1xOff",
            "sp2xOn", "sp2xOff",
            "reset",
        ];

        Assert.All(commands.Where(c => guarded.Contains(c.Id)), c =>
            Assert.True(c.Confirm, $"{c.Id} changes flight or release state and must confirm."));

        Assert.All(commands.Where(c => !guarded.Contains(c.Id)), c =>
            Assert.False(c.Confirm, $"{c.Id} is a routine command and should not interrupt the operator."));
    }
}
