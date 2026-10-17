namespace Gcs.Core.Geo;

/// <summary>
/// Extension-based entry point for the twin's custom 3D model files (.glb, .gltf,
/// .obj, .stl). Every failure mode - missing file, unknown extension, malformed
/// content - returns null rather than throwing, so an operator-supplied asset can
/// never break the payload twin; the viewer substitutes its procedural meshes.
/// </summary>
public static class ModelMeshLoader
{
    /// <summary>Loads a mesh from disk, or null when the file is unusable.</summary>
    public static TwinMesh? Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();

            switch (extension)
            {
                case ".obj":
                {
                    using var reader = new StreamReader(path);
                    return ObjMeshLoader.Load(reader);
                }

                case ".stl":
                {
                    using var stream = File.OpenRead(path);
                    return StlMeshLoader.Load(stream);
                }

                case ".glb":
                case ".gltf":
                    return GltfMeshLoader.Load(path);

                default:
                    return null;
            }
        }
        catch (Exception)
        {
            // IO errors (missing file, no permission, share violations) all mean the
            // same thing to the viewer: render the procedural fallback.
            return null;
        }
    }

    /// <summary>True when <paramref name="path"/> has a supported 3D model extension.</summary>
    public static bool IsSupported(string path)
    {
        string extension = Path.GetExtension(path ?? string.Empty).ToLowerInvariant();
        return extension is ".obj" or ".stl" or ".glb" or ".gltf";
    }
}
