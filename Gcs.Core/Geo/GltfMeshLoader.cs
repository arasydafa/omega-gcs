using System.Numerics;
using SharpGLTF.Schema2;

namespace Gcs.Core.Geo;

/// <summary>
/// glTF 2.0 / GLB reader built on SharpGLTF (official NuGet, fully managed - no
/// native dependencies, so it works in this net10.0 core and stays unit-testable).
/// Every mesh instance is baked through its node's world transform so a model
/// exported as a hierarchy of nodes renders as authored. Primitives that are not
/// triangle lists, and any malformed file, degrade to "no mesh" instead of throwing:
/// the twin then falls back to its procedural meshes.
/// </summary>
public static class GltfMeshLoader
{
    /// <summary>Reads a .glb or .gltf document; null when it yields no usable triangles.</summary>
    public static TwinMesh? Load(string path)
    {
        try
        {
            ModelRoot model = ModelRoot.Load(path);

            var positions = new List<double>();
            var indices = new List<int>();
            var normals = new List<double>();
            bool allHaveNormals = true;

            foreach (Node node in model.LogicalNodes)
            {
                if (node.Mesh is not { } mesh)
                    continue;

                Matrix4x4 world = node.WorldMatrix;

                foreach (MeshPrimitive primitive in mesh.Primitives)
                {
                    if (primitive.DrawPrimitiveType != PrimitiveType.TRIANGLES)
                        continue;

                    // GetVertexAccessor returns null when the attribute is absent.
                    var positionAccessor = primitive.GetVertexAccessor("POSITION");
                    if (positionAccessor is null)
                        continue;

                    IReadOnlyList<Vector3> sourcePositions = positionAccessor.AsVector3Array();
                    IReadOnlyList<Vector3>? sourceNormals = primitive
                        .GetVertexAccessor("NORMAL")
                        ?.AsVector3Array();

                    if (sourceNormals is null || sourceNormals.Count != sourcePositions.Count)
                        allHaveNormals = false;

                    int vertexBase = positions.Count / 3;

                    foreach (Vector3 p in sourcePositions)
                    {
                        Vector3 transformed = Vector3.Transform(p, world);
                        positions.Add(transformed.X);
                        positions.Add(transformed.Y);
                        positions.Add(transformed.Z);
                    }

                    if (sourceNormals is not null)
                    {
                        foreach (Vector3 n in sourceNormals)
                        {
                            Vector3 direction = Vector3.TransformNormal(n, world);
                            direction = Vector3.Normalize(direction);
                            normals.Add(direction.X);
                            normals.Add(direction.Y);
                            normals.Add(direction.Z);
                        }
                    }

                    // GetIndices is null for indexless primitives (sequential vertex run).
                    IList<uint>? triangleIndices = primitive.GetIndices();
                    if (triangleIndices is null)
                    {
                        for (int i = 0; i < sourcePositions.Count; i++)
                            indices.Add(vertexBase + i);
                    }
                    else
                    {
                        foreach (uint index in triangleIndices)
                            indices.Add(vertexBase + (int)index);
                    }
                }
            }

            if (indices.Count < 3)
                return null;

            return new TwinMesh
            {
                Positions = positions,
                Indices = indices,
                Normals = allHaveNormals ? normals : null,
            };
        }
        catch (Exception)
        {
            // A corrupt or unsupported document must not take the twin down:
            // the caller treats null as "use the procedural mesh".
            return null;
        }
    }
}
