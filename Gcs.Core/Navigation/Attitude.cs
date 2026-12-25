namespace Gcs.Core.Navigation;

/// <summary>Degrees. Heading is null when there is no usable magnetometer reading.</summary>
public readonly record struct AttitudeEstimate(double Roll, double Pitch, double? Heading);

/// <summary>
/// Estimates orientation from one accelerometer and magnetometer sample, for a sensor
/// mounted with X forward, Y left and Z up, reading +1 g on Z when level. It takes the
/// accelerometer to be measuring gravity only, so it is wrong under thrust, parachute
/// shock or free fall, and the heading is magnetic and uncalibrated.
/// </summary>
public static class Attitude
{
    public static AttitudeEstimate? Estimate(
        (double X, double Y, double Z) acceleration, (double X, double Y, double Z)? magnetic = null)
    {
        if (Normalize(acceleration) is not { } up)
            return null;

        double roll = Degrees(Math.Atan2(up.Y, up.Z));
        double pitch = Degrees(Math.Atan2(up.X, Math.Sqrt(up.Y * up.Y + up.Z * up.Z)));

        double? heading = null;
        // Magnetic field crossed with up points east; its vertical part drops out.
        if (magnetic is { } field && Normalize(Cross(field, up)) is { } east)
        {
            var north = Cross(up, east);
            heading = (Degrees(Math.Atan2(east.X, north.X)) + 360) % 360;
        }

        return new AttitudeEstimate(roll, pitch, heading);
    }

    private static (double X, double Y, double Z)? Normalize((double X, double Y, double Z) v)
    {
        double length = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        return length > 1e-6 && double.IsFinite(length) ? (v.X / length, v.Y / length, v.Z / length) : null;
    }

    private static (double X, double Y, double Z) Cross(
        (double X, double Y, double Z) a, (double X, double Y, double Z) b)
        => (a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    private static double Degrees(double radians) => radians * 180 / Math.PI;
}
