using Gcs.Core.Geo;
using Gcs.Core.Models;

namespace Gcs.Tests;

/// <summary>
/// Vehicle attitude: the GPS-track fallback (heading / climb angle from a velocity
/// vector), the custom-field convention the mission profile binds (Yaw / Pitch / Roll)
/// and the Euler angles -> frame -> quaternion math the 3D scene renders with. The scene
/// frame is +X east, +Y up, -Z north; degrees, heading compass-true, pitch nose-up,
/// roll right-side-down.
/// </summary>
public sealed class AttitudeTests
{
    private const double Tolerance = 1e-6;

    // ----- GPS-track fallback ---------------------------------------------

    [Theory]
    [InlineData(0.0, 10.0, 0.0)]   // pure north
    [InlineData(10.0, 0.0, 90.0)]  // pure east
    [InlineData(0.0, -10.0, 180.0)] // pure south
    [InlineData(-10.0, 0.0, 270.0)] // pure west
    public void Track_Reports_The_Compass_Heading_Of_The_Motion(
        double east,
        double north,
        double expectedHeading)
    {
        var (heading, pitch) = AttitudeOrientation.FromTrack(east, 0.0, north);

        Assert.Equal(expectedHeading, heading, 3);
        Assert.Equal(0.0, pitch, 3);
    }

    [Fact]
    public void Track_Reports_Climb_And_Descent_As_A_Pitch_Angle()
    {
        var (climbHeading, climbPitch) = AttitudeOrientation.FromTrack(0.0, 10.0, 10.0);
        Assert.Equal(0.0, climbHeading, 3);
        Assert.Equal(45.0, climbPitch, 3);

        var (_, descentPitch) = AttitudeOrientation.FromTrack(0.0, -10.0, 10.0);
        Assert.Equal(-45.0, descentPitch, 3);

        // Straight up: the climb angle saturates at 90, never NaN.
        var (_, verticalPitch) = AttitudeOrientation.FromTrack(0.0, 1.0, 0.0);
        Assert.Equal(90.0, verticalPitch, 3);
    }

    [Fact]
    public void Track_Without_Motion_Faces_North_Instead_Of_Returning_NaN()
    {
        var (heading, pitch) = AttitudeOrientation.FromTrack(0.0, 0.0, 0.0);

        Assert.Equal(0.0, heading, 3);
        Assert.Equal(0.0, pitch, 3);
    }

    // ----- frame / quaternion ----------------------------------------------

    [Fact]
    public void Zero_Angles_Face_The_Nose_North_With_The_Roll_Axis_Level()
    {
        AttitudeOrientation.Quat q = AttitudeOrientation.Quaternion(0.0, 0.0, 0.0);

        // Model +Y (nose) points north (-Z), +X stays east, +Z swings up to the sky.
        var nose = Rotate(q, 0.0, 1.0, 0.0);
        Assert.Equal(0.0, nose.X, Tolerance);
        Assert.Equal(0.0, nose.Y, Tolerance);
        Assert.Equal(-1.0, nose.Z, Tolerance);

        var right = Rotate(q, 1.0, 0.0, 0.0);
        Assert.Equal(1.0, right.X, Tolerance);
        Assert.Equal(0.0, right.Y, Tolerance);
        Assert.Equal(0.0, right.Z, Tolerance);

        var up = Rotate(q, 0.0, 0.0, 1.0);
        Assert.Equal(0.0, up.X, Tolerance);
        Assert.Equal(1.0, up.Y, Tolerance);
        Assert.Equal(0.0, up.Z, Tolerance);
    }

    [Theory]
    [InlineData(0.0, 0.0, 0.0, -1.0)]    // north
    [InlineData(90.0, 0.0, 1.0, 0.0)]    // east
    [InlineData(180.0, 0.0, 0.0, 1.0)]   // south (model +Z = north, so +Z points behind)
    [InlineData(270.0, 0.0, -1.0, 0.0)]  // west
    public void Quaternion_Turns_The_Nose_To_Each_Heading(
        double heading,
        double pitch,
        double expectedX,
        double expectedZ)
    {
        AttitudeOrientation.Quat q = AttitudeOrientation.Quaternion(heading, pitch, 0.0);
        var nose = Rotate(q, 0.0, 1.0, 0.0);

        Assert.Equal(expectedX, nose.X, Tolerance);
        Assert.Equal(0.0, nose.Y, Tolerance);
        Assert.Equal(expectedZ, nose.Z, Tolerance);
    }

    [Fact]
    public void Quaternion_Tilts_The_Nose_Up_For_A_Climb()
    {
        AttitudeOrientation.Quat q = AttitudeOrientation.Quaternion(0.0, 30.0, 0.0);
        var nose = Rotate(q, 0.0, 1.0, 0.0);

        Assert.Equal(0.0, nose.X, Tolerance);
        Assert.Equal(0.5, nose.Y, Tolerance);
        Assert.Equal(-Math.Sqrt(3.0) / 2.0, nose.Z, Tolerance);
    }

    [Fact]
    public void Positive_Roll_Swings_The_Right_Axis_Down()
    {
        AttitudeOrientation.Quat q = AttitudeOrientation.Quaternion(0.0, 0.0, 90.0);

        var right = Rotate(q, 1.0, 0.0, 0.0);
        Assert.Equal(0.0, right.X, Tolerance);
        Assert.Equal(-1.0, right.Y, Tolerance);
        Assert.Equal(0.0, right.Z, Tolerance);

        // The nose must not move - still level-north: roll spins around it.
        var nose = Rotate(q, 0.0, 1.0, 0.0);
        Assert.Equal(0.0, nose.X, Tolerance);
        Assert.Equal(0.0, nose.Y, Tolerance);
        Assert.Equal(-1.0, nose.Z, Tolerance);
    }

    [Fact]
    public void Quaternion_Stays_Unit_Length_Across_An_Angle_Sweep()
    {
        foreach (double heading in new[] { 0.0, 37.0, 123.0, 300.0 })
        foreach (double pitch in new[] { -45.0, 0.0, 60.0 })
        foreach (double roll in new[] { -160.0, 0.0, 45.0 })
        {
            AttitudeOrientation.Quat q = AttitudeOrientation.Quaternion(heading, pitch, roll);
            double norm = q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W;

            Assert.Equal(1.0, norm, Tolerance);
        }
    }

    // ----- profile convention (custom fields) -------------------------------

    [Fact]
    public void Fields_Pick_Yaw_Pitch_Roll_Case_Insensitively_And_Skip_Text()
    {
        var fields = new[]
        {
            new CustomFieldValue { Name = "yaw", IsNumeric = true, Number = 37.5 },
            new CustomFieldValue { Name = "Pitch", IsNumeric = true, Number = -6.0 },
            new CustomFieldValue { Name = "ROLL", IsNumeric = false, Text = "left" },
            new CustomFieldValue { Name = "fuel", IsNumeric = true, Number = 12.0 },
        };

        AttitudeSample sample = AttitudeSample.FromCustomFields(fields);

        Assert.Equal(37.5, sample.Heading);
        Assert.Equal(-6.0, sample.Pitch);

        // Text-typed ROLL is not an angle: the axis stays null for the track fallback.
        Assert.Null(sample.Roll);
    }

    [Fact]
    public void Fields_Keep_The_First_Numeric_Claim_And_Null_When_The_Profile_Carries_No_Axis()
    {
        var both = new[]
        {
            new CustomFieldValue { Name = "Yaw", IsNumeric = true, Number = 10.0 },
            new CustomFieldValue { Name = "yaw", IsNumeric = true, Number = 20.0 },
        };

        AttitudeSample sample = AttitudeSample.FromCustomFields(both);
        Assert.Equal(10.0, sample.Heading);
        Assert.Null(sample.Pitch);
        Assert.Null(sample.Roll);

        AttitudeSample empty = AttitudeSample.FromCustomFields(Array.Empty<CustomFieldValue>());
        Assert.Null(empty.Heading);
        Assert.Null(empty.Pitch);
        Assert.Null(empty.Roll);
    }

    [Fact]
    public void Multiplying_With_The_Conjugate_Rotates_By_The_Identity()
    {
        var q = AttitudeOrientation.Quaternion(47.0, 21.0, -13.0);

        var identity = AttitudeOrientation.Multiply(q, AttitudeOrientation.Conjugate(q));

        var (x, y, z) = Rotate(identity, 1.0, 2.0, 3.0);
        Assert.Equal(1.0, x, 9);
        Assert.Equal(2.0, y, 9);
        Assert.Equal(3.0, z, 9);
    }

    [Fact]
    public void Multiply_Composes_Rotations_In_Application_Order()
    {
        // a * b means "rotate by b first, then by a" - the relative pod attitude is
        // composed exactly this way (container frame, then mounting, then payload).
        var first = AttitudeOrientation.Quaternion(30.0, 0.0, 0.0);
        var second = AttitudeOrientation.Quaternion(0.0, 20.0, 0.0);

        var (ix, iy, iz) = Rotate(first, 0.0, 0.0, 1.0);
        var (sx, sy, sz) = Rotate(second, ix, iy, iz);
        var (cx, cy, cz) = Rotate(AttitudeOrientation.Multiply(second, first), 0.0, 0.0, 1.0);

        Assert.Equal(sx, cx, 9);
        Assert.Equal(sy, cy, 9);
        Assert.Equal(sz, cz, 9);
    }

    // ----- helpers ----------------------------------------------------------

    /// <summary>v' = q·v·q* for a unit quaternion.</summary>
    private static (double X, double Y, double Z) Rotate(
        AttitudeOrientation.Quat q,
        double x,
        double y,
        double z)
    {
        double tx = 2.0 * (q.Y * z - q.Z * y);
        double ty = 2.0 * (q.Z * x - q.X * z);
        double tz = 2.0 * (q.X * y - q.Y * x);

        return (
            x + q.W * tx + (q.Y * tz - q.Z * ty),
            y + q.W * ty + (q.Z * tx - q.X * tz),
            z + q.W * tz + (q.X * ty - q.Y * tx));
    }
}
