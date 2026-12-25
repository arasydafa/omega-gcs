using Gcs.Core.Navigation;

namespace Gcs.Tests;

public class AttitudeEstimateTests
{
    private const double G = 9.81;
    private static readonly double Half = Math.Sqrt(0.5);

    // A field pointing north and down, as in the northern hemisphere, in the body frame
    // of a level vehicle whose nose points the given way.
    private static (double, double, double) North(string nose) => nose switch
    {
        "north" => (200, 0, -400),
        "east" => (0, 200, -400),
        "south" => (-200, 0, -400),
        _ => (0, -200, -400),
    };

    [Theory]
    [InlineData("north", 0)]
    [InlineData("east", 90)]
    [InlineData("south", 180)]
    [InlineData("west", 270)]
    public void A_Level_Vehicle_Reports_Its_Heading(string nose, double heading)
    {
        AttitudeEstimate estimate = Attitude.Estimate((0, 0, G), North(nose))!.Value;

        Assert.Equal(0, estimate.Roll, 6);
        Assert.Equal(0, estimate.Pitch, 6);
        Assert.Equal(heading, estimate.Heading!.Value, 6);
    }

    [Fact]
    public void Nose_Up_Is_Positive_Pitch_And_Does_Not_Move_The_Heading()
    {
        // Facing north, nose raised 45 degrees: forward gains an upward part.
        AttitudeEstimate estimate = Attitude.Estimate(
            (G * Half, 0, G * Half), ((200 - 400) * Half, 0, (-200 - 400) * Half))!.Value;

        Assert.Equal(45, estimate.Pitch, 6);
        Assert.Equal(0, estimate.Roll, 6);
        Assert.Equal(0, estimate.Heading!.Value, 6);
    }

    [Fact]
    public void Right_Side_Down_Is_Positive_Roll()
        => Assert.Equal(90, Attitude.Estimate((0, G, 0))!.Value.Roll, 6);

    [Fact]
    public void Missing_Or_Useless_Inputs_Give_No_Number()
    {
        Assert.Null(Attitude.Estimate((0, 0, 0)));
        Assert.Null(Attitude.Estimate((0, 0, G))!.Value.Heading);
        Assert.Null(Attitude.Estimate((0, 0, G), (0, 0, -400))!.Value.Heading);
    }
}
