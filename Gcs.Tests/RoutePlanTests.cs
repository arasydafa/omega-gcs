using Gcs.Core.Navigation;

namespace Gcs.Tests;

public sealed class RoutePlanTests
{
    private static RouteWaypoint Point(string name, double lat, double lon)
        => new(name, lat, lon, 0);

    [Fact]
    public void Total_Distance_Sums_Each_Segment()
    {
        var route = new[]
        {
            Point("A", -6.2, 106.8),
            Point("B", -6.201, 106.801),
            Point("C", -6.202, 106.802),
        };

        double total = RoutePlan.TotalDistanceMetres(route);

        Assert.True(total > 250);
        Assert.Equal(0, RoutePlan.TotalDistanceMetres(Array.Empty<RouteWaypoint>()));
        Assert.Equal(0, RoutePlan.TotalDistanceMetres([route[0]]));
    }

    [Fact]
    public void Bearing_Is_Clockwise_From_North()
    {
        var north = RoutePlan.BearingDegrees(Point("A", 0, 0), Point("B", 1, 0));
        var east = RoutePlan.BearingDegrees(Point("A", 0, 0), Point("B", 0, 1));

        Assert.InRange(north, 0, 0.1);
        Assert.InRange(east, 89.9, 90.1);
        Assert.Equal("N", RoutePlan.BearingLabel(0));
        Assert.Equal("E", RoutePlan.BearingLabel(90));
        Assert.Equal("S", RoutePlan.BearingLabel(180));
        Assert.Equal("W", RoutePlan.BearingLabel(270));
    }
}
