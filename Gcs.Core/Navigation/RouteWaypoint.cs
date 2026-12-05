using Gcs.Core.Geo;

namespace Gcs.Core.Navigation;

/// <summary>One operator reference waypoint. This is a planning aid, not an uplinked mission item.</summary>
public sealed record RouteWaypoint(
    string Name,
    double Latitude,
    double Longitude,
    double Altitude);

/// <summary>Pure route maths used by the map planner.</summary>
public static class RoutePlan
{
    public static double TotalDistanceMetres(IReadOnlyList<RouteWaypoint> route)
    {
        double total = 0;
        for (int i = 1; i < route.Count; i++)
        {
            total += GeoDistance.HaversineMetres(
                route[i - 1].Latitude,
                route[i - 1].Longitude,
                route[i].Latitude,
                route[i].Longitude);
        }

        return total;
    }

    /// <summary>Initial bearing from the first point to the second, degrees clockwise from north.</summary>
    public static double BearingDegrees(RouteWaypoint from, RouteWaypoint to)
    {
        double lat1 = from.Latitude * Math.PI / 180;
        double lat2 = to.Latitude * Math.PI / 180;
        double dLon = (to.Longitude - from.Longitude) * Math.PI / 180;

        double y = Math.Sin(dLon) * Math.Cos(lat2);
        double x = Math.Cos(lat1) * Math.Sin(lat2)
                   - Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(dLon);

        double degrees = Math.Atan2(y, x) * 180 / Math.PI;
        return (degrees + 360) % 360;
    }

    public static string BearingLabel(double degrees)
    {
        string[] labels = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
        int index = (int)Math.Round(((degrees % 360) + 360) % 360 / 45.0) % 8;
        return labels[index];
    }
}
