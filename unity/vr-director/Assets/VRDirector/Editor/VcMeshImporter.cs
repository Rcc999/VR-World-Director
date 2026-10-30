using System;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRDirector.Editor
{
    /// <summary>
    /// Imports .vcmesh files (server/puffin_fusion/points_to_mesh.py: a Poisson surface
    /// with per-vertex sRGB colors) as a GameObject drawn by VRDirector/VertexColorUnlit.
    /// Format: "VCM1", int vertex count, int triangle count, float32 xyz per vertex,
    /// uint8 rgb per vertex, int32 x3 per triangle. Coordinates are Unity's (y up, meters).
    /// </summary>
    [ScriptedImporter(1, "vcmesh")]
    public class VcMeshImporter : ScriptedImporter
    {
        const string ShaderPath = "Assets/VRDirector/Shaders/VertexColorUnlit.shader";

        public override void OnImportAsset(AssetImportContext ctx)
        {
            byte[] d = File.ReadAllBytes(ctx.assetPath);
            if (d.Length < 12 || d[0] != 'V' || d[1] != 'C' || d[2] != 'M' || d[3] != '1')
            {
                ctx.LogImportError("not a VCM1 file");
                return;
            }
            int nv = BitConverter.ToInt32(d, 4), nt = BitConverter.ToInt32(d, 8);
            int at = 12;
            var verts = new Vector3[nv];
            for (int i = 0; i < nv; i++, at += 12)
                verts[i] = new Vector3(BitConverter.ToSingle(d, at), BitConverter.ToSingle(d, at + 4), BitConverter.ToSingle(d, at + 8));
            var cols = new Color32[nv];
            for (int i = 0; i < nv; i++, at += 3)
                cols[i] = new Color32(d[at], d[at + 1], d[at + 2], 255);
            var tris = new int[nt * 3];
            Buffer.BlockCopy(d, at, tris, 0, nt * 12);

            var mesh = new Mesh { name = Path.GetFileNameWithoutExtension(ctx.assetPath), indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(verts);
            mesh.SetColors(cols);
            mesh.SetTriangles(tris, 0, true);

            ctx.DependsOnSourceAsset(ShaderPath);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
            if (shader == null) { ctx.LogImportError($"shader not found at {ShaderPath}"); return; }
            var material = new Material(shader) { name = mesh.name + " (Vertex Color)" };

            var go = new GameObject(mesh.name);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;

            ctx.AddObjectToAsset("root", go);
            ctx.AddObjectToAsset("mesh", mesh);
            ctx.AddObjectToAsset("material", material);
            ctx.SetMainObject(go);
        }
    }
}
