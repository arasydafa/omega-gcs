using Gcs.Core.Units;

namespace Gcs.Tests;

public sealed class UnitSystemTests
{
    [Fact]
    public void Metric_Leaves_Values_And_Units_Alone()
    {
        Assert.Equal(123.4, Units.Altitude(123.4, UnitSystem.Metric), 3);
        Assert.Equal(20.0, Units.Temperature(20.0, UnitSystem.Metric), 3);
        Assert.Equal(1000.0, Units.Distance(1000.0, UnitSystem.Metric), 3);
        Assert.Equal("m", Units.AltitudeUnit(UnitSystem.Metric));
        Assert.Equal("°C", Units.TemperatureUnit(UnitSystem.Metric));
        Assert.Equal("m", Units.DistanceUnit(UnitSystem.Metric));
    }

    [Fact]
    public void Imperial_Converts_Altitude_Temperature_And_Distance()
    {
        Assert.Equal(328.084, Units.Altitude(100, UnitSystem.Imperial), 3);
        Assert.Equal(68.0, Units.Temperature(20.0, UnitSystem.Imperial), 3);
        Assert.Equal(0.621371, Units.Distance(1000, UnitSystem.Imperial), 5);
        Assert.Equal("ft", Units.AltitudeUnit(UnitSystem.Imperial));
        Assert.Equal("°F", Units.TemperatureUnit(UnitSystem.Imperial));
        Assert.Equal("mi", Units.DistanceUnit(UnitSystem.Imperial));
    }

    [Fact]
    public void Setting_Round_Trips_And_Unknown_Falls_Back_To_Metric()
    {
        Assert.Equal("imperial", Units.ToSetting(UnitSystem.Imperial));
        Assert.Equal(UnitSystem.Imperial, Units.FromSetting(" IMPERIAL "));
        Assert.Equal(UnitSystem.Metric, Units.FromSetting("metric"));
        Assert.Equal(UnitSystem.Metric, Units.FromSetting("wat"));
        Assert.Equal(UnitSystem.Metric, Units.FromSetting(null));
    }

    [Fact]
    public void Formatting_Uses_The_Right_Unit_Scale()
    {
        Assert.Equal("123.4", Units.FormatAltitude(123.4, UnitSystem.Metric));
        Assert.Equal("404.9", Units.FormatAltitude(123.4, UnitSystem.Imperial));
        Assert.Equal("20.0", Units.FormatTemperature(20.0, UnitSystem.Metric));
        Assert.Equal("68.0", Units.FormatTemperature(20.0, UnitSystem.Imperial));
        Assert.Equal("1000", Units.FormatDistance(1000, UnitSystem.Metric));
        Assert.Equal("0.62", Units.FormatDistance(1000, UnitSystem.Imperial));
    }
}
