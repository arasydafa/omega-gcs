using Gcs.Core.Health;

namespace Gcs.Tests;

public sealed class AltitudeTrendTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-10-28T12:00:00Z");

    [Fact]
    public void Breaks_The_Line_Across_A_Silence_And_Scales_To_The_Range()
    {
        var trend = new AltitudeTrend();
        trend.Add(T0, 100);
        trend.Add(T0.AddSeconds(1), 200);
        trend.Add(T0.AddSeconds(10), 300);
        trend.Add(T0.AddSeconds(11), 200);

        TrendShape shape = trend.Shape();

        Assert.Equal(2, shape.Segments.Count);
        Assert.Equal((100d, 300d), (shape.Min, shape.Max));
        Assert.Equal(0, shape.Segments[0][0].Y);
        Assert.Equal(1, shape.Segments[1][0].Y);
        Assert.Equal(1, shape.Segments[1][^1].X);
    }

    [Fact]
    public void Forgets_Samples_Older_Than_The_Window()
    {
        var trend = new AltitudeTrend();
        trend.Add(T0, 900);
        trend.Add(T0.AddMinutes(3), 10);
        trend.Add(T0.AddMinutes(3).AddSeconds(1), 20);

        Assert.Equal(20, trend.Shape().Max);
    }

    [Fact]
    public void A_Slow_Link_Still_Draws_A_Line()
    {
        var trend = new AltitudeTrend();
        for (int i = 0; i < 6; i++)
            trend.Add(T0.AddSeconds(5 * i), 100 + i);

        Assert.Equal(6, Assert.Single(trend.Shape().Segments).Count);
    }
}
