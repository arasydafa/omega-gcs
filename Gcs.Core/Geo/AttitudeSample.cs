using Gcs.Core.Models;

namespace Gcs.Core.Geo;

/// <summary>
/// Attitude of the vehicle: which numbers exist for a frame and where they came from.
///
/// Conventions, degrees: <see cref="Heading"/> is the compass azimuth of the nose
/// (0 = north, clockwise), <see cref="Pitch"/> is nose-up positive, <see cref="Roll"/> is
/// right-side-down positive. The mission profile carries an axis by binding a custom
/// field with the matching name (<c>Yaw</c>, <c>Pitch</c>, <c>Roll</c> - case-insensitive);
/// an axis the profile does not bind stays null, which is the caller's signal to fall
/// back to what the GPS track alone proves (<see cref="AttitudeOrientation.FromTrack"/>).
/// </summary>
public readonly record struct AttitudeSample(double? Heading, double? Pitch, double? Roll)
{
    /// <summary>
    /// Reads the three angles out of a frame's custom fields. First numeric claim wins
    /// per axis, a text-typed field never becomes an angle, and every scan is over the
    /// profile's short field list - once per frame is cheap.
    /// </summary>
    public static AttitudeSample FromCustomFields(IReadOnlyList<CustomFieldValue> fields)
    {
        double? heading = null;
        double? pitch = null;
        double? roll = null;

        foreach (CustomFieldValue field in fields)
        {
            if (!field.IsNumeric)
                continue;

            if (heading is null && field.Name.Equals("Yaw", StringComparison.OrdinalIgnoreCase))
                heading = field.Number;
            else if (pitch is null && field.Name.Equals("Pitch", StringComparison.OrdinalIgnoreCase))
                pitch = field.Number;
            else if (roll is null && field.Name.Equals("Roll", StringComparison.OrdinalIgnoreCase))
                roll = field.Number;
        }

        return new AttitudeSample(heading, pitch, roll);
    }
}
