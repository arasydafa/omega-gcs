using Gcs.Core.Geo;

namespace Gcs.Tests;

/// <summary>
/// Pins the map maths to the legacy Form1.cs behaviour: haversine with R = 6371 km,
/// "{0:0000}" metres, "{0:00.0000}"/"{0:000.0000}" coordinates, 0/0 = no fix.
/// </summary>
public class MapLogicTests
{
    [Fact]
    public void Haversine_SamePoint_IsZero()
    {
        Assert.Equal(0d, GeoDistance.HaversineMetres(-7.276632, 112.793830, -7.276632, 112.793830));
    }

    [Fact]
    public void Haversine_OneDegreeLatitude_IsAbout111Kilometres()
    {
        double metres = GeoDistance.HaversineMetres(0, 0, 1, 0);

        // 2*pi*R/360 with R = 6371 km => 111.194 km.
        Assert.InRange(metres, 111_000, 111_400);
    }

    [Fact]
    public void Haversine_MatchesIndependentLawOfCosinesReference()
    {
        // PENS (the legacy commented-out default) -> the dummy telemetry position.
        const double lat1 = -7.276632, lon1 = 112.793830;
        const double lat2 = -7.2802, lon2 = 112.7831;

        static double ToRad(double deg) => deg * (Math.PI / 180);

        double reference = GeoDistance.EarthRadiusKilometres * 1000 * Math.Acos(
            Math.Sin(ToRad(lat1)) * Math.Sin(ToRad(lat2))
            + Math.Cos(ToRad(lat1)) * Math.Cos(ToRad(lat2)) * Math.Cos(ToRad(lon2 - lon1)));

        double actual = GeoDistance.HaversineMetres(lat1, lon1, lat2, lon2);

        Assert.InRange(Math.Abs(actual - reference), 0, 0.05);
    }

    [Fact]
    public void Haversine_IsSymmetric()
    {
        double a = GeoDistance.HaversineMetres(-7.276632, 112.793830, -7.2802, 112.7831);
        double b = GeoDistance.HaversineMetres(-7.2802, 112.7831, -7.276632, 112.793830);

        Assert.InRange(Math.Abs(a - b), 0, 1e-6);
    }

    [Theory]
    [InlineData(0, "0000")]
    [InlineData(123.4, "0123")]
    [InlineData(12345.6, "12346")]
    [InlineData(-42, "-0042")]
    public void FormatMetres_UsesLegacyFourDigitPadding(double metres, string expected)
    {
        Assert.Equal(expected, GeoDistance.FormatMetres(metres));
    }

    [Theory]
    [InlineData(0, "00.0000")]
    [InlineData(-7.2802, "-07.2802")]
    [InlineData(3.5, "03.5000")]
    public void FormatLatitude_UsesLegacyPattern(double degrees, string expected)
    {
        Assert.Equal(expected, GeoDistance.FormatLatitude(degrees));
    }

    [Theory]
    [InlineData(0, "000.0000")]
    [InlineData(112.7831, "112.7831")]
    public void FormatLongitude_UsesLegacyPattern(double degrees, string expected)
    {
        Assert.Equal(expected, GeoDistance.FormatLongitude(degrees));
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(-7.2802, 0, true)]
    [InlineData(0, 112.7831, true)]
    [InlineData(-7.2802, 112.7831, true)]
    [InlineData(91, 112.7831, false)]
    [InlineData(-7.2802, 181, false)]
    public void HasFix_Requires_A_Finite_In_Range_Non_Zero_Position(
        double lat,
        double lon,
        bool expected)
    {
        Assert.Equal(expected, GeoDistance.HasFix(lat, lon));
    }
}
