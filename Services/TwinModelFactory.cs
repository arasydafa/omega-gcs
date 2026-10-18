using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Gcs.Core.Geo;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Operator-supplied 3D models for the payload twin: the mission profile carries a
/// model path per slot - the container shell and every payload pod - and this factory
/// turns it into a frozen WPF mesh. Resolution follows the rule the profile documents:
/// an absolute path stands as-is, a relative one is tried next to the profile file
/// first and next to the executable second. Every failure - missing file, unreadable,
/// malformed content, unsupported extension - yields null, and the twin renders its
/// procedural meshes instead: an asset is decoration, never a dependency.
/// </summary>
public sealed class TwinModelFactory
{
    private readonly Dictionary<string, MeshGeometry3D?> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Frozen mesh centered and scaled to <paramref name="targetSize"/>, or null when
    /// the slot is empty or the file cannot be used. Misses are cached too, so a
    /// dropped file costs one IO probe per swap, not one per frame; a live profile
    /// swap constructs a new factory, which is what re-tries the disk.
    /// </summary>
    public MeshGeometry3D? Load(string? model, string? profileDirectory, double targetSize)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;

        string resolved = Resolve(model, profileDirectory);
        string cacheKey = resolved + "|" + targetSize.ToString(CultureInfo.InvariantCulture);

        if (_cache.TryGetValue(cacheKey, out MeshGeometry3D? cached))
            return cached;

        MeshGeometry3D? mesh = Build(ModelMeshLoader.Load(resolved)?.Normalized(targetSize));
        _cache[cacheKey] = mesh;
        return mesh;
    }

    /// <summary>Absolute paths stand; relative paths prefer the profile folder, then the exe folder.
    /// Public so the profile editor can show the same resolution the twin uses.</summary>
    public static string Resolve(string model, string? profileDirectory)
    {
        if (Path.IsPathRooted(model))
            return model;

        if (!string.IsNullOrEmpty(profileDirectory))
        {
            string nextToProfile = Path.GetFullPath(Path.Combine(profileDirectory, model));
            if (File.Exists(nextToProfile))
                return nextToProfile;
        }

        // Existence does not matter here: the loader turns a missing file into null.
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, model));
    }

    /// <summary>Core's render-agnostic mesh into a frozen WPF geometry (null in, null out).</summary>
    private static MeshGeometry3D? Build(TwinMesh? mesh)
    {
        if (mesh is null || mesh.Positions.Count < 3 || mesh.Indices.Count < 3)
            return null;

        var geometry = new MeshGeometry3D();

        for (int i = 0; i + 2 < mesh.Positions.Count; i += 3)
            geometry.Positions.Add(new Point3D(mesh.Positions[i], mesh.Positions[i + 1], mesh.Positions[i + 2]));

        if (mesh.Normals is { Count: > 0 } normals && normals.Count == mesh.Positions.Count)
        {
            for (int i = 0; i + 2 < normals.Count; i += 3)
                geometry.Normals.Add(new Vector3D(normals[i], normals[i + 1], normals[i + 2]));
        }

        foreach (int index in mesh.Indices)
            geometry.TriangleIndices.Add(index);

        geometry.Freeze();
        return geometry;
    }
}
