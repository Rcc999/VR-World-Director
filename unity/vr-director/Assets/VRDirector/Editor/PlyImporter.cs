using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRDirector.Editor
{
    /// <summary>
    /// Imports binary little-endian .ply point clouds (x, y, z + red, green, blue,
    /// optional per-point diameter `size` in meters) as a spatially chunked GameObject
    /// drawn by VRDirector/PointCloud (frustum-culled per XZ cell, UInt16 indices when
    /// small, and optional 1-triangle equal-area billboards that halve triangle count on
    /// standalone XR GPUs like Galaxy XR / Adreno 740).
    /// Coordinates are taken as-is: the Python side already writes Unity axes
    /// (y up, left-handed, meters).
    /// </summary>
    [ScriptedImporter(3, "ply")]
    public class PlyImporter : ScriptedImporter
    {
        [Tooltip("Randomly keep at most this many points (0 = keep all). 400k keeps Galaxy XR locked at 72 Hz.")]
        public int maxPoints = 400000;

        [Tooltip("Multiplier on per-point sizes (clouds from splat_to_points.py). Raise it if surfaces show gaps.")]
        public float sizeScale = 1f;

        [Tooltip("Point size per meter of distance from the capture camera (clouds without per-point sizes).")]
        public float sizePerMeter = 0.003f;

        [Tooltip("Capture camera position in the cloud's coordinates (photo position).")]
        public Vector3 captureOrigin = new Vector3(0f, 1.5f, 0f);

        [Tooltip("Split large clouds into an NxN XZ grid of child meshes so frustum culling skips points behind you (1 = single mesh).")]
        public int chunkGridSize = 8;

        [Tooltip("Use 1 equal-area triangle per point instead of a clean 2-triangle quad (disabled by default to avoid jagged triangular pixels).")]
        public bool useSingleTriangle = false;

        public override void OnImportAsset(AssetImportContext ctx)
        {
            ReadPly(ctx.assetPath, out var positions, out var colors, out var sizes);
            Subsample(ref positions, ref colors, ref sizes, maxPoints);

            ctx.DependsOnSourceAsset(ShaderPath);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
            if (shader == null)
            {
                ctx.LogImportError($"Point cloud shader not found at {ShaderPath}");
                return;
            }

            string baseName = Path.GetFileNameWithoutExtension(ctx.assetPath);
            var material = new Material(shader) { name = baseName + " (Point Cloud)" };
            material.SetFloat("_SizeScale", sizeScale);
            material.SetFloat("_SizePerMeter", sizePerMeter);
            material.SetVector("_CaptureOrigin", captureOrigin);

            var go = new GameObject(baseName);
            ctx.AddObjectToAsset("root", go);
            ctx.AddObjectToAsset("material", material);

            int grid = positions.Length > 16000 ? Mathf.Clamp(chunkGridSize, 1, 16) : 1;
            if (grid <= 1)
            {
                var mesh = BuildPointMesh(positions, colors, sizes, useSingleTriangle);
                mesh.name = baseName;
                AttachChunk(go, mesh, material);
                ctx.AddObjectToAsset("mesh", mesh);
            }
            else
            {
                BuildSpatialChunks(ctx, go, baseName, positions, colors, sizes, material, grid, useSingleTriangle);
            }

            ctx.SetMainObject(go);
        }

        const string ShaderPath = "Assets/VRDirector/Shaders/PointCloud.shader";

        static void AttachChunk(GameObject target, Mesh mesh, Material material)
        {
            target.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = target.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        static void BuildSpatialChunks(AssetImportContext ctx, GameObject root, string baseName,
                                       Vector3[] positions, Color32[] colors, float[] sizes,
                                       Material material, int grid, bool singleTri)
        {
            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            for (int i = 0; i < positions.Length; i++)
            {
                float x = positions[i].x, z = positions[i].z;
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
            }
            float spanX = Mathf.Max(maxX - minX, 1e-4f);
            float spanZ = Mathf.Max(maxZ - minZ, 1e-4f);
            int cellCount = grid * grid;
            var buckets = new List<int>[cellCount];
            for (int i = 0; i < positions.Length; i++)
            {
                int cx = Mathf.Clamp((int)((positions[i].x - minX) / spanX * grid), 0, grid - 1);
                int cz = Mathf.Clamp((int)((positions[i].z - minZ) / spanZ * grid), 0, grid - 1);
                int id = cz * grid + cx;
                (buckets[id] ??= new List<int>()).Add(i);
            }

            for (int id = 0; id < cellCount; id++)
            {
                var list = buckets[id];
                if (list == null || list.Count == 0) continue;
                int n = list.Count;
                var cp = new Vector3[n];
                var cc = new Color32[n];
                var cs = new float[n];
                for (int i = 0; i < n; i++)
                {
                    int src = list[i];
                    cp[i] = positions[src];
                    cc[i] = colors[src];
                    cs[i] = sizes[src];
                }
                int cx = id % grid, cz = id / grid;
                string chunkName = $"{baseName}_c{cx}_{cz}";
                var mesh = BuildPointMesh(cp, cc, cs, singleTri);
                mesh.name = chunkName;
                var child = new GameObject(chunkName);
                child.transform.SetParent(root.transform, false);
                AttachChunk(child, mesh, material);
                ctx.AddObjectToAsset($"mesh_{cx}_{cz}", mesh);
            }
        }

        // Equal-area equilateral triangle matching a 2x2 square (area = 4 in halfSize^2 units):
        // circumradius R = sqrt(16 / (3*sqrt(3))) ≈ 1.7548 -> (0, 1.755), (-1.520, -0.877), (1.520, -0.877).
        static readonly Vector2[] TriOffsets =
        {
            new(0f, 1.7548f), new(-1.5197f, -0.8774f), new(1.5197f, -0.8774f)
        };
        static readonly Vector2[] QuadOffsets =
        {
            new(-1f, -1f), new(1f, -1f), new(1f, 1f), new(-1f, 1f)
        };

        static Mesh BuildPointMesh(Vector3[] positions, Color32[] colors, float[] sizes, bool singleTri)
        {
            int n = positions.Length;
            int vertsPerPoint = singleTri ? 3 : 4;
            int idxPerPoint = singleTri ? 3 : 6;
            var offsets = singleTri ? TriOffsets : QuadOffsets;

            int vCount = n * vertsPerPoint;
            var vertices = new Vector3[vCount];
            var vertexColors = new Color32[vCount];
            var corners = new Vector3[vCount]; // xy = corner, z = diameter (0 = shader default)
            var indices = new int[n * idxPerPoint];

            for (int i = 0; i < n; i++)
            {
                int v = i * vertsPerPoint;
                Vector3 pos = positions[i];
                Color32 col = colors[i];
                float sz = sizes[i];
                for (int k = 0; k < vertsPerPoint; k++)
                {
                    vertices[v + k] = pos;
                    vertexColors[v + k] = col;
                    corners[v + k] = new Vector3(offsets[k].x, offsets[k].y, sz);
                }
                int t = i * idxPerPoint;
                if (singleTri)
                {
                    indices[t] = v; indices[t + 1] = v + 1; indices[t + 2] = v + 2;
                }
                else
                {
                    indices[t] = v; indices[t + 1] = v + 1; indices[t + 2] = v + 2;
                    indices[t + 3] = v; indices[t + 4] = v + 2; indices[t + 5] = v + 3;
                }
            }

            var mesh = new Mesh { indexFormat = vCount <= 65535 ? IndexFormat.UInt16 : IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetColors(vertexColors);
            mesh.SetUVs(0, corners);
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, calculateBounds: false);
            var bounds = new Bounds(positions.Length > 0 ? positions[0] : Vector3.zero, Vector3.zero);
            for (int i = 0; i < positions.Length; i++) bounds.Encapsulate(positions[i]);
            bounds.Expand(0.15f); // room for the billboards' extent
            mesh.bounds = bounds;
            mesh.UploadMeshData(markNoLongerReadable: true);
            return mesh;
        }

        static void Subsample(ref Vector3[] positions, ref Color32[] colors, ref float[] sizes, int max)
        {
            if (max <= 0 || positions.Length <= max) return;
            var rng = new System.Random(0);
            var order = new int[positions.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            for (int i = 0; i < max; i++) // partial Fisher-Yates
            {
                int j = rng.Next(i, order.Length);
                (order[i], order[j]) = (order[j], order[i]);
            }
            var p = new Vector3[max];
            var c = new Color32[max];
            var s = new float[max];
            for (int i = 0; i < max; i++)
            {
                p[i] = positions[order[i]]; c[i] = colors[order[i]]; s[i] = sizes[order[i]];
            }
            positions = p;
            colors = c;
            sizes = s;
        }

        // --- PLY parsing -------------------------------------------------------

        struct Property { public string name; public string type; public int offset; }

        static int TypeSize(string type) => type switch
        {
            "char" or "int8" or "uchar" or "uint8" => 1,
            "short" or "int16" or "ushort" or "uint16" => 2,
            "int" or "int32" or "uint" or "uint32" or "float" or "float32" => 4,
            "double" or "float64" => 8,
            _ => throw new FormatException($"unsupported PLY property type '{type}'"),
        };

        static double ReadValue(byte[] data, int at, string type) => type switch
        {
            "float" or "float32" => BitConverter.ToSingle(data, at),
            "double" or "float64" => BitConverter.ToDouble(data, at),
            "uchar" or "uint8" => data[at],
            "char" or "int8" => (sbyte)data[at],
            "short" or "int16" => BitConverter.ToInt16(data, at),
            "ushort" or "uint16" => BitConverter.ToUInt16(data, at),
            "int" or "int32" => BitConverter.ToInt32(data, at),
            "uint" or "uint32" => BitConverter.ToUInt32(data, at),
            _ => throw new FormatException(type),
        };

        static void ReadPly(string path, out Vector3[] positions, out Color32[] colors, out float[] sizes)
        {
            byte[] data = File.ReadAllBytes(path);

            // Header: ASCII lines up to "end_header". The vertex element must come
            // first, so its records start right after the header.
            int headerEnd = 0, vertexCount = -1, stride = 0;
            string element = null;
            var props = new List<Property>();
            while (true)
            {
                int eol = Array.IndexOf(data, (byte)'\n', headerEnd);
                if (eol < 0) throw new FormatException("PLY header has no end_header");
                var parts = Encoding.ASCII.GetString(data, headerEnd, eol - headerEnd)
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries);
                headerEnd = eol + 1;
                if (parts.Length == 0) continue;
                if (parts[0] == "end_header") break;
                if (parts[0] == "format" && parts[1] != "binary_little_endian")
                    throw new FormatException($"only binary_little_endian PLY is supported, got {parts[1]}");
                if (parts[0] == "element")
                {
                    element = parts[1];
                    if (element == "vertex") vertexCount = int.Parse(parts[2]);
                    else if (vertexCount < 0) throw new FormatException("vertex must be the first PLY element");
                }
                else if (parts[0] == "property" && element == "vertex")
                {
                    if (parts[1] == "list") throw new FormatException("list properties on vertices are not supported");
                    props.Add(new Property { name = parts[2], type = parts[1], offset = stride });
                    stride += TypeSize(parts[1]);
                }
            }
            if (vertexCount < 0) throw new FormatException("PLY has no vertex element");

            Property Find(string name)
            {
                int i = props.FindIndex(p => p.name == name);
                if (i < 0) throw new FormatException($"PLY has no vertex property '{name}'");
                return props[i];
            }
            var px = Find("x"); var py = Find("y"); var pz = Find("z");
            bool hasColor = props.Exists(p => p.name == "red");
            var pr = hasColor ? Find("red") : default;
            var pg = hasColor ? Find("green") : default;
            var pb = hasColor ? Find("blue") : default;
            bool hasSize = props.Exists(p => p.name == "size");
            var ps = hasSize ? Find("size") : default;

            if (headerEnd + (long)vertexCount * stride > data.Length)
                throw new FormatException("PLY file is shorter than its header says");

            positions = new Vector3[vertexCount];
            colors = new Color32[vertexCount];
            sizes = new float[vertexCount];
            for (int i = 0; i < vertexCount; i++)
            {
                int b = headerEnd + i * stride;
                positions[i] = new Vector3(
                    (float)ReadValue(data, b + px.offset, px.type),
                    (float)ReadValue(data, b + py.offset, py.type),
                    (float)ReadValue(data, b + pz.offset, pz.type));
                colors[i] = hasColor
                    ? new Color32(
                        (byte)ReadValue(data, b + pr.offset, pr.type),
                        (byte)ReadValue(data, b + pg.offset, pg.type),
                        (byte)ReadValue(data, b + pb.offset, pb.type), 255)
                    : new Color32(255, 255, 255, 255);
                if (hasSize) sizes[i] = (float)ReadValue(data, b + ps.offset, ps.type);
            }
        }
    }
}
