using Gcs.Core.Navigation;

namespace Gcs.Tests;

public class VerticalRateTests
{
    [Fact]
    public void Rate_Appears_After_A_Second_Of_Vehicle_Time()
    {
        var rate = new VerticalRate();

        Assert.Null(rate.Add("10.0", 100));
        Assert.Null(rate.Add("10.5", 95));
        Assert.Equal(-10, rate.Add("11.0", 90)!.Value, 6);
        Assert.Equal(-10, rate.Add("12.0", 80)!.Value, 6);
    }

    [Fact]
    public void Clock_Text_Restarts_And_Gaps_Are_Handled()
    {
        var rate = new VerticalRate();
        rate.Add("10:00:00", 100);
        Assert.Equal(5, rate.Add("10:00:02", 110)!.Value, 6);
        // A long dropout is not a rate, and a restarted clock starts over.
        Assert.Null(rate.Add("10:01:00", 500));
        Assert.Null(rate.Add("09:00:00", 0));
        Assert.Null(rate.Add("", 1));
    }
}
