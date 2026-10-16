namespace Gcs.Core.Geo;

/// <summary>
/// Where each payload module sits on the container twin: pure layout math with no
/// rendering types, so the topology (columns per ring, face angle, height on the shell)
/// is pinned by tests and the 3D host only turns placements into transforms.
///
/// The container reads as a tube with pods bolted around its waist: up to four modules
/// share one ring, extra payloads stack into further rings above it, and every pod sits
/// half a step off the ring seams so no module parks hidden exactly behind the body axis
/// at the default camera yaw. A released pod always drifts away along its own face
/// normal, which the angle defines.
/// </summary>
public static class PayloadTwinLayout
{
    /// <summary>Ring capacity: payloads beyond this stack into another ring.</summary>
    public const int MaxPerRow = 4;

    /// <summary>
    /// One module's placement on the shell. Angle 0 faces +X and grows counter-clockwise
    /// around the +Y body axis; <see cref="HeightFraction"/> is 0 at the base and 1 at
    /// the nose shoulder; <see cref="Columns"/> is the ring size the module belongs to
    /// (the last ring may hold fewer modules than a full one).
    /// </summary>
    public readonly record struct ModulePlacement(
        int Index,
        int Row,
        int Columns,
        double AngleRadians,
        double HeightFraction);

    /// <summary>Places <paramref name="moduleCount"/> modules in profile order; non-positive counts place none.</summary>
    public static IReadOnlyList<ModulePlacement> Place(int moduleCount)
    {
        if (moduleCount <= 0)
            return Array.Empty<ModulePlacement>();

        int perRow = Math.Min(moduleCount, MaxPerRow);
        int rows = (moduleCount + perRow - 1) / perRow;

        var placements = new List<ModulePlacement>(moduleCount);
        for (int index = 0; index < moduleCount; index++)
        {
            int row = index / perRow;
            int column = index % perRow;

            // The final ring spreads over its own count, so five payloads read as a full
            // ring of four plus one pod facing a whole ring slot of its own.
            int columns = Math.Min(perRow, moduleCount - row * perRow);

            placements.Add(new ModulePlacement(
                Index: index,
                Row: row,
                Columns: columns,
                AngleRadians: 2.0 * Math.PI * (column + 0.5) / columns,
                HeightFraction: RowHeight(rows, row)));
        }

        return placements;
    }

    /// <summary>A single ring parks mid-body; stacked rings spread from the waist up.</summary>
    private static double RowHeight(int rows, int row)
        => rows == 1 ? 0.42 : 0.30 + 0.26 * row / (rows - 1);
}
