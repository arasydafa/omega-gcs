using System.Text;
using Gcs.Core.Geo;

namespace Gcs.Tests;

/// <summary>
/// Loader contract: every format (OBJ, STL binary/ASCII, glTF/GLB) yields the same
/// render-agnostic TwinMesh shape, malformed or missing files return null instead of
/// throwing, and Normalized() centers and scales any authoring units into the twin's
/// canonical frame.
/// </summary>
public sealed class TwinMeshLoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(),
        "omega-twinmesh-" + Guid.NewGuid().ToString("N"));

    public TwinMeshLoaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    private string File_(string name, string content)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    // ----- OBJ ---------------------------------------------------------------

    [Fact]
    public void Obj_Tetrahedron_Parses_Four_Triangles()
    {
        string path = File_("tetra.obj", """
            # four-vertex tetrahedron
            v 0 0 0
            v 1 0 0
            v 0 1 0
            v 0 0 1
            f 1 2 3
            f 1 4 2
            f 1 3 4
            f 2 4 3
            """);

        TwinMesh? mesh = ModelMeshLoader.Load(path);

        Assert.NotNull(mesh);
        Assert.Equal(12, mesh!.Positions.Count);        // 4 vertices * xyz
        Assert.Equal(4, mesh.TriangleCount);
        Assert.Equal(new[] { 0, 1, 2, 0, 3, 1, 0, 2, 3, 1, 3, 2 }, mesh.Indices);
        Assert.Null(mesh.Normals);
    }

    [Fact]
    public void Obj_Quad_Faces_Are_Fan_Triangulated_And_Slash_References_Resolve()
    {
        string path = File_("quad.obj", """
            v 0 0 0
            v 1 0 0
            v 1 1 0
            v 0 1 0
            vt 0 0
            f 1/1 2/2 3/3 4/4
            """);

        TwinMesh? mesh = ModelMeshLoader.Load(path);

        Assert.NotNull(mesh);
        Assert.Equal(2, mesh!.TriangleCount);
        Assert.Equal(new[] { 0, 1, 2, 0, 2, 3 }, mesh.Indices);
    }

    [Fact]
    public void Obj_Negative_Indices_Count_Back_From_The_End()
    {
        string path = File_("negative.obj", """
            v 0 0 0
            v 1 0 0
            v 0 1 0
            f -3 -2 -1
            """);

        TwinMesh? mesh = ModelMeshLoader.Load(path);

        Assert.NotNull(mesh);
        Assert.Equal(new[] { 0, 1, 2 }, mesh!.Indices);
    }

    [Fact]
    public void Obj_Without_Faces_Has_No_Geometry()
    {
        string path = File_("points.obj", """
            v 0 0 0
            v 1 0 0
            """);

        Assert.Null(ModelMeshLoader.Load(path));
    }

    // ----- STL ---------------------------------------------------------------

    [Fact]
    public void Stl_Ascii_Triangle_Parses()
    {
        string path = File_("tri.stl", """
            solid tri
              facet normal 0 0 1
                outer loop
                  vertex 0 0 0
                  vertex 1 0 0
                  vertex 0 1 0
                endloop
              endfacet
            endsolid tri
            """);

        TwinMesh? mesh = ModelMeshLoader.Load(path);

        Assert.NotNull(mesh);
        Assert.Equal(9, mesh!.Positions.Count);
        Assert.Equal(1, mesh.TriangleCount);
    }

    [Fact]
    public void Stl_Binary_With_A_Solid_Prefix_Header_Parses_As_Binary()
    {
        // Many binary STL writers stamp "solid" into the 80-byte comment header;
        // the loader must detect the binary layout, not trust the magic word.
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            byte[] header = new byte[80];
            Encoding.ASCII.GetBytes("solid misleading ascii-looking header").CopyTo(header, 0);
            writer.Write(header);
            writer.Write(1u);                                  // triangle count
            writer.Write(0f); writer.Write(0f); writer.Write(1f);   // facet normal
            writer.Write(0f); writer.Write(0f); writer.Write(0f);
            writer.Write(1f); writer.Write(0f); writer.Write(0f);
            writer.Write(0f); writer.Write(1f); writer.Write(0f);
            writer.Write((ushort)0);                           // attribute byte count
        }

        string path = Path.Combine(_dir, "solid.stl");
        File.WriteAllBytes(path, stream.ToArray());

        TwinMesh? mesh = ModelMeshLoader.Load(path);

        Assert.NotNull(mesh);
        Assert.Equal(1, mesh!.TriangleCount);
        Assert.Equal(1.0, mesh.Positions[3], 6);               // second vertex x
    }

    // ----- glTF --------------------------------------------------------------

    [Fact]
    public void Gltf_Minimal_Triangle_Parses()
    {
        string path = File_("tri.gltf", MinimalGltfJson());

        TwinMesh? mesh = ModelMeshLoader.Load(path);

        Assert.NotNull(mesh);
        Assert.Equal(9, mesh!.Positions.Count);                // 3 vertices * xyz
        Assert.Equal(1, mesh.TriangleCount);
        Assert.Equal(new[] { 0, 1, 2 }, mesh.Indices);
        Assert.Equal(2.0, mesh.Positions[3], 6);               // second vertex x
        Assert.Equal(3.0, mesh.Positions[7], 6);               // third vertex y
    }

    [Fact]
    public void Gltf_Corrupt_Document_Returns_Null_Instead_Of_Throwing()
    {
        string path = Path.Combine(_dir, "broken.glb");
        File.WriteAllBytes(path, new byte[] { 0x67, 0x6C, 0x54, 0x46, 1, 2, 3, 4 });

        Assert.Null(ModelMeshLoader.Load(path));
    }

    // ----- facade ------------------------------------------------------------

    [Fact]
    public void Facade_Rejects_Missing_Unknown_And_Empty_Inputs()
    {
        Assert.Null(ModelMeshLoader.Load(Path.Combine(_dir, "nope.obj")));
        Assert.Null(ModelMeshLoader.Load(File_("model.fbx", "whatever")));
        Assert.Null(ModelMeshLoader.Load(" "));
        Assert.Null(ModelMeshLoader.Load(""));
    }

    [Fact]
    public void Facade_Recognises_Supported_Extensions_Case_Insensitively()
    {
        Assert.True(ModelMeshLoader.IsSupported("shell.GLB"));
        Assert.True(ModelMeshLoader.IsSupported("pod.gltf"));
        Assert.True(ModelMeshLoader.IsSupported(@"C:\models\sp1.OBJ"));
        Assert.True(ModelMeshLoader.IsSupported("bracket.stl"));
        Assert.False(ModelMeshLoader.IsSupported("model.fbx"));
        Assert.False(ModelMeshLoader.IsSupported("model"));
    }

    // ----- normalization -----------------------------------------------------

    [Fact]
    public void Normalized_Centers_And_Scales_The_Largest_Dimension_To_The_Target()
    {
        // Authored as a 2-unit-wide quad sitting off origin: after Normalized(4)
        // it must be centered on the origin and 4 units wide.
        var mesh = new TwinMesh
        {
            Positions = new double[] { 1, 0, 0, 3, 0, 0, 3, 1, 0, 1, 1, 0 },
            Indices = new[] { 0, 1, 2, 0, 2, 3 },
            Normals = new double[] { 0, 0, 3, 0, 0, 3, 0, 0, 3, 0, 0, 3 },
        };

        TwinMesh normalized = mesh.Normalized(4.0);

        // extent 2 (x) vs 1 (y) => scale 2; center (2, 0.5, 0).
        Assert.Equal(-2.0, normalized.Positions[0], 9);         // x of (1,0,0)
        Assert.Equal(2.0, normalized.Positions[3], 9);          // x of (3,0,0)
        Assert.Equal(-1.0, normalized.Positions[1], 9);         // y of (1,0,0)

        // Normals stay unit length (directions are never translated or scaled).
        Assert.Equal(0.0, normalized.Normals![0], 9);
        Assert.Equal(1.0, normalized.Normals![2], 9);
    }

    [Fact]
    public void Normalized_Leaves_Degenerate_Meshes_Untouched()
    {
        var point = new TwinMesh
        {
            Positions = new double[] { 5, 5, 5 },
            Indices = Array.Empty<int>(),
        };

        TwinMesh result = point.Normalized(4.0);

        Assert.Equal(point.Positions, result.Positions);
    }

    // ----- helpers -----------------------------------------------------------

    /// <summary>Minimal valid glTF 2.0 document: one triangle, data-URI buffer.</summary>
    private static string MinimalGltfJson()
    {
        float[] positions = { 0f, 0f, 0f, 2f, 0f, 0f, 0f, 3f, 0f };
        ushort[] indices = { 0, 1, 2 };

        byte[] positionBytes = new byte[positions.Length * sizeof(float)];
        Buffer.BlockCopy(positions, 0, positionBytes, 0, positionBytes.Length);

        byte[] indexBytes = new byte[indices.Length * sizeof(ushort)];
        Buffer.BlockCopy(indices, 0, indexBytes, 0, indexBytes.Length);

        byte[] buffer = positionBytes.Concat(indexBytes).ToArray();
        string base64 = Convert.ToBase64String(buffer);

        return $$"""
            {
              "asset": { "version": "2.0" },
              "scene": 0,
              "scenes": [ { "nodes": [ 0 ] } ],
              "nodes": [ { "mesh": 0 } ],
              "meshes": [ { "primitives": [ { "attributes": { "POSITION": 0 }, "indices": 1 } ] } ],
              "buffers": [ { "uri": "data:application/octet-stream;base64,{{base64}}", "byteLength": 42 } ],
              "bufferViews": [
                { "buffer": 0, "byteOffset": 0, "byteLength": 36, "target": 34962 },
                { "buffer": 0, "byteOffset": 36, "byteLength": 6, "target": 34963 }
              ],
              "accessors": [
                { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3",
                  "min": [ 0, 0, 0 ], "max": [ 2, 3, 0 ] },
                { "bufferView": 1, "componentType": 5123, "count": 3, "type": "SCALAR" }
              ]
            }
            """;
    }
}
