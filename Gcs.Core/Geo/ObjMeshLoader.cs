using System.Globalization;

namespace Gcs.Core.Geo;

/// <summary>
/// Wavefront OBJ reader (positions + triangle faces). Texture coordinates are
/// ignored - the twin shades by theme color, not materials - but face references
/// of every common form (v, v/vt, v//vn, v/vt/vn, including negative indices) are
/// understood so real Blender exports parse. Faces with more than three corners are
/// fan-triangulated, which is how OBJ exporters with quads/NGons are conventionally
/// flattened.
/// </summary>
public static class ObjMeshLoader
{
    /// <summary>Reads an OBJ document; null when it yields no usable triangles.</summary>
    public static TwinMesh? Load(TextReader reader)
    {
        var positions = new List<double>();
        var rawIndices = new List<int>();

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            line = line.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            if (line.StartsWith("v ", StringComparison.Ordinal))
            {
                string[] parts = Split(line);
                if (parts.Length >= 4
                    && Try(parts[1], out double x)
                    && Try(parts[2], out double y)
                    && Try(parts[3], out double z))
                {
                    positions.Add(x);
                    positions.Add(y);
                    positions.Add(z);
                }

                continue;
            }

            if (line.StartsWith("f ", StringComparison.Ordinal))
            {
                string[] corners = Split(line);
                int vertexCount = positions.Count / 3;

                // Collect this face's resolved vertex indices, then fan-triangulate.
                var face = new List<int>(corners.Length - 1);
                for (int i = 1; i < corners.Length; i++)
                {
                    string ref0 = corners[i];
                    int slash = ref0.IndexOf('/');
                    string vertexToken = slash >= 0 ? ref0[..slash] : ref0;

                    if (!int.TryParse(vertexToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index))
                    {
                        face.Clear();
                        break;
                    }

                    // OBJ is 1-based; negative counts back from the end.
                    int resolved = index > 0 ? index - 1 : vertexCount + index;
                    if (resolved < 0 || resolved >= vertexCount)
                    {
                        face.Clear();
                        break;
                    }

                    face.Add(resolved);
                }

                for (int i = 2; i < face.Count; i++)
                {
                    rawIndices.Add(face[0]);
                    rawIndices.Add(face[i - 1]);
                    rawIndices.Add(face[i]);
                }
            }
        }

        if (rawIndices.Count < 3)
            return null;

        return new TwinMesh { Positions = positions, Indices = rawIndices };
    }

    private static string[] Split(string line) => line.Split(
        (char[]?)null,
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool Try(string token, out double value)
        => double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
