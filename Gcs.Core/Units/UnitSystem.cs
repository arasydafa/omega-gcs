using System.Globalization;

namespace Gcs.Core.Units;

/// <summary>Operator-facing unit system. Persisted as "metric" or "imperial".</summary>
public enum UnitSystem
{
    Metric,
    Imperial,
}

/// <summary>
/// Central display conversions. Wire data, CSV logs and session manifests stay canonical
/// metric; only the operator-facing strings and chart points are converted.
/// </summary>
public static class Units
{
    public const string MetricSetting = "metric";
    public const string ImperialSetting = "imperial";

    private const double FeetPerMetre = 3.280839895013123;
    private const double MilesPerMetre = 1.0 / 1609.344;

    public static UnitSystem FromSetting(string? value)
        => string.Equals(value?.Trim(), ImperialSetting, StringComparison.OrdinalIgnoreCase)
            ? UnitSystem.Imperial
            : UnitSystem.Metric;

    public static string ToSetting(UnitSystem units)
        => units == UnitSystem.Imperial ? ImperialSetting : MetricSetting;

    public static double Altitude(double metres, UnitSystem units)
        => units == UnitSystem.Imperial ? metres * FeetPerMetre : metres;

    public static double Temperature(double celsius, UnitSystem units)
        => units == UnitSystem.Imperial ? celsius * 9.0 / 5.0 + 32.0 : celsius;

    public static double Distance(double metres, UnitSystem units)
        => units == UnitSystem.Imperial ? metres * MilesPerMetre : metres;

    public static string AltitudeUnit(UnitSystem units)
        => units == UnitSystem.Imperial ? "ft" : "m";

    public static string TemperatureUnit(UnitSystem units)
        => units == UnitSystem.Imperial ? "°F" : "°C";

    public static string DistanceUnit(UnitSystem units)
        => units == UnitSystem.Imperial ? "mi" : "m";

    public static string FormatAltitude(double metres, UnitSystem units)
        => Altitude(metres, units).ToString(
            units == UnitSystem.Imperial ? "0.0" : "000.0",
            CultureInfo.InvariantCulture);

    public static string FormatTemperature(double celsius, UnitSystem units)
        => Temperature(celsius, units).ToString(
            units == UnitSystem.Imperial ? "0.0" : "00.0",
            CultureInfo.InvariantCulture);

    public static string FormatDistance(double metres, UnitSystem units)
        => Distance(metres, units).ToString(
            units == UnitSystem.Imperial ? "0.00" : "0000",
            CultureInfo.InvariantCulture);

    public static string FormatDistanceWithUnit(double metres, UnitSystem units)
        => $"{FormatDistance(metres, units)} {DistanceUnit(units)}";
}
