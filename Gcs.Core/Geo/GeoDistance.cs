using System.Globalization;

namespace Gcs.Core.Geo;

/// <summary>
/// The maths behind the legacy Map tab (Form1.cs "Map Configuration" region), lifted out
/// of the view so it can be unit tested.
///
/// <para>
/// <c>Map_Load</c> (L803-826) computed the great-circle distance with this exact
/// haversine and Earth radius (6371 km), then formatted it with <c>{0:0000}</c>; the GCS
/// coordinates were formatted with <c>{0:00.0000}</c> / <c>{0:000.0000}</c> (L746-747),
/// and a 0/0 position meant "no fix" (L823-826).
/// </para>
/// </summary>
public static class GeoDistance
{
    /// <summary>Earth radius in kilometres, exactly the value the legacy code used.</summary>
    public const double EarthRadiusKilometres = 6371;

    /// <summary>Great-circle distance in metres between two WGS-84 points in degrees.</summary>
    public static double HaversineMetres(double lat1Deg, double lon1Deg, double lat2Deg, double lon2Deg)
    {
        double dLat1InRad = lat1Deg * (Math.PI / 180);
        double dLong1InRad = lon1Deg * (Math.PI / 180);
        double dLat2InRad = lat2Deg * (Math.PI / 180);
        double dLong2InRad = lon2Deg * (Math.PI / 180);

        double dLongitude = dLong2InRad - dLong1InRad;
        double dLatitude = dLat2InRad - dLat1InRad;

        // Intermediate result a.
        double a = Math.Pow(Math.Sin(dLatitude / 2), 2)
                   + Math.Cos(dLat1InRad) * Math.Cos(dLat2InRad) * Math.Pow(Math.Sin(dLongitude / 2), 2);

        // Intermediate result c (great circle distance in Radians).
        double c = 2 * Math.Asin(Math.Sqrt(a));

        return EarthRadiusKilometres * c * 1000;
    }

    /// <summary>Legacy <c>String.Format("{0:0000}", distance)</c>: whole metres, min. 4 digits.</summary>
    public static string FormatMetres(double metres)
        => metres.ToString("0000", CultureInfo.InvariantCulture);

    /// <summary>Legacy GCS latitude format <c>{0:00.0000}</c>.</summary>
    public static string FormatLatitude(double degrees)
        => degrees.ToString("00.0000", CultureInfo.InvariantCulture);

    /// <summary>Legacy GCS longitude format <c>{0:000.0000}</c>.</summary>
    public static string FormatLongitude(double degrees)
        => degrees.ToString("000.0000", CultureInfo.InvariantCulture);

    /// <summary>
    /// A usable position: finite, inside the WGS-84 ranges, and not the legacy 0/0
    /// "no fix" sentinel.
    /// </summary>
    public static bool HasFix(double latitude, double longitude)
        => double.IsFinite(latitude)
           && double.IsFinite(longitude)
           && latitude is >= -90 and <= 90
           && longitude is >= -180 and <= 180
           && !(latitude == 0 && longitude == 0);
}
