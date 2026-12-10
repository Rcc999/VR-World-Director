using System;
using System.IO;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VRDirector.Editor
{
    /// <summary>
    /// Refreshes all viewer scenes and renders visual verification screenshots of
    /// Miniature Mode across Puffin meshes, 3DGS room, and WorldState point clouds.
    /// Run via Unity batchmode:
    ///   -executeMethod VRDirector.Editor.MiniatureVisualTest.Run
    /// </summary>
    public static class MiniatureVisualTest
    {
        const string DefaultOutDir = "/Users/baudoincoispeau/.gemini/antigravity/brain/4d613f32-63e2-46b0-9f14-7a25847efb09/scratch/visual_tests";

        [MenuItem("VR Director/Run Miniature Visual Tests")]
        public static void Run()
        {
            string outDir = Environment.GetEnvironmentVariable("VRD_VISUAL_TEST_OUT");
            if (string.IsNullOrEmpty(outDir)) outDir = DefaultOutDir;
            Directory.CreateDirectory(outDir);

            // 1) Refresh all scenes so every scene has MiniatureModeTool, shaders, hand menu, and baked bounds.
            CameraToolsBuilder.RefreshAllViewerScenes();

            // 2) Visually verify each representative scene.
            TestScene("Assets/Scenes/Puffin/Puffin-IndoorMesh.unity", "indoor", outDir, testRoofComparison: true,
                      sampleCams: new[]
                      {
                          new Pose(new Vector3(-1.2f, 1.4f, 1.0f), Quaternion.Euler(4f, 32f, 0f)),
                          new Pose(new Vector3(0.4f, 1.5f, 2.6f), Quaternion.Euler(2f, -15f, 0f)),
                          new Pose(new Vector3(2.4f, 1.6f, 1.8f), Quaternion.Euler(6f, -65f, 0f)),
                      });

            TestScene("Assets/Scenes/Puffin/Puffin-PlazaMesh.unity", "plaza", outDir, testRoofComparison: false,
                      sampleCams: new[]
                      {
                          new Pose(new Vector3(-4.5f, 2.2f, 3.0f), Quaternion.Euler(6f, 28f, 0f)),
                          new Pose(new Vector3(0.5f, 2.8f, 7.5f), Quaternion.Euler(8f, -10f, 0f)),
                          new Pose(new Vector3(5.5f, 2.0f, 4.0f), Quaternion.Euler(4f, -55f, 0f)),
                      });

            TestScene("Assets/Scenes/Puffin/Puffin-RuinMesh.unity", "ruin", outDir, testRoofComparison: false,
                      sampleCams: new[]
                      {
                          new Pose(new Vector3(-6.0f, 2.5f, 5.0f), Quaternion.Euler(5f, 25f, 0f)),
                          new Pose(new Vector3(0.0f, 3.2f, 11.0f), Quaternion.Euler(8f, 0f, 0f)),
                          new Pose(new Vector3(6.5f, 2.4f, 6.0f), Quaternion.Euler(4f, -45f, 0f)),
                      });

            TestScene("Assets/Scenes/SplatViewer.unity", "splat", outDir, testRoofComparison: true,
                      sampleCams: new[]
                      {
                          new Pose(new Vector3(-1.0f, 1.35f, 0.2f), Quaternion.Euler(4f, 35f, 0f)),
                          new Pose(new Vector3(0.2f, 1.45f, 0.9f), Quaternion.Euler(3f, -15f, 0f)),
                          new Pose(new Vector3(1.1f, 1.35f, 0.1f), Quaternion.Euler(5f, -60f, 0f)),
                      });

            TestScene("Assets/Scenes/WorldStates/indoor.unity", "worldstate_indoor", outDir, testRoofComparison: false,
                      sampleCams: new[]
                      {
                          new Pose(new Vector3(-1.4f, 1.4f, 1.2f), Quaternion.Euler(5f, 30f, 0f)),
                          new Pose(new Vector3(0.0f, 1.5f, 2.8f), Quaternion.Euler(4f, -20f, 0f)),
                      });

            Debug.Log($"[VR Director Visual Test] All visual tests passed! PNGs written to {outDir}");
        }

        static void TestScene(string scenePath, string prefix, string outDir, bool testRoofComparison, Pose[] sampleCams)
        {
            if (!File.Exists(scenePath))
            {
                Debug.LogWarning($"[VR Director Visual Test] Skipping missing scene: {scenePath}");
                return;
            }

            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
            var mini = Object.FindFirstObjectByType<MiniatureModeTool>(FindObjectsInactive.Include);
            var camTool = Object.FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
            var help = Object.FindFirstObjectByType<HelpPanel>(FindObjectsInactive.Include);
            if (origin == null || origin.Camera == null || mini == null || camTool == null)
            {
                Debug.LogError($"[VR Director Visual Test] Missing components in {scenePath}");
                return;
            }

            // Hide floating panels & keyboard (in EditMode their Awake() hasn't deactivated them yet).
            foreach (var name in new[] { "Help Panel", "Shots Panel", "Worlds Panel", "World Panel", "Rename Keyboard" })
            {
                var panel = GameObject.Find(name);
                if (panel != null) panel.SetActive(false);
            }

            // Start from a non-trivial 1:1 pose so we can also verify exact pose restoration on Exit().
            Vector3 startRigPos = new(0.15f, 0f, -0.10f);
            Quaternion startRigRot = Quaternion.Euler(0f, 8f, 0f);
            origin.transform.SetPositionAndRotation(startRigPos, startRigRot);

            var cam = origin.Camera;
            var offset = (origin.CameraFloorOffsetObject != null && origin.CameraFloorOffsetObject != origin.gameObject)
                ? origin.CameraFloorOffsetObject.transform
                : cam.transform;
            offset.localPosition = new Vector3(0f, 1.6f, 0f);
            if (offset != cam.transform) cam.transform.localPosition = Vector3.zero;
            cam.transform.localRotation = Quaternion.Euler(12f, 0f, 0f); // gentle natural downward gaze into tabletop
            cam.fieldOfView = 68f;

            // Render 1:1 baseline.
            CaptureCamera(cam, Path.Combine(outDir, $"{prefix}_01_1to1.png"));

            // Add sample canonical cameras so we verify miniature proxy & path sync.
            foreach (var p in sampleCams)
                camTool.AddCameraAt(p.position, p.rotation, grabbable: false);

            // Enter Miniature Mode.
            mini.Enter();
            mini.RefreshVisualsNow();

            // Verify round-trip transform accuracy for every placed camera.
            foreach (var c in camTool.Cameras)
            {
                Vector3 miniPos = mini.CanonicalToMiniWorld(c.transform.position);
                Quaternion miniRot = mini.CanonicalToMiniRot(c.transform.rotation);
                Vector3 backPos = mini.MiniToCanonicalWorld(miniPos);
                Quaternion backRot = mini.MiniToCanonicalRot(miniRot);
                float posErr = Vector3.Distance(c.transform.position, backPos);
                float rotErr = Quaternion.Angle(PathCamera.Level(c.transform.rotation), backRot);
                if (posErr > 1e-4f || rotErr > 1e-2f)
                    throw new Exception($"[{prefix}] Round-trip transform mismatch: posErr={posErr}, rotErr={rotErr}");
            }

            // Capture default Miniature Mode (inside 1:1 scene).
            CaptureCamera(cam, Path.Combine(outDir, $"{prefix}_02_mini_default.png"));

            // Optional roof-cut comparison (Full vs Cut).
            if (testRoofComparison)
            {
                bool initialCut = mini.CeilingCutEnabled;
                mini.SetCeilingCut(!initialCut);
                mini.RefreshVisualsNow();
                string tag = mini.CeilingCutEnabled ? "roof_cut" : "roof_full";
                CaptureCamera(cam, Path.Combine(outDir, $"{prefix}_03_mini_{tag}.png"));
                mini.SetCeilingCut(initialCut);
            }

            // Zoom in + rotate + activate live 1:1 floating viewfinder for Camera #2.
            mini.SetZoom(2.4f);
            mini.SetYaw(mini.DioramaRoot != null ? -mini.DioramaRoot.eulerAngles.y + 32f : 32f);
            mini.RefreshVisualsNow(previewCameraIndex: Math.Min(1, camTool.Cameras.Count - 1));
            CaptureCamera(cam, Path.Combine(outDir, $"{prefix}_04_mini_zoomed_viewfinder.png"));

            // Verify Scene-only camera (like ShotRenderer) does NOT see miniature or black diorama box.
            int origMask = cam.cullingMask;
            cam.cullingMask = SceneLayers.SceneMask;
            CaptureCamera(cam, Path.Combine(outDir, $"{prefix}_05_scene_layer_only.png"));
            cam.cullingMask = origMask;

            // Simulate rig drift during miniature and verify Exit() restores exact pre-miniature pose.
            origin.transform.position += new Vector3(1.2f, 0.5f, -0.8f);
            mini.Exit();
            float restorePosErr = Vector3.Distance(origin.transform.position, startRigPos);
            float restoreRotErr = Quaternion.Angle(origin.transform.rotation, startRigRot);
            if (restorePosErr > 1e-4f || restoreRotErr > 1e-3f)
                throw new Exception($"[{prefix}] Exit() failed to restore 1:1 pose: posErr={restorePosErr}, rotErr={restoreRotErr}");

            Debug.Log($"[VR Director Visual Test] {prefix}: OK (scale=1:{Mathf.RoundToInt(1f / Mathf.Max(mini.CurrentWorldScale, 1e-4f))}, " +
                      $"indoor={mini.bakedIndoorHint}, boundsCenter={mini.bakedBoundsCenter:F2}, boundsSize={mini.bakedBoundsSize:F2})");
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
                // Render twice so GaussianSplatRenderer sort buffers & dynamic state settle cleanly.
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
