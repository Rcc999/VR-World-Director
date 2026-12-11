using System;
using System.IO;
using System.Linq;
using GaussianSplatting.Runtime;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace VRDirector.Editor
{
    /// <summary>
    /// Builds Assets/Scenes/SplatViewer.unity: the same XR rig as the point cloud
    /// viewer, with a real Gaussian splat (GaussianSplatRenderer, Unity Gaussian
    /// Splatting package) instead of points.
    ///
    /// Select a GaussianSplatAsset (made with Tools > Gaussian Splats > Create
    /// GaussianSplatAsset from server/splat_for_unity.py's .ply) and run the menu.
    /// The splat keeps COLMAP coordinates; its Transform comes from the
    /// "&lt;name&gt;.transform.json" written next to that .ply, copied into Assets.
    ///
    /// Also applies the project settings the splat renderer needs on Android XR.
    /// </summary>
    public static class SplatSceneBuilder
    {
        const string ViewerScene = "Assets/Scenes/SplatViewer.unity";
        const string PackageRoot = "Packages/org.nesnausk.gaussian-splatting";

        [Serializable]
        class SplatTransform
        {
            public float[] position;
            public float[] rotation; // x, y, z, w
            public float[] scale;
        }

        const string PuffinSplats = "../../server/outputs/puffin_splats";
        const string PuffinAssets = "Assets/GaussianAssets/Puffin";

        /// <summary>
        /// One click for the Puffin worlds as Gaussians: every server/outputs/puffin_splats/&lt;Name&gt;.ply
        /// (from points_to_gaussians.py) → GaussianSplatAsset (Low quality, like the room) in
        /// Assets/GaussianAssets/Puffin → scene Scenes/Puffin/Puffin-&lt;Name&gt;.unity.
        /// </summary>
        [MenuItem("VR Director/Build Puffin Splat Worlds")]
        public static void BuildPuffinSplats() =>
            BuildSplatFolder(PuffinSplats, PuffinAssets, "server/splat_gaussians/points_to_gaussians.py", true, mediumQuality: false);

        const string ExternalSplats = "../../server/outputs/external_splats";
        const string ExternalAssets = "Assets/GaussianAssets/External";
        internal const string ExternalScenes = "Assets/Scenes/External";

        /// <summary>
        /// Ready-made splats (e.g. from Atlas): every server/outputs/external_splats/&lt;Name&gt;.ply
        /// (+ .transform.json, from server/splat_gaussians/external_splat.py) → GaussianSplatAsset
        /// (Medium quality: Norm11 scale, 47.5 dB PSNR) in Assets/GaussianAssets/External → scene
        /// Scenes/External/&lt;Name&gt;.unity, added to the build (Worlds menu) without touching the
        /// other worlds in it.
        /// </summary>
        [MenuItem("VR Director/Build External Splat Worlds")]
        public static void BuildExternalSplats() =>
            BuildSplatFolder(ExternalSplats, ExternalAssets, "server/splat_gaussians/external_splat.py", false, mediumQuality: true);

        static void BuildSplatFolder(string srcFolder, string assetFolder, string script, bool enableAllWorlds, bool mediumQuality)
        {
            var plys = Directory.Exists(srcFolder) ? Directory.GetFiles(srcFolder, "*.ply") : new string[0];
            if (plys.Length == 0)
            {
                EditorUtility.DisplayDialog("VR Director", $"No .ply in {Path.GetFullPath(srcFolder)}.\n\n" +
                    $"Run {script} first.", "OK");
                return;
            }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            Directory.CreateDirectory(assetFolder);
            foreach (string ply in plys.OrderBy(p => p))
            {
                string name = Path.GetFileNameWithoutExtension(ply);
                string json = Path.ChangeExtension(ply, ".transform.json");
                if (File.Exists(json)) File.Copy(json, $"{assetFolder}/{name}.transform.json", true);
                AssetDatabase.Refresh();
                var asset = mediumQuality
                    ? GaussianSplatting.Editor.GaussianSplatAssetCreator.CreateMediumQuality(Path.GetFullPath(ply), assetFolder)
                    : GaussianSplatting.Editor.GaussianSplatAssetCreator.CreateLowQuality(Path.GetFullPath(ply), assetFolder);
                if (asset == null) { Debug.LogError($"[VR Director] No asset made from {ply}"); continue; }
                Build(asset, enableAllWorlds);
            }
        }

        [MenuItem("VR Director/Build Gaussian Splat Viewer Scene")]
        public static void Build() => Build(Selection.activeObject as GaussianSplatAsset);

        static void Build(GaussianSplatAsset asset, bool enableAllWorlds = true)
        {
            if (asset == null)
            {
                EditorUtility.DisplayDialog("VR Director",
                    "Select a GaussianSplatAsset in the Project window first.\n\n" +
                    "Create one with Tools > Gaussian Splats > Create GaussianSplatAsset " +
                    "from the .ply written by server/splat_for_unity.py.", "OK");
                return;
            }
            var placement = FindTransform(asset);
            if (placement == null) return;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            ConfigureProject();

            string scenePath = ScenePathFor(asset);
            var scene = PointCloudSceneBuilder.OpenViewerTemplate();
            var go = new GameObject(asset.name + " (Gaussian Splat)");
            SceneManager.MoveGameObjectToScene(go, scene);
            go.transform.SetPositionAndRotation(
                new Vector3(placement.position[0], placement.position[1], placement.position[2]),
                new Quaternion(placement.rotation[0], placement.rotation[1], placement.rotation[2], placement.rotation[3]));
            go.transform.localScale = new Vector3(placement.scale[0], placement.scale[1], placement.scale[2]);

            var gs = go.AddComponent<GaussianSplatRenderer>();
            gs.m_Asset = asset;
            // Tuned for Samsung Galaxy XR (Adreno 740, 4K/eye): sharp upscaled splats, SH1 with LOD,
            // adaptive 2-pass sort, and moderate contribution culling to keep high fidelity + smooth FPS.
            gs.m_RenderScale = 0.7f;
            gs.m_SHOrder = 1;
            gs.m_SHLodEnabled = true;
            gs.m_ContributionCullThreshold = 0.06f;
            gs.m_QuadExtent = 2.2f;
            gs.m_AdaptiveSort = true;
            gs.m_SortPasses = 2;
            gs.m_ShaderSplats = Load<Shader>("Shaders/RenderGaussianSplats.shader");
            gs.m_ShaderComposite = Load<Shader>("Shaders/GaussianComposite.shader");
            gs.m_ShaderDebugPoints = Load<Shader>("Shaders/GaussianDebugRenderPoints.shader");
            gs.m_ShaderDebugBoxes = Load<Shader>("Shaders/GaussianDebugRenderBoxes.shader");
            gs.m_CSSplatUtilities = Load<ComputeShader>("Shaders/SplatUtilities.compute");
            CameraToolsBuilder.MarkAsScene(go);
            CameraToolsBuilder.BakeMiniatureBounds(scene);

            Directory.CreateDirectory(Path.GetDirectoryName(scenePath));
            EditorSceneManager.SaveScene(scene, scenePath);
            if (enableAllWorlds) PointCloudSceneBuilder.EnableWorldScenes(); // room first, then the Puffin worlds
            else AddToBuild(scenePath);
            Selection.activeGameObject = go;
            Debug.Log($"[VR Director] {scenePath} built with {AssetDatabase.GetAssetPath(asset)} " +
                      $"({asset.splatCount} splats).");
        }

        /// <summary>
        /// Assets under a "Puffin" folder (e.g. GaussianAssets/Puffin/Indoor) become the
        /// Puffin world Scenes/Puffin/Puffin-&lt;name&gt;.unity (replacing its point version,
        /// same scene name so its cameras and shots stay); anything else is the room.
        /// </summary>
        static string ScenePathFor(GaussianSplatAsset asset)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            if (path.Contains("/Puffin/")) return $"Assets/Scenes/Puffin/Puffin-{asset.name}.unity";
            if (path.Contains("/External/")) return $"{ExternalScenes}/{asset.name}.unity";
            return ViewerScene;
        }

        /// <summary>Enables one scene in the build, right after the worlds already enabled; the rest stays as it is.</summary>
        internal static void AddToBuild(string scenePath)
        {
            var scenes = EditorBuildSettings.scenes.Where(s => s.path != scenePath).ToList();
            int at = scenes.FindLastIndex(s => s.enabled) + 1;
            scenes.Insert(at, new EditorBuildSettingsScene(scenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
            AssetDatabase.SaveAssets(); // write ProjectSettings/EditorBuildSettings.asset now
            Debug.Log($"[VR Director] Added {scenePath} to the build (Worlds menu).");
        }

        static T Load<T>(string relativePath) where T : UnityEngine.Object
        {
            var obj = AssetDatabase.LoadAssetAtPath<T>($"{PackageRoot}/{relativePath}");
            if (obj == null) Debug.LogError($"[VR Director] Missing {PackageRoot}/{relativePath}");
            return obj;
        }

        /// <summary>"&lt;asset name&gt;.transform.json" anywhere under Assets.</summary>
        static SplatTransform FindTransform(GaussianSplatAsset asset)
        {
            string file = asset.name + ".transform.json";
            string path = Directory.GetFiles("Assets", file, SearchOption.AllDirectories).FirstOrDefault();
            if (path == null)
            {
                EditorUtility.DisplayDialog("VR Director", $"No {file} under Assets.\n\n" +
                    "Copy the .transform.json that server/splat_for_unity.py wrote next to the " +
                    ".ply into Assets (e.g. Assets/GaussianAssets).", "OK");
                return null;
            }
            var t = JsonUtility.FromJson<SplatTransform>(File.ReadAllText(path));
            if (t?.position?.Length != 3 || t.rotation?.Length != 4 || t.scale?.Length != 3)
            {
                EditorUtility.DisplayDialog("VR Director", $"{path} is not a valid transform file.", "OK");
                return null;
            }
            return t;
        }

        /// <summary>
        /// Settings the splat renderer needs: Vulkan only on Android (it uses compute
        /// shaders and wave intrinsics; no OpenGL ES), single-threaded rendering (reported
        /// fix for Android), URP intermediate texture "Always" (with HDR off, "Auto"
        /// renders splats upside down), and the GaussianSplatURPFeature on every
        /// URP renderer. MSAA must stay off (it already is in this project).
        /// </summary>
        static void ConfigureProject()
        {
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
            PlayerSettings.SetMobileMTRendering(NamedBuildTarget.Android, false);

            var featureType = typeof(GaussianSplatRenderer).Assembly
                .GetType("GaussianSplatting.Runtime.GaussianSplatURPFeature");
            foreach (string guid in AssetDatabase.FindAssets("t:UniversalRendererData", new[] { "Assets" }))
            {
                var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(AssetDatabase.GUIDToAssetPath(guid));
                data.intermediateTextureMode = IntermediateTextureMode.Always;
                if (featureType != null && !data.rendererFeatures.Any(f => f != null && f.GetType() == featureType))
                    AddRendererFeature(data, featureType);
                EditorUtility.SetDirty(data);
            }
            if (featureType == null)
                Debug.LogError("[VR Director] GaussianSplatURPFeature not found; add it to the URP renderers by hand.");
            AssetDatabase.SaveAssets();
        }

        /// <summary>Same steps as the renderer Inspector's "Add Renderer Feature" button.</summary>
        static void AddRendererFeature(ScriptableRendererData data, Type featureType)
        {
            var feature = (ScriptableRendererFeature)ScriptableObject.CreateInstance(featureType);
            feature.name = featureType.Name;
            AssetDatabase.AddObjectToAsset(feature, data);
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId);

            var so = new SerializedObject(data);
            var features = so.FindProperty("m_RendererFeatures");
            var map = so.FindProperty("m_RendererFeatureMap");
            features.arraySize++;
            features.GetArrayElementAtIndex(features.arraySize - 1).objectReferenceValue = feature;
            map.arraySize++;
            map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
            so.ApplyModifiedProperties();
            Debug.Log($"[VR Director] Added {featureType.Name} to {AssetDatabase.GetAssetPath(data)}");
        }
    }
}
