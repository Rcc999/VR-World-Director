using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using GaussianSplatting.Editor;
using GaussianSplatting.Runtime;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VRDirector.Editor
{
    /// <summary>
    /// One-click builder for the clean 4-world demo folder layout under <c>Assets/Scenes/</c>:
    ///   - Apartment/       (Apartment_3DGS, Apartment_PointCloud)
    ///   - Bedroom/         (Bedroom_3DGS, Bedroom_PointCloud)
    ///   - OzamaFortress/   (OzamaFortress_3DGS, OzamaFortress_PointCloud)
    ///   - PuffinRuin/      (PuffinRuin_PoissonTex + Physics, PuffinRuin_PointCloud + Physics)
    ///
    /// Applies smooth Galaxy XR 72 Hz 3DGS/PointCloud settings, bakes walkable XZ scene
    /// bounds onto VRLocomotion so users cannot leave the scene into black void, attaches
    /// natural Sky-to-Ground backdrops, aligns PuffinRuin ground levels, and syncs
    /// EditorBuildSettings to ONLY these 8 scenes.
    /// </summary>
    public static class DemoWorldsBuilder
    {
        struct WorldSpec
        {
            public string world, plyName, cloudName;
            public Vector2 minXZ, maxXZ;
            public bool outdoor;
            public Color sky, horizon, ground, splatBg;
        }

        static readonly WorldSpec[] ExternalWorlds =
        {
            new()
            {
                world = "Apartment", plyName = "Atlas", cloudName = "AtlasPoints",
                minXZ = new(-2.4f, -0.6f), maxXZ = new(3.6f, 3.6f),
                outdoor = false,
                sky = new(0.14f, 0.15f, 0.18f, 1f),
                horizon = new(0.18f, 0.17f, 0.16f, 1f),
                ground = new(0.13f, 0.12f, 0.11f, 1f),
                splatBg = new(0.14f, 0.14f, 0.15f, 1f),
            },
            new()
            {
                world = "Bedroom", plyName = "Bedroom", cloudName = "BedroomPoints",
                minXZ = new(-1.8f, -1.2f), maxXZ = new(3.9f, 6.0f),
                outdoor = false,
                sky = new(0.10f, 0.12f, 0.17f, 1f),
                horizon = new(0.16f, 0.14f, 0.13f, 1f),
                ground = new(0.12f, 0.10f, 0.09f, 1f),
                splatBg = new(0.11f, 0.12f, 0.15f, 1f),
            },
            new()
            {
                world = "OzamaFortress", plyName = "OzamaFortress", cloudName = "OzamaFortressPoints",
                minXZ = new(-10.0f, -13.0f), maxXZ = new(16.0f, 14.0f),
                outdoor = true,
                sky = new(0.30f, 0.56f, 0.85f, 1f),
                horizon = new(0.76f, 0.85f, 0.93f, 1f),
                ground = new(0.42f, 0.39f, 0.33f, 1f),
                splatBg = new(0.54f, 0.73f, 0.90f, 1f),
            },
        };

        static readonly string[] OrderedDemoScenes =
        {
            "Assets/Scenes/Apartment/Apartment_3DGS.unity",
            "Assets/Scenes/Apartment/Apartment_PointCloud.unity",
            "Assets/Scenes/Bedroom/Bedroom_3DGS.unity",
            "Assets/Scenes/Bedroom/Bedroom_PointCloud.unity",
            "Assets/Scenes/OzamaFortress/OzamaFortress_3DGS.unity",
            "Assets/Scenes/OzamaFortress/OzamaFortress_PointCloud.unity",
            "Assets/Scenes/PuffinRuin/PuffinRuin_PoissonTex.unity",
            "Assets/Scenes/PuffinRuin/PuffinRuin_PointCloud.unity",
        };

        [MenuItem("VR Director/Build Demo World Folders (4 Worlds)")]
        public static void BuildAllDemoWorlds()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            string srcSplats = Path.GetFullPath("../../server/outputs/external_splats");
            const string extAssets = "Assets/GaussianAssets/External";
            Directory.CreateDirectory(extAssets);

            // 1. Rebuild Apartment, Bedroom, and OzamaFortress (smooth 380k 3DGS + clean 400k quad PointCloud).
            foreach (var spec in ExternalWorlds)
            {
                string ply = Path.Combine(srcSplats, spec.plyName + ".ply");
                string json = Path.Combine(srcSplats, spec.plyName + ".transform.json");
                if (File.Exists(ply) && File.Exists(json))
                {
                    File.Copy(json, $"{extAssets}/{spec.plyName}.transform.json", true);
                    AssetDatabase.Refresh();
                    var asset = GaussianSplatAssetCreator.CreateMediumQuality(ply, extAssets);
                    if (asset != null)
                        BuildSplatSceneAt(asset, $"{extAssets}/{spec.plyName}.transform.json",
                                          $"Assets/Scenes/{spec.world}/{spec.world}_3DGS.unity", spec);
                }
                else
                {
                    Debug.LogWarning($"[VR Director] Skipping {spec.world}_3DGS: missing {ply}");
                }

                string cloudPath = $"Assets/PointClouds/External/{spec.cloudName}.ply";
                if (File.Exists(cloudPath))
                {
                    ConfigureCloudImporter(cloudPath, maxPts: 400000);
                    BuildPointCloudScene(cloudPath, $"Assets/Scenes/{spec.world}/{spec.world}_PointCloud.unity", spec);
                }
                else
                {
                    Debug.LogWarning($"[VR Director] Skipping {spec.world}_PointCloud: missing {cloudPath}");
                }
            }

            // 2. Polish PuffinRuin_PoissonTex and PuffinRuin_PointCloud:
            //    spawn inside the world on solid grass + terrain heightmap + sky/meadow backdrop + XZ bounds!
            PolishPuffinRuinScene("Assets/Scenes/PuffinRuin/PuffinRuin_PoissonTex.unity", PuffinRuinSpec);
            PolishPuffinRuinScene("Assets/Scenes/PuffinRuin/PuffinRuin_PointCloud.unity", PuffinRuinSpec);

            // 3. Sync EditorBuildSettings to ONLY the 8 clean demo scenes.
            SyncBuildSettings();
            Debug.Log("[VR Director] All 4 demo worlds (8 scenes) built with smooth budgets, sky backdrops, and play bounds!");
        }

        static readonly WorldSpec PuffinRuinSpec = new()
        {
            world = "PuffinRuin",
            // Solid grass lawn + left/right hills in front of the ruins (excludes the empty z < 7.5 m void behind seed camera).
            minXZ = new(-7.5f, 7.5f), maxXZ = new(6.5f, 15.5f),
            outdoor = true,
            sky = new(0.32f, 0.56f, 0.83f, 1f),
            horizon = new(0.77f, 0.86f, 0.93f, 1f),
            ground = new(0.31f, 0.39f, 0.24f, 1f),
            splatBg = new(0.55f, 0.74f, 0.90f, 1f),
        };

        static readonly string[] LegacyToolRoots =
        {
            "Camera Path Tool", "Camera Menu (left palm)", "Help Panel",
            "Shots Panel", "Rename Keyboard", "Worlds Panel", "World Panel"
        };

        /// <summary>
        /// One-click fast upgrade across ALL 8 demo scenes: refreshes all VR Director tools
        /// (Jump, Fall, Precise, Miniature, PathMenu, HelpPanel, ShotsPanel, WorldsPanel,
        /// WorldStatePanel), applies smooth Galaxy XR 3DGS settings, playable XZ bounds,
        /// sky/ground backdrops, Puffin ground alignment, and syncs EditorBuildSettings.
        /// </summary>
        [MenuItem("VR Director/Upgrade All Scenes (Recommended)", priority = 1)]
        public static void UpgradeAllDemoScenes()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            string previousScene = SceneManager.GetActiveScene().path;
            int upgraded = 0;

            foreach (string scenePath in OrderedDemoScenes)
            {
                if (!File.Exists(scenePath))
                {
                    Debug.LogWarning($"[VR Director] Scene missing, skipping: {scenePath}");
                    continue;
                }

                bool isPuffin = scenePath.Contains("/PuffinRuin/");
                if (isPuffin)
                {
                    PolishPuffinRuinScene(scenePath, PuffinRuinSpec, forceRefreshTools: true);
                    upgraded++;
                    continue;
                }

                var spec = ExternalWorlds.FirstOrDefault(w => scenePath.Contains($"/{w.world}/"));
                bool isSplat = scenePath.EndsWith("_3DGS.unity");
                var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
                if (origin != null)
                {
                    RefreshSceneTools(scene, origin);
                    foreach (var gs in Object.FindObjectsByType<GaussianSplatRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                        ApplyGalaxyXRSplatDefaults(gs);
                    ApplyBoundsAndBackdrop(scene, spec, useDome: !isSplat);
                }

                EditorSceneManager.SaveScene(scene, scenePath);
                upgraded++;
                Debug.Log($"[VR Director] Upgraded {scenePath}");
            }

            SyncBuildSettings();

            if (!Application.isBatchMode && !string.IsNullOrEmpty(previousScene) && File.Exists(previousScene))
                EditorSceneManager.OpenScene(previousScene, OpenSceneMode.Single);

            Debug.Log($"[VR Director] Done! Upgraded all {upgraded} demo scenes (tools, Jump/Fall, Precise, bounds, backdrop, build settings).");
        }

        static void RefreshSceneTools(Scene scene, XROrigin origin)
        {
            foreach (var root in scene.GetRootGameObjects())
                if (LegacyToolRoots.Contains(root.name))
                    Object.DestroyImmediate(root);

            CameraToolsBuilder.Add(scene, origin);
            var world = Object.FindFirstObjectByType<WorldState>(FindObjectsInactive.Include);
            if (world != null) CameraToolsBuilder.AddWorldMenu(scene, origin, world);
            CameraToolsBuilder.BakeMiniatureBounds(scene);
        }

        static void ApplyGalaxyXRSplatDefaults(GaussianSplatRenderer gs)
        {
            if (gs == null) return;
            gs.m_RenderScale = 0.65f;
            gs.m_SHOrder = 0;
            gs.m_SHLodEnabled = true;
            gs.m_ContributionCullThreshold = 0.05f;
            gs.m_QuadExtent = 2.3f;
            gs.m_AdaptiveSort = true;
            gs.m_SortPasses = 2;
        }

        [MenuItem("VR Director/Sync Demo Build Settings Only")]
        public static void SyncBuildSettings()
        {
            var enabled = OrderedDemoScenes.Where(File.Exists)
                .Select(p => new EditorBuildSettingsScene(p, true))
                .ToArray();
            EditorBuildSettings.scenes = enabled;
            AssetDatabase.SaveAssets();
            Debug.Log($"[VR Director] Enabled {enabled.Length} demo scenes in EditorBuildSettings:\n  " +
                      string.Join("\n  ", enabled.Select(s => s.path)));
        }

        static void ConfigureCloudImporter(string assetPath, int maxPts)
        {
            if (!File.Exists(assetPath)) return;
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(assetPath) as PlyImporter;
            if (importer == null) return;
            importer.maxPoints = maxPts;
            importer.useSingleTriangle = false; // crisp quads, no triangular pixel artifacts
            importer.SaveAndReimport();
        }

        static void ApplyBoundsAndBackdrop(Scene scene, WorldSpec spec, bool useDome)
        {
            var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
            if (origin != null)
            {
                var loco = origin.GetComponent<VRLocomotion>();
                if (loco != null)
                {
                    loco.leftDragGain = 2.1f;
                    loco.verticalDragGain = 1.3f;
                    loco.clampToPlayBounds = false;
                    loco.playBoundsMinXZ = spec.minXZ;
                    loco.playBoundsMaxXZ = spec.maxXZ;
                    if (spec.world != "PuffinRuin")
                        loco.useTerrainHeightmap = false;
                }
                if (origin.Camera != null)
                {
                    origin.Camera.clearFlags = CameraClearFlags.SolidColor;
                    origin.Camera.backgroundColor = useDome ? spec.horizon : spec.splatBg;
                }
            }

            var existing = Object.FindFirstObjectByType<SceneBackdrop>(FindObjectsInactive.Include);
            var backdrop = existing;
            if (backdrop == null)
            {
                var go = new GameObject("Scene Backdrop");
                SceneManager.MoveGameObjectToScene(go, scene);
                backdrop = go.AddComponent<SceneBackdrop>();
            }
            backdrop.skyColor = spec.sky;
            backdrop.horizonColor = spec.horizon;
            backdrop.groundColor = spec.ground;
            backdrop.splatClearColor = spec.splatBg;
            backdrop.useDome = useDome;
        }

        static void PolishPuffinRuinScene(string scenePath, WorldSpec spec, bool forceRefreshTools = false)
        {
            if (!File.Exists(scenePath)) return;
            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);

            // Upgrade older Puffin scenes (e.g. RuinPoissonTex built before Jump / PreciseView existed)
            // so Jump, Fall, Miniature, and Precise camera sliders are all wired while preserving WorldState.
            var existingTool = Object.FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
            var existingJump = Object.FindFirstObjectByType<VRJumpTool>(FindObjectsInactive.Include);
            if (origin != null && (forceRefreshTools || existingJump == null || existingTool == null || existingTool.preciseToggleButtonPrefab == null))
            {
                RefreshSceneTools(scene, origin);
                Debug.Log($"[VR Director] Upgraded tools (Jump/Fall/Miniature/PreciseView) in {scenePath}.");
            }

            // Re-import any point cloud asset used in PuffinRuin_PointCloud with clean quad billboards.
            foreach (var mf in Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (mf == null || mf.sharedMesh == null) continue;
                string ap = AssetDatabase.GetAssetPath(mf.sharedMesh);
                if (!string.IsNullOrEmpty(ap) && ap.EndsWith(".ply"))
                    ConfigureCloudImporter(ap, maxPts: 400000);
            }

            if (origin != null)
            {
                const int gx = 24, gz = 16;
                var cells = new List<float>[gx * gz];
                for (int i = 0; i < cells.Length; i++) cells[i] = new List<float>();

                foreach (var mf in Object.FindObjectsByType<MeshFilter>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                {
                    if (mf == null || mf.sharedMesh == null) continue;
                    if (mf.gameObject.layer != SceneLayers.Scene && mf.gameObject.layer != 0) continue;
                    if (mf.GetComponentInParent<XROrigin>() != null) continue;
                    if (mf.name.IndexOf("dome", System.StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    var verts = mf.sharedMesh.vertices;
                    var l2w = mf.transform.localToWorldMatrix;
                    int step = Mathf.Max(1, verts.Length / 15000);
                    for (int i = 0; i < verts.Length; i += step)
                    {
                        Vector3 w = l2w.MultiplyPoint3x4(verts[i]);
                        if (w.x < spec.minXZ.x || w.x > spec.maxXZ.x || w.z < spec.minXZ.y || w.z > spec.maxXZ.y) continue;
                        if (w.y < -1.5f || w.y > 1.8f) continue;
                        int cx = Mathf.Clamp(Mathf.FloorToInt(Mathf.InverseLerp(spec.minXZ.x, spec.maxXZ.x, w.x) * gx), 0, gx - 1);
                        int cz = Mathf.Clamp(Mathf.FloorToInt(Mathf.InverseLerp(spec.minXZ.y, spec.maxXZ.y, w.z) * gz), 0, gz - 1);
                        cells[cz * gx + cx].Add(w.y);
                    }
                }

                // Compute ground height (15th percentile per cell) and fill any sparse cells from neighbors.
                var heights = new float[gx * gz];
                var valid = new bool[gx * gz];
                float sumValid = 0f;
                int countValid = 0;
                for (int i = 0; i < heights.Length; i++)
                {
                    if (cells[i].Count >= 6)
                    {
                        cells[i].Sort();
                        heights[i] = cells[i][Mathf.Clamp(Mathf.FloorToInt(cells[i].Count * 0.15f), 0, cells[i].Count - 1)];
                        valid[i] = true;
                        sumValid += heights[i];
                        countValid++;
                    }
                }

                float fallbackY = countValid > 0 ? sumValid / countValid : -0.55f;
                for (int i = 0; i < heights.Length; i++)
                {
                    if (valid[i]) continue;
                    int ix = i % gx, iz = i / gx;
                    float bestD = float.MaxValue, bestH = fallbackY;
                    for (int j = 0; j < heights.Length; j++)
                    {
                        if (!valid[j]) continue;
                        int dx = (j % gx) - ix, dz = (j / gx) - iz;
                        float d = dx * dx + dz * dz;
                        if (d < bestD) { bestD = d; bestH = heights[j]; }
                    }
                    heights[i] = bestH;
                }

                // Two light smoothing passes so walking up the hillside feels continuous with no jarring steps.
                for (int pass = 0; pass < 2; pass++)
                {
                    var next = new float[heights.Length];
                    for (int iz = 0; iz < gz; iz++)
                    for (int ix = 0; ix < gx; ix++)
                    {
                        float s = 0f, wSum = 0f;
                        for (int dz = -1; dz <= 1; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = Mathf.Clamp(ix + dx, 0, gx - 1);
                            int nz = Mathf.Clamp(iz + dz, 0, gz - 1);
                            float wt = (dx == 0 && dz == 0) ? 4f : (dx == 0 || dz == 0 ? 2f : 1f);
                            s += heights[nz * gx + nx] * wt;
                            wSum += wt;
                        }
                        next[iz * gx + ix] = s / wSum;
                    }
                    heights = next;
                }

                var loco = origin.GetComponent<VRLocomotion>();
                if (loco != null)
                {
                    loco.useTerrainHeightmap = true;
                    loco.terrainMinXZ = spec.minXZ;
                    loco.terrainMaxXZ = spec.maxXZ;
                    loco.terrainGridX = gx;
                    loco.terrainGridZ = gz;
                    loco.terrainHeights = heights;
                }

                // Spawn inside the world on the solid flat grass lawn looking directly at the stone ruins.
                const float spawnX = 0f, spawnZ = 9.2f;
                float spawnY = loco != null ? loco.SampleGroundY(spawnX, spawnZ) : fallbackY;
                origin.transform.SetPositionAndRotation(new Vector3(spawnX, spawnY, spawnZ), Quaternion.identity);
                Debug.Log($"[VR Director] Spawned {scenePath} inside ruins at ({spawnX:F1}, {spawnY:+0.00;-0.00}, {spawnZ:F1}) with {gx}x{gz} hillside heightmap.");
            }

            ApplyBoundsAndBackdrop(scene, spec, useDome: true);
            EditorSceneManager.SaveScene(scene, scenePath);
        }

        static void BuildPointCloudScene(string cloudPath, string scenePath, WorldSpec spec)
        {
            var cloud = AssetDatabase.LoadAssetAtPath<GameObject>(cloudPath);
            if (cloud == null) { Debug.LogError($"[VR Director] Could not load {cloudPath}"); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(scenePath));
            var scene = PointCloudSceneBuilder.OpenViewerTemplate();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(cloud, scene);
            instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            CameraToolsBuilder.MarkAsScene(instance);
            CameraToolsBuilder.BakeMiniatureBounds(scene);
            ApplyBoundsAndBackdrop(scene, spec, useDome: true);
            EditorSceneManager.SaveScene(scene, scenePath);
            Debug.Log($"[VR Director] Built {scenePath} from {cloudPath}.");
        }

        [System.Serializable]
        class SplatTransformJson { public float[] position, rotation, scale; }

        static void BuildSplatSceneAt(GaussianSplatAsset asset, string transformJsonPath, string scenePath, WorldSpec spec)
        {
            var t = JsonUtility.FromJson<SplatTransformJson>(File.ReadAllText(transformJsonPath));
            var cfg = typeof(SplatSceneBuilder).GetMethod("ConfigureProject", BindingFlags.Static | BindingFlags.NonPublic);
            cfg?.Invoke(null, null);

            Directory.CreateDirectory(Path.GetDirectoryName(scenePath));
            var scene = PointCloudSceneBuilder.OpenViewerTemplate();
            var go = new GameObject(asset.name + " (Gaussian Splat)");
            SceneManager.MoveGameObjectToScene(go, scene);
            go.transform.SetPositionAndRotation(
                new Vector3(t.position[0], t.position[1], t.position[2]),
                new Quaternion(t.rotation[0], t.rotation[1], t.rotation[2], t.rotation[3]));
            go.transform.localScale = new Vector3(t.scale[0], t.scale[1], t.scale[2]);

            const string pkg = "Packages/org.nesnausk.gaussian-splatting";
            var gs = go.AddComponent<GaussianSplatRenderer>();
            gs.m_Asset = asset;
            // Smooth 72 Hz Galaxy XR stereo defaults (ShotRenderer boosts temporarily for offline cinema renders).
            gs.m_RenderScale = 0.65f;
            gs.m_SHOrder = 0;
            gs.m_SHLodEnabled = true;
            gs.m_ContributionCullThreshold = 0.05f;
            gs.m_QuadExtent = 2.3f;
            gs.m_AdaptiveSort = true;
            gs.m_SortPasses = 2;
            gs.m_ShaderSplats = AssetDatabase.LoadAssetAtPath<Shader>($"{pkg}/Shaders/RenderGaussianSplats.shader");
            gs.m_ShaderComposite = AssetDatabase.LoadAssetAtPath<Shader>($"{pkg}/Shaders/GaussianComposite.shader");
            gs.m_ShaderDebugPoints = AssetDatabase.LoadAssetAtPath<Shader>($"{pkg}/Shaders/GaussianDebugRenderPoints.shader");
            gs.m_ShaderDebugBoxes = AssetDatabase.LoadAssetAtPath<Shader>($"{pkg}/Shaders/GaussianDebugRenderBoxes.shader");
            gs.m_CSSplatUtilities = AssetDatabase.LoadAssetAtPath<ComputeShader>($"{pkg}/Shaders/SplatUtilities.compute");
            CameraToolsBuilder.MarkAsScene(go);
            CameraToolsBuilder.BakeMiniatureBounds(scene);
            ApplyBoundsAndBackdrop(scene, spec, useDome: false);

            EditorSceneManager.SaveScene(scene, scenePath);
            Debug.Log($"[VR Director] Built {scenePath} ({asset.splatCount:N0} splats).");
        }
    }
}
