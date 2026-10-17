namespace Gcs.Core.Geo;

/// <summary>
/// Pure attitude geometry: turns heading / pitch / roll into an orthonormal frame and a
/// unit quaternion in the scene's coordinate system (+X east, +Y up, -Z north), and
/// derives heading / pitch from a velocity vector. No rendering types in here - the 3D
/// host wraps the quaternion for WPF - so every rule stays unit-testable.
///
/// Angles are degrees: heading is the compass azimuth of the nose (0 = north, clockwise),
/// pitch is nose-up positive, roll is right-side-down positive.
/// </summary>
public static class AttitudeOrientation
{
    /// <summary>One unit direction in scene coordinates.</summary>
    public readonly record struct Vec3(double X, double Y, double Z);

    /// <summary>Where the model's axes point: +Y = nose, +X = right, +Z = up.</summary>
    public readonly record struct Frame(Vec3 Nose, Vec3 Right, Vec3 Up);

    /// <summary>Unit quaternion, scalar last (the order renderers expect).</summary>
    public readonly record struct Quat(double X, double Y, double Z, double W);

    /// <summary>Orthonormal frame for the three Euler angles.</summary>
    public static Frame Axes(double headingDeg, double pitchDeg, double rollDeg)
    {
        double h = headingDeg * Math.PI / 180.0;
        double p = pitchDeg * Math.PI / 180.0;
        double r = rollDeg * Math.PI / 180.0;

        var nose = new Vec3(Math.Sin(h) * Math.Cos(p), Math.Sin(p), -Math.Cos(h) * Math.Cos(p));
        var right = new Vec3(Math.Cos(h), 0.0, Math.Sin(h));
        var up = Cross(right, nose);

        if (r != 0.0)
        {
            double c = Math.Cos(r);
            double s = Math.Sin(r);

            // Positive roll = right side down: swing right towards -up, up towards right.
            var rolledRight = new Vec3(
                right.X * c - up.X * s,
                right.Y * c - up.Y * s,
                right.Z * c - up.Z * s);
            var rolledUp = new Vec3(
                up.X * c + right.X * s,
                up.Y * c + right.Y * s,
                up.Z * c + right.Z * s);

            right = rolledRight;
            up = rolledUp;
        }

        return new Frame(nose, right, up);
    }

    /// <summary>Unit quaternion rotating the model's identity pose onto <see cref="Axes"/>.</summary>
    public static Quat Quaternion(double headingDeg, double pitchDeg, double rollDeg)
        => FromFrame(Axes(headingDeg, pitchDeg, rollDeg));

    /// <summary>Hamilton product a ⊗ b: rotate by b first, then by a.</summary>
    public static Quat Multiply(Quat a, Quat b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

    /// <summary>Inverse of a unit quaternion (its conjugate): undo a rotation.</summary>
    public static Quat Conjugate(Quat q) => new(-q.X, -q.Y, -q.Z, q.W);

    /// <summary>
    /// Heading and climb angle of a velocity vector given in scene coordinates
    /// (east, up, north): what the GPS track alone proves about attitude. A zero vector
    /// yields a level, north-facing pose - never a NaN.
    /// </summary>
    public static (double HeadingDeg, double PitchDeg) FromTrack(double east, double up, double north)
    {
        double heading = Math.Atan2(east, north) * (180.0 / Math.PI);
        if (heading < 0.0)
            heading += 360.0;

        double pitch = Math.Atan2(up, Math.Sqrt(east * east + north * north)) * (180.0 / Math.PI);
        return (heading, pitch);
    }

    /// <summary>
    /// Rotation matrix (frame as columns: world = M * model) to quaternion, Shepperd's
    /// branch on the largest diagonal element. The input is orthonormal with determinant
    /// +1, so the result is unit length by construction.
    /// </summary>
    private static Quat FromFrame(Frame frame)
    {
        double m00 = frame.Right.X, m01 = frame.Nose.X, m02 = frame.Up.X;
        double m10 = frame.Right.Y, m11 = frame.Nose.Y, m12 = frame.Up.Y;
        double m20 = frame.Right.Z, m21 = frame.Nose.Z, m22 = frame.Up.Z;

        double trace = m00 + m11 + m22;
        if (trace > 0.0)
        {
            double s = Math.Sqrt(trace + 1.0) * 2.0;
            return new Quat((m21 - m12) / s, (m02 - m20) / s, (m10 - m01) / s, s * 0.25);
        }

        if (m00 >= m11 && m00 >= m22)
        {
            double s = Math.Sqrt(1.0 + m00 - m11 - m22) * 2.0;
            return new Quat(s * 0.25, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s);
        }

        if (m11 >= m22)
        {
            double s = Math.Sqrt(1.0 + m11 - m00 - m22) * 2.0;
            return new Quat((m01 + m10) / s, s * 0.25, (m12 + m21) / s, (m02 - m20) / s);
        }

        double t = Math.Sqrt(1.0 + m22 - m00 - m11) * 2.0;
        return new Quat((m02 + m20) / t, (m12 + m21) / t, t * 0.25, (m10 - m01) / t);
    }

    private static Vec3 Cross(Vec3 a, Vec3 b)
        => new(
            a.Y * b.Z - a.Z * b.Y,
            a.Z * b.X - a.X * b.Z,
            a.X * b.Y - a.Y * b.X);
}
