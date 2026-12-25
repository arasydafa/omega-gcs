using Gcs.Core.Profile;

namespace Gcs.Tests;

/// <summary>
/// Physical/destructive command ids cannot lose their confirmation just because an
/// older profile file was saved with confirm=false. Mission-defined commands opt in.
/// </summary>
public class CommandSafetyTests
{
    [Theory]
    [InlineData("flightOn")]
    [InlineData("flightOff")]
    [InlineData("sp1xOn")]
    [InlineData("sp1xOff")]
    [InlineData("sp2xOn")]
    [InlineData("sp2xOff")]
    [InlineData("reset")]
    public void Critical_Ids_Confirm_Even_When_The_Profile_Opts_Out(string id)
    {
        var command = new CommandDefinition { Id = id, Confirm = false };

        Assert.True(CommandSafety.RequiresConfirmation(command));
    }

    [Fact]
    public void A_Mission_Command_Opts_In_With_Its_Confirm_Flag()
    {
        var arm = new CommandDefinition { Id = "armDrogue", Confirm = true };
        var ping = new CommandDefinition { Id = "ping", Confirm = false };

        Assert.True(CommandSafety.RequiresConfirmation(arm));
        Assert.False(CommandSafety.RequiresConfirmation(ping));
    }

    [Fact]
    public void A_Mission_Command_That_Forgets_The_Flag_Still_Asks()
        => Assert.True(CommandSafety.RequiresConfirmation(new CommandDefinition { Id = "fire" }));

    [Fact]
    public void The_Legacy_Command_Set_Follows_The_Safety_Policy()
    {
        var commands = LegacyMissionProfile.Create().Commands;

        Assert.All(commands, command =>
            Assert.Equal(
                command.Confirm,
                CommandSafety.RequiresConfirmation(command)));
    }
}
