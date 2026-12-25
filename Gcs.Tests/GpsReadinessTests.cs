using Gcs.Core.Health;

namespace Gcs.Tests;

public class GpsReadinessTests
{
    private static GpsInput Second(TimeSpan? age, bool fix, int satellites = 9)
        => new(true, "pocketqube", SourceIsPrimary: false, age, fix, ReportsSatellites: true, satellites);

    [Fact]
    public void A_Silent_Second_Source_Is_Never_Shown_Green()
    {
        Assert.Equal(new GpsVerdict("warn", "pocketqube: no GPS frame yet"),
            GpsReadiness.Evaluate(Second(null, false), 3));
        Assert.Equal("warn", GpsReadiness.Evaluate(Second(TimeSpan.FromSeconds(20), true), 3).State);
    }

    [Fact]
    public void A_Second_Source_Without_A_Fix_Warns_And_With_One_Passes()
    {
        Assert.Equal("warn", GpsReadiness.Evaluate(Second(TimeSpan.FromSeconds(1), false), 3).State);
        Assert.Equal("warn", GpsReadiness.Evaluate(Second(TimeSpan.FromSeconds(1), true, 2), 3).State);
        Assert.Equal(new GpsVerdict("ok", "pocketqube: 9 satellites · fix"),
            GpsReadiness.Evaluate(Second(TimeSpan.FromSeconds(1), true), 3));
    }

    [Fact]
    public void The_Primary_Vehicle_Without_A_Fix_Blocks()
        => Assert.Equal("bad", GpsReadiness.Evaluate(
            new GpsInput(true, null, true, TimeSpan.FromSeconds(1), false, true, 0), 3).State);

    [Fact]
    public void A_Mission_Without_Position_Passes()
        => Assert.Equal("ok", GpsReadiness.Evaluate(default, 3).State);
}
