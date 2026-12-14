using System;
using System.IO;
using System.Linq;
using System.Reflection;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VRDirector.Editor
{
    /// <summary>
    /// Renders real in-world screenshots of the redesigned Tabbed Spatial Dock,
    /// floating panels, and dismissible shot notice for visual verification.
    /// Run via: -executeMethod VRDirector.Editor.MenuVisualTest.Capture
    /// </summary>
    public static class MenuVisualTest
    {
        const string DefaultOutDir =
            "/Users/rayanecharif/.grok/agent-host-daemon/cursor_agent_stores/0f71c03c-c66d-47ca-bdd4-cbecb59414ec/files/menu_preview";

        public static void Capture()
        {
            string outDir = Environment.GetEnvironmentVariable("MENU_PREVIEW_OUT") ?? DefaultOutDir;
            Directory.CreateDirectory(outDir);

            // 1. Puffin-RuinMesh: Direct tab, Move tab, ShotsPanel, and Shot Notice
            CaptureInRuin(outDir);

            // 2. WorldStates/ruin: World tab (with World state button) + WorldStatePanel
            CaptureInWorldState(outDir);

            Debug.Log($"[VR Director] Menu preview screenshots saved to {outDir}");
        }

        public static void BuildAndCaptureNewSpzWorlds()
        {
            string outDir = Environment.GetEnvironmentVariable("MENU_PREVIEW_OUT") ?? DefaultOutDir;
            Directory.CreateDirectory(outDir);

            string[] names = { "Bedroom", "OzamaFortress" };
            string srcDir = Path.GetFullPath("../../server/outputs/external_splats");
            const string assetFolder = "Assets/GaussianAssets/External";
            Directory.CreateDirectory(assetFolder);

            foreach (string name in names)
            {
                string ply = Path.Combine(srcDir, name + ".ply");
                string json = Path.Combine(srcDir, name + ".transform.json");
                if (!File.Exists(ply) || !File.Exists(json))
                {
                    Debug.LogError($"[VR Director] Missing {ply} or {json}");
                    continue;
                }
                File.Copy(json, $"{assetFolder}/{name}.transform.json", true);
                AssetDatabase.Refresh();
                var asset = GaussianSplatting.Editor.GaussianSplatAssetCreator.CreateMediumQuality(ply, assetFolder);
                if (asset == null) { Debug.LogError($"[VR Director] Failed creating asset for {name}"); continue; }

                // Build via SplatSceneBuilder.Build(asset, enableAllWorlds: false)
                var buildMethod = typeof(SplatSceneBuilder).GetMethod("Build",
                    BindingFlags.Static | BindingFlags.NonPublic,
                    null, new[] { typeof(GaussianSplatting.Runtime.GaussianSplatAsset), typeof(bool) }, null);
                buildMethod?.Invoke(null, new object[] { asset, false });

                string scenePath = $"Assets/Scenes/External/{name}.unity";
                EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
                foreach (var n in new[] { "Help Panel", "Shots Panel", "Worlds Panel", "World Panel", "Rename Keyboard", "Camera Menu (left palm)" })
                {
                    var go = GameObject.Find(n);
                    if (go != null) go.SetActive(false);
                }

                // View 1: Spawn view looking along +Z
                var cam = SetupHead(origin, new Vector3(0f, 1.55f, 0f), Quaternion.Euler(4f, 0f, 0f));
                cam.fieldOfView = 62f;
                CaptureCamera(cam, Path.Combine(outDir, $"ext_{name}_01_front.png"), 1280, 720);

                // View 2: Opposite / wide angle looking back (+155 deg yaw)
                cam = SetupHead(origin, new Vector3(0f, 1.65f, 0f), Quaternion.Euler(4f, 155f, 0f));
                cam.fieldOfView = 62f;
                CaptureCamera(cam, Path.Combine(outDir, $"ext_{name}_02_back.png"), 1280, 720);
            }
            Debug.Log($"[VR Director] Built & captured Bedroom and OzamaFortress to {outDir}");
        }

        static void CaptureInRuin(string outDir)
        {
            EditorSceneManager.OpenScene("Assets/Scenes/PuffinRuin/PuffinRuin_PoissonTex.unity", OpenSceneMode.Single);
            var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
            var camTool = Object.FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
            var shot = Object.FindFirstObjectByType<ShotRenderer>(FindObjectsInactive.Include);
            var menu = Object.FindFirstObjectByType<PathMenu>(FindObjectsInactive.Include);
            var shotsPanel = Object.FindFirstObjectByType<ShotsPanel>(FindObjectsInactive.Include);
            var worldsPanel = Object.FindFirstObjectByType<WorldsPanel>(FindObjectsInactive.Include);
            var helpPanel = Object.FindFirstObjectByType<HelpPanel>(FindObjectsInactive.Include);

            var cam = SetupHead(origin, new Vector3(0f, 1.55f, 0f), Quaternion.Euler(-6f, -6f, 0f));

            // Initialize runtime components in EditMode just like PlayMode Awake/Update.
            Invoke(camTool, "Awake");
            Invoke(shot, "Awake");
            Invoke(shotsPanel, "Awake");
            Invoke(worldsPanel, "Awake");
            Invoke(helpPanel, "Awake");
            Invoke(menu, "Awake");

            // Place 3 cameras in the scene so status pill shows "3 cams" and cameras sit in the background.
            camTool.AddCameraAt(new Vector3(-1.1f, 1.85f, 3.2f), Quaternion.Euler(-3f, 20f, 0f), grabbable: false);
            camTool.AddCameraAt(new Vector3(-0.1f, 2.00f, 3.7f), Quaternion.Euler(-5f, -4f, 0f), grabbable: false);
            camTool.AddCameraAt(new Vector3(0.9f, 1.85f, 3.1f), Quaternion.Euler(-3f, -26f, 0f), grabbable: false);

            // Position the left-palm MenuContent cleanly in front of the viewer (simulating left palm raised).
            PositionDockInFront(menu, cam.transform, distance: 0.44f, verticalOffset: -0.02f);

            // Shot 1: Direct tab
            menu.SelectTab(PathMenu.Tab.Direct);
            Invoke(menu, "Update");
            RefreshAllText();
            CaptureCamera(cam, Path.Combine(outDir, "01_dock_direct.png"));

            // Shot 2: Move tab
            menu.SelectTab(PathMenu.Tab.Move);
            Invoke(menu, "Update");
            RefreshAllText();
            CaptureCamera(cam, Path.Combine(outDir, "02_dock_move.png"));

            // Shot 3: ShotsPanel + dismissible "Place at least 2 cameras first" Notice
            menu.gameObject.SetActive(false);
            shotsPanel.Open();
            shotsPanel.transform.SetPositionAndRotation(
                cam.transform.position + cam.transform.forward * 0.65f - Vector3.up * 0.10f,
                Quaternion.LookRotation(cam.transform.forward, Vector3.up));
            Invoke(shot, "ShowNotice", "Place at least 2 cameras first");
            var noticeGo = GameObject.Find("Shot Notice");
            if (noticeGo != null)
            {
                noticeGo.transform.SetPositionAndRotation(
                    cam.transform.position + cam.transform.forward * 0.62f + Vector3.up * 0.16f,
                    Quaternion.LookRotation(cam.transform.forward, Vector3.up));
            }
            RefreshAllText();
            CaptureCamera(cam, Path.Combine(outDir, "04_panels_and_notice.png"));

            // Shot 4: Expanded CameraPreciseView HUD (Design A: steppers + 18 cm cubic sliders + Fine/Normal/Coarse toolbar)
            shotsPanel.Close();
            shot.DismissNotice();
            var focusCam = camTool.AddCameraAt(
                cam.transform.position + cam.transform.forward * 1.10f - Vector3.up * 0.08f,
                Quaternion.Euler(-4f, -12f, 0f), grabbable: false);
            if (focusCam != null && focusCam.PreciseView != null)
            {
                focusCam.PreciseView.SetExpanded(true, cam.transform);
                focusCam.PreciseView.SetOffsets(x: 0.04f, y: -0.02f, z: 0.07f, yawDeg: 6.5f, pitchDeg: -2.0f, rollDeg: 3.5f);
                focusCam.RenderPreviewNow(cam.transform);
            }
            RefreshAllText();
            CaptureCamera(cam, Path.Combine(outDir, "05_precise_view.png"));

            // Shot 5: Parabolic Ground Teleport Arc + Landing Ring preview
            if (focusCam != null && focusCam.PreciseView != null) focusCam.PreciseView.SetExpanded(false, cam.transform);
            var loco = origin.GetComponent<VRLocomotion>();
            if (loco != null)
            {
                Invoke(loco, "Awake");
                Vector3 handOrigin = cam.transform.position + cam.transform.right * 0.24f - Vector3.up * 0.24f + cam.transform.forward * 0.35f;
                Vector3 aimDir = (cam.transform.forward + Vector3.up * 0.28f - cam.transform.right * 0.06f).normalized;
                loco.UpdateTeleportArcFromRay(handOrigin, aimDir);
            }
            RefreshAllText();
            CaptureCamera(cam, Path.Combine(outDir, "06_teleport_arc.png"));
        }

        static void CaptureInWorldState(string outDir)
        {
            const string wsScene = "Assets/Scenes/PuffinRuin/PuffinRuin_PointCloud.unity";
            if (!File.Exists(wsScene)) return;
            EditorSceneManager.OpenScene(wsScene, OpenSceneMode.Single);
            var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
            var camTool = Object.FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
            var shot = Object.FindFirstObjectByType<ShotRenderer>(FindObjectsInactive.Include);
            var menu = Object.FindFirstObjectByType<PathMenu>(FindObjectsInactive.Include);
            var wsPanel = Object.FindFirstObjectByType<WorldStatePanel>(FindObjectsInactive.Include);
            var worldsPanel = Object.FindFirstObjectByType<WorldsPanel>(FindObjectsInactive.Include);
            var helpPanel = Object.FindFirstObjectByType<HelpPanel>(FindObjectsInactive.Include);

            var cam = SetupHead(origin, new Vector3(0f, 1.55f, 0f), Quaternion.Euler(-4f, 0f, 0f));
            Invoke(camTool, "Awake");
            Invoke(shot, "Awake");
            Invoke(helpPanel, "Awake");
            Invoke(worldsPanel, "Awake");
            Invoke(wsPanel, "Awake");
            Invoke(menu, "Awake");

            PositionDockInFront(menu, cam.transform, distance: 0.44f, verticalOffset: -0.02f);
            menu.SelectTab(PathMenu.Tab.World);
            Invoke(menu, "Update");
            RefreshAllText();
            CaptureCamera(cam, Path.Combine(outDir, "03_dock_world.png"));
        }

        static Camera SetupHead(XROrigin origin, Vector3 pos, Quaternion rot)
        {
            origin.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var cam = origin.Camera;
            var offset = (origin.CameraFloorOffsetObject != null && origin.CameraFloorOffsetObject != origin.gameObject)
                ? origin.CameraFloorOffsetObject.transform
                : cam.transform;
            offset.localPosition = pos;
            if (offset != cam.transform) cam.transform.localPosition = Vector3.zero;
            cam.transform.localRotation = rot;
            cam.fieldOfView = 55f;
            return cam;
        }

        static void PositionDockInFront(PathMenu menu, Transform head, float distance, float verticalOffset)
        {
            // Disable hand solver so the dock stays right in front of the camera in EditMode.
            foreach (var mb in menu.GetComponentsInChildren<MonoBehaviour>(true))
            {
                string typeName = mb.GetType().Name;
                if (typeName.Contains("Solver") || typeName.Contains("HandConstraint"))
                    mb.enabled = false;
            }
            menu.gameObject.SetActive(true);
            var content = menu.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "MenuContent");
            if (content != null) content.gameObject.SetActive(true);
            menu.transform.SetPositionAndRotation(
                head.position + head.forward * distance + head.up * verticalOffset,
                Quaternion.LookRotation(head.forward, Vector3.up));
            if (content != null)
            {
                content.localPosition = Vector3.zero;
                content.localRotation = Quaternion.identity;
            }
        }

        static void Invoke(object target, string methodName, params object[] args)
        {
            if (target == null) return;
            var m = target.GetType().GetMethod(methodName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            m?.Invoke(target, args);
        }

        static void RefreshAllText()
        {
            foreach (var sb in Object.FindObjectsByType<VRStyledButton>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                Invoke(sb, "Update");
            foreach (var tmp in Object.FindObjectsByType<TMP_Text>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                tmp.ForceMeshUpdate(true, true);
        }

        static void CaptureCamera(Camera cam, string outPath, int width = 1280, int height = 720)
        {
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prevTarget = cam.targetTexture;
            var prevActive = RenderTexture.active;
            try
            {
                cam.targetTexture = rt;
                cam.aspect = (float)width / height;
                cam.Render();
                cam.Render();

                RenderTexture.active = rt;
                var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                File.WriteAllBytes(outPath, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
            }
            finally
            {
                cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
                rt.Release();
                Object.DestroyImmediate(rt);
            }
        }
    }
}
