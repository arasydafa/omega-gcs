using Gcs.Core.Profile;

namespace Gcs.Tests;

/// <summary>
/// Custom commands: any command the mission profile declares — draft lines for the
/// palette, matching, and profile validation — so a mission can put its own CMD
/// entries on the wire without code changes.
/// </summary>
public class CustomCommandTests
{
    // ----- draft lines (palette input pre-fill) ----------------------------

    [Fact]
    public void A_Draft_Places_The_Team_And_Leaves_Parameter_Slots_Empty()
        => Assert.Equal(
            "CMD,2722,ST,",
            CommandTemplate.RenderDraft("CMD,{team},ST,{time}", ',', "2722"));

    [Fact]
    public void A_Draft_Of_A_Team_Less_Station_Drops_The_Team_Segment()
    {
        Assert.Equal(
            "CMD,CX,ON",
            CommandTemplate.RenderDraft("CMD,{team},CX,ON", ',', null));
        Assert.Equal(
            "CMD,CFG,,",
            CommandTemplate.RenderDraft("CMD,{team},CFG,{key},{val}", ',', null));
    }

    [Fact]
    public void A_Draft_Of_A_Ready_Command_Is_Already_A_Sendable_Line()
    {
        var command = LegacyMissionProfile.Commands().Single(c => c.Id == "flightOn");

        string draft = command.Draft("2722");

        Assert.Equal("CMD,2722,CX,ON", draft);
        Assert.True(command.TryMatch(draft, "2722", out var arguments));
        Assert.Empty(arguments);
    }

    [Fact]
    public void A_Draft_Untyped_Into_The_Console_Does_Not_Match_Until_The_Slot_Is_Filled()
    {
        var command = LegacyMissionProfile.Commands().Single(c => c.Id == "setTime");
        string draft = command.Draft("2722");

        // The empty parameter slot must not match (TryMatch needs a non-empty segment),
        // so a half-typed draft can never reach the wire.
        Assert.False(command.TryMatch(draft, "2722", out _));

        Assert.True(command.TryMatch(draft + "12:30:00", "2722", out var arguments));
        Assert.Equal("12:30:00", arguments["time"]);
        Assert.Equal("CMD,2722,ST,12:30:00", command.Render("2722", arguments));
    }

    [Fact]
    public void A_Draft_Respects_The_Commands_Own_Separator()
    {
        var command = new CommandDefinition
        {
            Id = "deployChute",
            Template = "CMD;{team};DPL;ON",
            Separator = ";",
        };

        Assert.Equal("CMD;7;DPL;ON", command.Draft("7"));
        Assert.True(command.TryMatch("CMD;7;DPL;ON", "7", out _));
    }

    // ----- profile round-trip ----------------------------------------------

    [Fact]
    public void Mission_Defined_Commands_Survive_A_Json_Round_Trip()
    {
        var loader = new ProfileLoader();
        var profile = LegacyMissionProfile.Create() with
        {
            Commands =
            [
                .. LegacyMissionProfile.Commands(),
                new CommandDefinition
                {
                    Id = "deployChute",
                    Label = "Deploy Chute",
                    Template = "CMD,{team},DPL,ON",
                    SendCount = 3,
                },
                new CommandDefinition
                {
                    Id = "armDrogue",
                    Label = "Arm Drogue",
                    Template = "CMD,{team},ARM,DROGUE",
                    Confirm = true,
                },
            ],
        };
        Assert.Empty(profile.Validate());

        var reloaded = loader.FromJson(loader.ToJson(profile));

        Assert.NotNull(reloaded);
        Assert.Null(loader.LastError);
        Assert.Empty(reloaded!.Validate());

        CommandDefinition chute = reloaded.Commands.Single(c => c.Id == "deployChute");
        Assert.Equal("Deploy Chute", chute.Label);
        Assert.Equal(3, chute.SendCount);
        Assert.Null(chute.Confirm);
        Assert.True(CommandSafety.RequiresConfirmation(chute));
        Assert.True(reloaded.Commands.Single(c => c.Id == "armDrogue").Confirm);

        // The palette draft of the reloaded command is ready to type/send.
        Assert.Equal("CMD,DPL,ON", chute.Draft(teamId: null));
        Assert.True(chute.TryMatch("CMD,DPL,ON", null, out _));
    }
}
