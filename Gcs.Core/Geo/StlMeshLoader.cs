using System.Globalization;
using System.Text;

namespace Gcs.Core.Geo;

/// <summary>
/// Stereolithography reader supporting both the binary and ASCII encodings.
/// Detection prefers the binary layout check (84 + 50·triangles bytes exactly) over
/// the "solid" magic prefix, because binary files frequently begin with the word
/// "solid" in their 80-byte comment header - trusting the prefix misparses many
/// real exports.
/// </summary>
public static class StlMeshLoader
{
    /// <summary>Reads an STL document from a seekable or buffered stream; null when empty.</summary>
    public static TwinMesh? Load(Stream stream)
    {
        if (!stream.CanSeek)
        {
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            buffer.Position = 0;
            return Load(buffer);
        }

        long start = stream.Position;

        if (LooksBinary(stream))
        {
            stream.Position = start;
            return LoadBinary(stream);
        }

        stream.Position = start;
        using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        return LoadAscii(reader);
    }

    private static bool LooksBinary(Stream stream)
    {
        Span<byte> header = stackalloc byte[84];
        stream.Position = stream.Position;
        int read = stream.Read(header);
        if (read < 84)
            return false;

        uint triangleCount = BitConverter.ToUInt32(header[80..84]);
        long expected = 84L + 50L * triangleCount;

        long length = stream.Length;
        long origin = stream.Position - 84;
        return triangleCount > 0 && origin + expected == length;
    }

    private static TwinMesh? LoadBinary(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);

        reader.ReadBytes(80);                          // comment header
        uint triangleCount = reader.ReadUInt32();

        var positions = new List<double>((int)triangleCount * 9);
        var indices = new List<int>((int)triangleCount * 3);

        for (uint t = 0; t < triangleCount; t++)
        {
            reader.ReadSingle(); reader.ReadSingle(); reader.ReadSingle();   // facet normal
            for (int corner = 0; corner < 3; corner++)
            {
                positions.Add(reader.ReadSingle());
                positions.Add(reader.ReadSingle());
                positions.Add(reader.ReadSingle());
                indices.Add((int)(t * 3 + corner));
            }

            reader.ReadUInt16();                        // attribute byte count
        }

        return positions.Count >= 9
            ? new TwinMesh { Positions = positions, Indices = indices }
            : null;
    }

    private static TwinMesh? LoadAscii(TextReader reader)
    {
        var positions = new List<double>();
        var indices = new List<int>();
        int vertexIndex = 0;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            line = line.Trim();
            if (!line.StartsWith("vertex", StringComparison.OrdinalIgnoreCase))
                continue;

            string[] parts = line.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (parts.Length < 4)
                continue;

            if (double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double z))
            {
                positions.Add(x);
                positions.Add(y);
                positions.Add(z);

                // ASCII STL writes every facet as exactly three vertices, so a rolling
                // triangle closes every third vertex (guards malformed extra vertices).
                if (vertexIndex % 3 == 2)
                {
                    indices.Add(vertexIndex - 2);
                    indices.Add(vertexIndex - 1);
                    indices.Add(vertexIndex);
                }

                vertexIndex++;
            }
        }

        return indices.Count >= 3
            ? new TwinMesh { Positions = positions, Indices = indices }
            : null;
    }
}
