using System;
using System.IO;
using System.Linq;
using MixedReality.Toolkit.UX;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace VRDirector.UserStudy.Editor
{
    /// <summary>
    /// Builds all independent User Study assets and scenes without modifying any existing
    /// VR Director scenes:
    /// - Ensures the "StudyOverlay" layer exists in ProjectSettings/TagManager.asset.
    /// - Generates matched ground-truth targets for Ruin and Plaza (Task 1 + Task 2) in both
    ///   Assets/VRDirector/UserStudy/Data/ and <repo>/user_study/targets/.
    /// - Renders real 1280x720 Task 1 reference PNGs from Puffin-RuinMesh and Puffin-PlazaMesh.
    /// - Builds 4 independent scenes under Assets/Scenes/UserStudy/:
    ///     Study-VR-Ruin.unity, Study-VR-Plaza.unity,
    ///     Study-Desktop-Ruin.unity, Study-Desktop-Plaza.unity.
    /// </summary>
    public static class UserStudySceneBuilder
    {
        public const string DataDir = "Assets/VRDirector/UserStudy/Data";
        public const string StudyScenesDir = "Assets/Scenes/UserStudy";
        const string MaterialDir = "Assets/VRDirector/Materials";
        const string ButtonPrefab = "Packages/org.mixedrealitytoolkit.uxcomponents.noncanvas/Button/128x32/PressableButton_128x32mm_TextOnly.prefab";
        const string FontAsset = "Packages/org.mixedrealitytoolkit.standardassets/Fonts/Selawik-Semibold-MRTKIcons SDF.asset";
        const string DesktopUiFontAsset = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset";

        static string RepoTargetsDir => Path.GetFullPath(Path.Combine(Application.dataPath, "../../../user_study/targets"));

        [MenuItem("VR Director/User Study/Build All Study Scenes & Targets")]
        public static void BuildAll()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            EnsureStudyOverlayLayer();
            GenerateTargetsAndReferenceImages();

            BuildVRStudyScene("ruin", "Assets/Scenes/Puffin/Puffin-RuinMesh.unity", $"{StudyScenesDir}/Study-VR-Ruin.unity");
            BuildVRStudyScene("plaza", "Assets/Scenes/Puffin/Puffin-PlazaMesh.unity", $"{StudyScenesDir}/Study-VR-Plaza.unity");

            BuildDesktopStudyScene("ruin", "Assets/Meshes/Puffin/RuinMesh", $"{StudyScenesDir}/Study-Desktop-Ruin.unity",
                spawnPos: new Vector3(0f, 1.55f, -0.8f), spawnEuler: new Vector3(2f, 0f, 0f));
            BuildDesktopStudyScene("plaza", "Assets/Meshes/Puffin/PlazaMesh", $"{StudyScenesDir}/Study-Desktop-Plaza.unity",
                spawnPos: new Vector3(0f, 1.55f, -0.8f), spawnEuler: new Vector3(4f, 0f, 0f));

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[User Study] Built all 4 independent study scenes under Assets/Scenes/UserStudy/ and mirrored targets to user_study/targets/.");
        }

        public static int EnsureStudyOverlayLayer()
        {
            int existing = LayerMask.NameToLayer(SceneLayers.StudyOverlayName);
            if (existing >= 0) return existing;

            var tagManager = new SerializedObject(AssetDatabase.LoadMainAssetAtPath("ProjectSettings/TagManager.asset"));
            var layers = tagManager.FindProperty("layers");
            for (int i = 8; i < layers.arraySize; i++)
            {
                var slot = layers.GetArrayElementAtIndex(i);
                if (!string.IsNullOrEmpty(slot.stringValue)) continue;
                slot.stringValue = SceneLayers.StudyOverlayName;
                tagManager.ApplyModifiedProperties();
                AssetDatabase.SaveAssets();
                Debug.Log($"[User Study] Created layer '{SceneLayers.StudyOverlayName}' (#{i}).");
                return i;
            }
            Debug.LogError($"[User Study] Could not create layer '{SceneLayers.StudyOverlayName}'.");
            return -1;
        }

        [MenuItem("VR Director/User Study/Regenerate Targets & Reference Images")]
        public static void GenerateTargetsAndReferenceImages()
        {
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(RepoTargetsDir);

            // Matched Ruin targets (courtyard framing the ancient stone archway & distant abbey).
            var ruinT1 = MakeTargetFile("Puffin-RuinMesh", "Task 1: Single-camera framing of the stone archway with foreground wall parallax",
                new[]
                {
                    CamLook(new Vector3(-1.05f, 1.35f, 0.95f), new Vector3(0.45f, 2.20f, 6.20f))
                });

            var ruinT2 = MakeTargetFile("Puffin-RuinMesh", "Task 2: 4-keyframe guided path (low -> eye-level -> elevated jump -> sweeping approach)",
                new[]
                {
                    CamLook(new Vector3(-1.45f, 1.05f, 0.25f), new Vector3(0.35f, 2.00f, 6.00f)),
                    CamLook(new Vector3( 1.05f, 1.55f, 1.05f), new Vector3(0.05f, 2.15f, 6.10f)),
                    CamLook(new Vector3( 0.10f, 2.60f, 1.85f), new Vector3(0.30f, 1.65f, 6.30f)),
                    CamLook(new Vector3(-0.90f, 1.45f, 2.40f), new Vector3(0.55f, 2.05f, 6.40f)),
                });

            // Matched Plaza targets (cobblestone plaza framing the central stone fountain & warm facade,
            // pitched slightly downward to stay cleanly below the top dome edge).
            var plazaT1 = MakeTargetFile("Puffin-PlazaMesh", "Task 1: Single-camera framing of the central stone fountain and flower-box facade",
                new[]
                {
                    CamLook(new Vector3(1.05f, 1.28f, 0.75f), new Vector3(-0.15f, 0.85f, 5.20f))
                });

            var plazaT2 = MakeTargetFile("Puffin-PlazaMesh", "Task 2: 4-keyframe guided path (low -> eye-level -> elevated jump -> sweeping approach)",
                new[]
                {
                    CamLook(new Vector3( 1.45f, 1.05f, 0.25f), new Vector3(-0.10f, 0.95f, 4.90f)),
                    CamLook(new Vector3(-1.15f, 1.48f, 0.95f), new Vector3( 0.15f, 1.05f, 5.10f)),
                    CamLook(new Vector3(-0.10f, 2.40f, 1.75f), new Vector3( 0.05f, 0.95f, 5.00f)),
                    CamLook(new Vector3( 0.95f, 1.38f, 2.25f), new Vector3(-0.30f, 1.00f, 5.20f)),
                });

            WriteTargetJson("ruin_task1.json", ruinT1);
            WriteTargetJson("ruin_task2.json", ruinT2);
            WriteTargetJson("plaza_task1.json", plazaT1);
            WriteTargetJson("plaza_task2.json", plazaT2);

            // Render ground-truth 1280x720 reference PNGs directly from the Puffin mesh worlds.
            RenderReferencePhoto("Assets/Scenes/Puffin/Puffin-RuinMesh.unity", ruinT1.cameras[0], "ruin_task1_ref.png");
            RenderReferencePhoto("Assets/Scenes/Puffin/Puffin-PlazaMesh.unity", plazaT1.cameras[0], "plaza_task1_ref.png");

            AssetDatabase.Refresh();
            ConfigureReferenceTextureImport($"{DataDir}/ruin_task1_ref.png");
            ConfigureReferenceTextureImport($"{DataDir}/plaza_task1_ref.png");
            AssetDatabase.Refresh();
        }

        static TargetPathFile MakeTargetFile(string sceneName, string desc, CameraPathTool.SavedCamera[] cams) => new()
        {
            sceneName = sceneName,
            description = desc,
            verticalFovDeg = PathCamera.VerticalFov,
            aspect = PathCamera.Aspect,
            cameras = cams
        };

        static CameraPathTool.SavedCamera CamLook(Vector3 pos, Vector3 lookAt)
        {
            Quaternion rot = PathCamera.Level(Quaternion.LookRotation((lookAt - pos).normalized, Vector3.up));
            return new CameraPathTool.SavedCamera(pos, rot);
        }

        static void WriteTargetJson(string fileName, TargetPathFile data)
        {
            string json = JsonUtility.ToJson(data, true);
            File.WriteAllText(Path.Combine(DataDir, fileName), json);
            File.WriteAllText(Path.Combine(RepoTargetsDir, fileName), json);
        }

        static void RenderReferencePhoto(string sourceScenePath, CameraPathTool.SavedCamera pose, string fileName)
        {
            if (!File.Exists(sourceScenePath))
            {
                Debug.LogError($"[User Study] Missing source scene {sourceScenePath} for reference photo.");
                return;
            }
            EditorSceneManager.OpenScene(sourceScenePath, OpenSceneMode.Single);

            const int w = 1280, h = 720;
            var camGo = new GameObject("Temp Ref Camera");
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = PathCamera.VerticalFov;
            cam.aspect = (float)w / h;
            cam.nearClipPlane = 0.02f;
            cam.farClipPlane = 1000f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.cullingMask = SceneLayers.SceneMask;
            cam.transform.SetPositionAndRotation(pose.position, pose.rotation);

            byte[] png = RenderCameraToPng(cam, w, h);
            Object.DestroyImmediate(camGo);

            File.WriteAllBytes(Path.Combine(DataDir, fileName), png);
            File.WriteAllBytes(Path.Combine(RepoTargetsDir, fileName), png);
            Debug.Log($"[User Study] Rendered Task 1 reference image: {fileName}");
        }

        static void ConfigureReferenceTextureImport(string assetPath)
        {
            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null) return;
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = true;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.mipmapEnabled = false;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.maxTextureSize = 2048;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.SaveAndReimport();
        }

        static void BuildVRStudyScene(string sceneKey, string sourceVrScenePath, string outScenePath)
        {
            if (!File.Exists(sourceVrScenePath))
            {
                Debug.LogError($"[User Study] Source VR scene not found: {sourceVrScenePath}");
                return;
            }
            Directory.CreateDirectory(StudyScenesDir);

            var scene = EditorSceneManager.OpenScene(sourceVrScenePath, OpenSceneMode.Single);
            var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
            var tool = Object.FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
            if (tool != null) tool.loadOnStart = false;

            // Ensure VR head camera renders StudyOverlay layer (included in default ~0 mask, verify explicitly).
            if (origin != null && origin.Camera != null && SceneLayers.StudyOverlay >= 0)
                origin.Camera.cullingMask |= 1 << SceneLayers.StudyOverlay;

            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontAsset);

            // Add StudyManager root
            var studyGo = new GameObject("User Study Manager");
            SceneManager.MoveGameObjectToScene(studyGo, scene);
            var study = studyGo.AddComponent<StudyManager>();
            study.condition = StudyCondition.VR;
            study.sceneKey = sceneKey;
            study.activeTask = StudyTaskKind.Task2_GuidedPath;
            study.cameraTool = tool;
            study.trackedUserTransform = origin != null && origin.Camera != null ? origin.Camera.transform : null;
            study.font = font;
            AssignStudyTargetAssets(study, sceneKey);

            // Add floating VR Study Board cleanly to the right of spawn so the main scene stays clear.
            var boardGo = new GameObject("VR Study Board");
            SceneManager.MoveGameObjectToScene(boardGo, scene);
            boardGo.transform.SetPositionAndRotation(
                new Vector3(1.85f, 1.42f, 1.45f),
                Quaternion.LookRotation(new Vector3(1.65f, 0f, 1.45f).normalized, Vector3.up));
            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0) boardGo.layer = uiLayer;

            var panel = boardGo.AddComponent<VRStudyPanel>();
            panel.study = study;
            panel.origin = origin;
            panel.font = font;
            panel.backgroundMaterial = AssetDatabase.LoadAssetAtPath<Material>($"{MaterialDir}/PanelBlack.mat");
            panel.imageMaterial = AssetDatabase.LoadAssetAtPath<Material>($"{MaterialDir}/CameraScreen.mat");

            var btnPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(ButtonPrefab);
            if (btnPrefab != null)
            {
                panel.switchTaskButton = CreateStudyVrButton(btnPrefab, boardGo.transform, "Go to Task 1", new Vector3(-0.18f, -0.10f, -0.014f));
                panel.resetTrialButton = CreateStudyVrButton(btnPrefab, boardGo.transform, "Reset Trial", new Vector3(0.00f, -0.10f, -0.014f));
                panel.submitButton = CreateStudyVrButton(btnPrefab, boardGo.transform, "Submit Trial", new Vector3(0.18f, -0.10f, -0.014f));
            }
            if (uiLayer >= 0) SceneLayers.SetLayerRecursively(boardGo, uiLayer);

            EditorSceneManager.SaveScene(scene, outScenePath);
            Debug.Log($"[User Study] Saved VR study scene: {outScenePath}");
        }

        static PressableButton CreateStudyVrButton(GameObject prefab, Transform parent, string label, Vector3 localPos)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
            go.name = label;
            go.transform.localPosition = localPos;
            PathMenu.SetLabel(go.transform, label);
            foreach (var t in go.GetComponentsInChildren<TMP_Text>(true))
                if (!t.gameObject.name.Contains("Icon")) t.fontSize = 0.082f;
            return go.GetComponent<PressableButton>();
        }

        static void BuildDesktopStudyScene(string sceneKey, string puffinMeshFolder, string outScenePath,
                                           Vector3 spawnPos, Vector3 spawnEuler)
        {
            Directory.CreateDirectory(StudyScenesDir);
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Load Puffin world depth meshes identically to PuffinMeshSceneBuilder, on "Scene" layer.
            var world = new GameObject(Path.GetFileName(puffinMeshFolder));
            SceneManager.MoveGameObjectToScene(world, scene);
            var unlit = Shader.Find("Universal Render Pipeline/Unlit");
            var objs = Directory.GetFiles(puffinMeshFolder, "*.obj").OrderBy(p => p).ToArray();
            foreach (string objPath in objs.Select(p => p.Replace('\\', '/')))
            {
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(objPath);
                var mat = AssetDatabase.LoadAssetAtPath<Material>(Path.ChangeExtension(objPath, ".mat"));
                if (model == null) continue;
                if (mat == null)
                {
                    var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(Path.ChangeExtension(objPath, ".png"));
                    mat = new Material(unlit);
                    if (tex != null) mat.SetTexture("_BaseMap", tex);
                    mat.SetFloat("_Cull", 0f);
                }
                var view = (GameObject)PrefabUtility.InstantiatePrefab(model, scene);
                view.transform.SetParent(world.transform, false);
                foreach (var r in view.GetComponentsInChildren<MeshRenderer>())
                {
                    r.sharedMaterial = mat;
                    r.shadowCastingMode = ShadowCastingMode.Off;
                    r.receiveShadows = false;
                }
            }
            int sceneLayer = SceneLayers.Scene;
            if (sceneLayer >= 0) SceneLayers.SetLayerRecursively(world, sceneLayer);

            // Desktop Main Camera (URP Base camera)
            var camGo = new GameObject("Main Camera");
            SceneManager.MoveGameObjectToScene(camGo, scene);
            camGo.tag = "MainCamera";
            camGo.transform.position = spawnPos;
            camGo.transform.rotation = Quaternion.Euler(spawnEuler);
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = PathCamera.VerticalFov;
            cam.nearClipPlane = 0.02f;
            cam.farClipPlane = 1000f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            var urpData = cam.GetUniversalAdditionalCameraData();
            urpData.renderType = CameraRenderType.Base;
            camGo.AddComponent<AudioListener>();

            // EventSystem with New Input System UI module for Desktop HUD clicks
            var esGo = new GameObject("EventSystem");
            SceneManager.MoveGameObjectToScene(esGo, scene);
            esGo.AddComponent<EventSystem>();
            esGo.AddComponent<InputSystemUIInputModule>();

            // Shared CameraPathTool backend (same spline, PathCamera, JSON export as VR!)
            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontAsset);
            var bodyMat = EnsureUnlitMat("CameraBody", Color.white);
            var lineMat = EnsureUnlitMat("PathLine", new Color(0.30f, 0.85f, 1.0f));
            var screenMat = EnsureUnlitMat("CameraScreen", Color.white);

            var toolGo = new GameObject("Camera Path Tool");
            SceneManager.MoveGameObjectToScene(toolGo, scene);
            var tool = toolGo.AddComponent<CameraPathTool>();
            tool.loadOnStart = false;
            tool.bodyMaterial = bodyMat;
            tool.lineMaterial = lineMat;
            tool.screenMaterial = screenMat;
            tool.font = font;
            tool.previewSize = new Vector2Int(640, 360);

            // Study Manager + Desktop Director Controller + Desktop Study HUD
            var studyGo = new GameObject("User Study Manager");
            SceneManager.MoveGameObjectToScene(studyGo, scene);
            var study = studyGo.AddComponent<StudyManager>();
            study.condition = StudyCondition.Desktop;
            study.sceneKey = sceneKey;
            study.activeTask = StudyTaskKind.Task2_GuidedPath;
            study.cameraTool = tool;
            study.trackedUserTransform = camGo.transform;
            study.font = font;
            AssignStudyTargetAssets(study, sceneKey);

            var desktopGo = new GameObject("Desktop Director");
            SceneManager.MoveGameObjectToScene(desktopGo, scene);
            var ctrl = desktopGo.AddComponent<DesktopDirectorController>();
            ctrl.mainCamera = cam;
            ctrl.cameraTool = tool;
            ctrl.study = study;
            ctrl.spawnPosition = spawnPos;
            ctrl.spawnEuler = spawnEuler;

            var desktopFont = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(DesktopUiFontAsset);
            var hud = desktopGo.AddComponent<DesktopStudyHUD>();
            hud.controller = ctrl;
            hud.study = study;
            hud.mainCamera = cam;
            hud.font = desktopFont != null ? desktopFont : font;
            ctrl.hud = hud;

            EditorSceneManager.SaveScene(scene, outScenePath);
            Debug.Log($"[User Study] Saved Desktop study scene: {outScenePath}");
        }

        static void AssignStudyTargetAssets(StudyManager study, string sceneKey)
        {
            study.task1TargetJson = AssetDatabase.LoadAssetAtPath<TextAsset>($"{DataDir}/{sceneKey}_task1.json");
            study.task1ReferenceImage = AssetDatabase.LoadAssetAtPath<Texture2D>($"{DataDir}/{sceneKey}_task1_ref.png");
            study.task2TargetJson = AssetDatabase.LoadAssetAtPath<TextAsset>($"{DataDir}/{sceneKey}_task2.json");
        }

        static Material EnsureUnlitMat(string name, Color color)
        {
            Directory.CreateDirectory(MaterialDir);
            string path = $"{MaterialDir}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;
            mat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = color };
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        /// <summary>Renders a URP camera (including its stacked Overlay cameras) into an sRGB PNG byte array.</summary>
        public static byte[] RenderCameraToPng(Camera cam, int width, int height)
        {
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            rt.antiAliasing = 4;
            rt.Create();

            var prevTarget = cam.targetTexture;
            var prevActive = RenderTexture.active;
            cam.targetTexture = rt;
            cam.aspect = (float)width / height;
            Canvas.ForceUpdateCanvases();
            cam.Render();

            RenderTexture.active = rt;
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false, false);
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();

            cam.targetTexture = prevTarget;
            RenderTexture.active = prevActive;
            rt.Release();
            Object.DestroyImmediate(rt);

            byte[] png = tex.EncodeToPNG();
            Object.DestroyImmediate(tex);
            return png;
        }
    }
}
