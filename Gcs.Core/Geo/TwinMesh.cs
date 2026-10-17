namespace Gcs.Core.Geo;

/// <summary>
/// Render-agnostic triangle mesh: flat xyz position/normal triples plus a triangle
/// index list. This is the hand-off shape between the model loaders (OBJ, STL, glTF)
/// and the 3D host, which converts it into scene types - no rendering types in here,
/// so every loader and the normalization math stay unit-testable.
/// </summary>
public sealed record TwinMesh
{
    /// <summary>Vertex positions as flat x,y,z triples.</summary>
    public IReadOnlyList<double> Positions { get; init; } = Array.Empty<double>();

    /// <summary>Triangle list (three vertex indices per triangle).</summary>
    public IReadOnlyList<int> Indices { get; init; } = Array.Empty<int>();

    /// <summary>Vertex normals as flat x,y,z triples; null when the file carried none.</summary>
    public IReadOnlyList<double>? Normals { get; init; }

    public int TriangleCount => Indices.Count / 3;

    /// <summary>
    /// Centers the mesh on its bounding-box center and scales it uniformly so its
    /// largest dimension is <paramref name="targetSize"/> - a team's model renders at
    /// the same visual weight as the procedural meshes regardless of the units it was
    /// authored in (mm, m, inches). A degenerate mesh (no vertices, zero extent) is
    /// returned unchanged: an authoring mistake must never produce NaN transforms.
    /// </summary>
    public TwinMesh Normalized(double targetSize)
    {
        if (Positions.Count < 3)
            return this;

        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;

        for (int i = 0; i + 2 < Positions.Count; i += 3)
        {
            minX = Math.Min(minX, Positions[i]);
            maxX = Math.Max(maxX, Positions[i]);
            minY = Math.Min(minY, Positions[i + 1]);
            maxY = Math.Max(maxY, Positions[i + 1]);
            minZ = Math.Min(minZ, Positions[i + 2]);
            maxZ = Math.Max(maxZ, Positions[i + 2]);
        }

        double extent = Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ));
        if (extent <= 1e-12)
            return this;

        double scale = targetSize / extent;
        double cx = (minX + maxX) / 2.0;
        double cy = (minY + maxY) / 2.0;
        double cz = (minZ + maxZ) / 2.0;

        var positions = new double[Positions.Count];
        for (int i = 0; i + 2 < positions.Length; i += 3)
        {
            positions[i] = (Positions[i] - cx) * scale;
            positions[i + 1] = (Positions[i + 1] - cy) * scale;
            positions[i + 2] = (Positions[i + 2] - cz) * scale;
        }

        // Normals are directions: only renormalize after the uniform scale, never offset.
        double[]? normals = null;
        if (Normals is { Count: > 0 } source && source.Count == Positions.Count)
        {
            normals = new double[source.Count];
            for (int i = 0; i + 2 < normals.Length; i += 3)
            {
                double x = source[i], y = source[i + 1], z = source[i + 2];
                double length = Math.Sqrt(x * x + y * y + z * z);

                if (length > 1e-12)
                {
                    normals[i] = x / length;
                    normals[i + 1] = y / length;
                    normals[i + 2] = z / length;
                }
            }
        }

        return this with { Positions = positions, Normals = normals };
    }
}
