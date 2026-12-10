using System.IO;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace VRDirector.UserStudy.Editor
{
    /// <summary>
    /// Batchmode-compatible screenshot suite that builds the study scenes (if needed) and
    /// captures realistic mid-trial views of both Desktop and VR conditions across Ruin and Plaza:
    /// 1. Desktop Ruin Task 2 Overview (red + green matched targets, spline, PiP viewfinder, full HUD)
    /// 2. Desktop Ruin Task 2 Enter-Camera Aligning (red alignment rectangle visibly offset inside brackets)
    /// 3. Desktop Ruin Task 2 Enter-Camera Matched (green alignment rectangle snapped inside brackets + MATCHED pill)
    /// 4. Desktop Ruin Task 1 Reference Framing (reference photo + live viewfinder side-by-side)
    /// 5. Desktop Plaza Task 2 Overview (cobblestone plaza & fountain with red/green path + HUD)
    /// 6. VR Ruin Task 2 First-Person View (translucent red/green ghosts + handheld camera back viewfinder)
    /// 7. VR Plaza Task 1 First-Person View (floating VR Reference Photo Board + handheld camera preview)
    /// </summary>
    public static class UserStudyScreenshotCapture
    {
        static string ScreenshotsDir => Path.GetFullPath(Path.Combine(Application.dataPath, "../../../user_study/screenshots"));
        const int Width = 1600;
        const int Height = 900;

        [MenuItem("VR Director/User Study/Capture All Study Screenshots")]
        public static void CaptureAll()
        {
            UserStudySceneBuilder.BuildAll();
            Directory.CreateDirectory(ScreenshotsDir);

            CaptureDesktopRuinViews();
            CaptureDesktopPlazaOverview();
            CaptureVrRuinTask2();
            CaptureVrPlazaTask1();

            Debug.Log($"[User Study] Captured all 7 study screenshots in {ScreenshotsDir}");
        }

        static void CaptureDesktopRuinViews()
        {
            EditorSceneManager.OpenScene($"{UserStudySceneBuilder.StudyScenesDir}/Study-Desktop-Ruin.unity", OpenSceneMode.Single);
            var study = Object.FindFirstObjectByType<StudyManager>();
            var ctrl = Object.FindFirstObjectByType<DesktopDirectorController>();
            var tool = Object.FindFirstObjectByType<CameraPathTool>();
            EnsurePathToolLineInitialized(tool);

            // --- Shot 1: Desktop Ruin Task 2 Overview (Cam 1 & 2 matched -> GREEN, Cam 3 & 4 unmatched -> RED) ---
            study.ApplyTask(StudyTaskKind.Task2_GuidedPath, clearCameras: true, startTimer: false);
            var targets = study.ActiveTargetPath.cameras;

            // Place Cam 1 and Cam 2 within green tolerance (< 5 cm, < 3 deg)
            PlaceCamera(tool, targets[0].position + new Vector3(0.015f, -0.01f, 0.01f),
                targets[0].rotation * Quaternion.Euler(0.8f, -1.1f, 0f));
            PlaceCamera(tool, targets[1].position + new Vector3(-0.018f, 0.012f, -0.01f),
                targets[1].rotation * Quaternion.Euler(-0.9f, 1.0f, 0f));
            // Place Cam 3 deliberately offset (unmatched -> RED) to show active alignment in PiP
            PlaceCamera(tool, targets[2].position + new Vector3(-0.14f, -0.09f, -0.10f),
                targets[2].rotation * Quaternion.Euler(-5.5f, 7.5f, 0f));

            tool.RefreshPathNow();
            study.EvaluateNow();
            foreach (var g in study.Ghosts) g.FaceCamera(ctrl.mainCamera.transform);

            ctrl.SetEditorialViewForCapture(
                freePos: new Vector3(-2.65f, 2.35f, -1.45f),
                freeLookAt: new Vector3(0.05f, 1.75f, 2.30f),
                selectIdx: 2,
                enterCam: false);
            foreach (var g in study.Ghosts) g.FaceCamera(ctrl.mainCamera.transform);
            Canvas.ForceUpdateCanvases();
            SaveShot(ctrl.mainCamera, "01_desktop_ruin_task2_overview.png");

            // --- Shot 2: Desktop Ruin Task 2 "Enter Camera" POV on Cam 3 while misaligned (RED frame offset) ---
            ctrl.SetEditorialViewForCapture(Vector3.zero, Vector3.forward, selectIdx: 2, enterCam: true);
            Canvas.ForceUpdateCanvases();
            SaveShot(ctrl.mainCamera, "02_desktop_ruin_task2_enter_aligning.png");

            // --- Shot 3: Desktop Ruin Task 2 "Enter Camera" POV on Cam 3 once aligned (GREEN frame + MATCHED) ---
            tool.Cameras[2].transform.SetPositionAndRotation(
                targets[2].position + new Vector3(0.012f, 0.008f, -0.010f),
                PathCamera.Level(targets[2].rotation * Quaternion.Euler(0.7f, -0.8f, 0f)));
            tool.RefreshPathNow();
            ctrl.SetEditorialViewForCapture(Vector3.zero, Vector3.forward, selectIdx: 2, enterCam: true);
            Canvas.ForceUpdateCanvases();
            SaveShot(ctrl.mainCamera, "03_desktop_ruin_task2_enter_matched.png");

            // --- Shot 4: Desktop Ruin Task 1 Single-Camera Reference Framing ---
            study.ApplyTask(StudyTaskKind.Task1_SingleFraming, clearCameras: true, startTimer: false);
            var t1 = study.ActiveTargetPath.cameras[0];
            PlaceCamera(tool, t1.position + new Vector3(0.18f, 0.06f, -0.12f),
                PathCamera.Level(t1.rotation * Quaternion.Euler(1.5f, -3.5f, 0f)), showBrackets: false);
            tool.RefreshPathNow();
            ctrl.SetEditorialViewForCapture(
                freePos: new Vector3(-2.25f, 1.85f, -0.55f),
                freeLookAt: new Vector3(-0.35f, 1.55f, 2.50f),
                selectIdx: 0,
                enterCam: false);
            Canvas.ForceUpdateCanvases();
            SaveShot(ctrl.mainCamera, "04_desktop_ruin_task1_framing.png");
        }

        static void CaptureDesktopPlazaOverview()
        {
            EditorSceneManager.OpenScene($"{UserStudySceneBuilder.StudyScenesDir}/Study-Desktop-Plaza.unity", OpenSceneMode.Single);
            var study = Object.FindFirstObjectByType<StudyManager>();
            var ctrl = Object.FindFirstObjectByType<DesktopDirectorController>();
            var tool = Object.FindFirstObjectByType<CameraPathTool>();
            EnsurePathToolLineInitialized(tool);

            study.ApplyTask(StudyTaskKind.Task2_GuidedPath, clearCameras: true, startTimer: false);
            var targets = study.ActiveTargetPath.cameras;

            // Match Cam 1 (GREEN) and place Cam 2 slightly off (RED), leave 3 & 4 red.
            PlaceCamera(tool, targets[0].position + new Vector3(0.012f, -0.008f, 0.010f),
                targets[0].rotation * Quaternion.Euler(0.6f, -0.9f, 0f));
            PlaceCamera(tool, targets[1].position + new Vector3(0.14f, 0.06f, -0.08f),
                targets[1].rotation * Quaternion.Euler(4.0f, -6.5f, 0f));

            tool.RefreshPathNow();
            ctrl.SetEditorialViewForCapture(
                freePos: new Vector3(2.55f, 2.30f, -1.45f),
                freeLookAt: new Vector3(-0.05f, 1.60f, 2.25f),
                selectIdx: 1,
                enterCam: false);
            foreach (var g in study.Ghosts) g.FaceCamera(ctrl.mainCamera.transform);
            Canvas.ForceUpdateCanvases();
            SaveShot(ctrl.mainCamera, "05_desktop_plaza_task2_overview.png");
        }

        static void CaptureVrRuinTask2()
        {
            EditorSceneManager.OpenScene($"{UserStudySceneBuilder.StudyScenesDir}/Study-VR-Ruin.unity", OpenSceneMode.Single);
            var study = Object.FindFirstObjectByType<StudyManager>();
            var tool = Object.FindFirstObjectByType<CameraPathTool>();
            var board = Object.FindFirstObjectByType<VRStudyPanel>();
            EnsurePathToolLineInitialized(tool);

            study.ApplyTask(StudyTaskKind.Task2_GuidedPath, clearCameras: true, startTimer: false);
            var targets = study.ActiveTargetPath.cameras;

            // Cam 1 matched (GREEN), Cam 2 currently held/placed near target #2 showing its live viewfinder right in front of the VR eyes!
            PlaceCamera(tool, targets[0].position + new Vector3(0.01f, 0.01f, -0.01f),
                targets[0].rotation * Quaternion.Euler(0.5f, -0.7f, 0f));
            var cam2 = PlaceCamera(tool, targets[1].position + new Vector3(-0.018f, 0.010f, -0.012f),
                targets[1].rotation * Quaternion.Euler(-0.8f, 0.9f, 0f));
            cam2.SetPreview(true);
            TargetCameraGhost.EnsureViewfinderBrackets(cam2, true);

            tool.RefreshPathNow();
            study.FocusedCameraIndex = 1;
            study.EvaluateNow();
            board?.RefreshDisplay();

            // Position the VR Study Board cleanly to the right of Camera #2 so nothing overlaps.
            if (board != null)
            {
                board.transform.SetPositionAndRotation(
                    cam2.transform.TransformPoint(new Vector3(0.62f, 0.02f, 0.65f)),
                    Quaternion.LookRotation(cam2.transform.TransformDirection(new Vector3(0.38f, 0f, 0.92f)).normalized, Vector3.up));
                board.RefreshDisplay();
            }

            // Render cam2's back viewfinder texture so the green alignment rectangle shows live on the back of the VR camera!
            cam2.RenderPreviewNow();

            // Position VR POV directly behind cam2 so its live back viewfinder screen (showing the green alignment
            // rectangle inside the white brackets) is crisp and prominent alongside the remaining red ghosts #3 & #4.
            var captureCam = CreateVrCaptureCamera(
                pos: cam2.transform.TransformPoint(new Vector3(0.05f, 0.03f, -0.25f)),
                lookAt: cam2.transform.TransformPoint(new Vector3(0.11f, 0.01f, 0.45f)));

            foreach (var g in study.Ghosts) g.FaceCamera(captureCam.transform);
            SaveShot(captureCam, "06_vr_ruin_task2_view.png");
            Object.DestroyImmediate(captureCam.gameObject);
        }

        static void CaptureVrPlazaTask1()
        {
            EditorSceneManager.OpenScene($"{UserStudySceneBuilder.StudyScenesDir}/Study-VR-Plaza.unity", OpenSceneMode.Single);
            var study = Object.FindFirstObjectByType<StudyManager>();
            var tool = Object.FindFirstObjectByType<CameraPathTool>();
            var board = Object.FindFirstObjectByType<VRStudyPanel>();
            EnsurePathToolLineInitialized(tool);

            study.ApplyTask(StudyTaskKind.Task1_SingleFraming, clearCameras: true, startTimer: false);
            var t1 = study.ActiveTargetPath.cameras[0];

            // Position the VR Study Board with Task 1 Reference Image comfortably to the right of the user's sightline.
            if (board != null)
            {
                board.transform.SetPositionAndRotation(
                    new Vector3(0.84f, 1.02f, 1.55f),
                    Quaternion.LookRotation(new Vector3(0.45f, 0f, 1.0f).normalized, Vector3.up));
                board.RefreshDisplay();
            }

            // Place a handheld VR camera right in front of the user showing its live preview of the Plaza fountain!
            var handCam = PlaceCamera(tool, new Vector3(-0.16f, 1.18f, 0.55f),
                PathCamera.Level(Quaternion.LookRotation((new Vector3(-0.10f, 0.90f, 5.10f) - new Vector3(-0.16f, 1.18f, 0.55f)).normalized, Vector3.up)),
                showBrackets: false);
            handCam.SetPreview(true);
            handCam.RenderPreviewNow();
            tool.RefreshPathNow();
            board?.RefreshDisplay();

            var captureCam = CreateVrCaptureCamera(
                pos: new Vector3(-0.06f, 1.24f, 0.22f),
                lookAt: new Vector3(0.24f, 1.00f, 2.20f));

            SaveShot(captureCam, "07_vr_plaza_task1_view.png");
            Object.DestroyImmediate(captureCam.gameObject);
        }

        static PathCamera PlaceCamera(CameraPathTool tool, Vector3 pos, Quaternion rot, bool showBrackets = true)
        {
            var cam = tool.AddCameraAt(pos, rot, grabbable: false);
            TargetCameraGhost.EnsureViewfinderBrackets(cam, showBrackets);
            return cam;
        }

        static void EnsurePathToolLineInitialized(CameraPathTool tool)
        {
            if (tool == null) return;
            // In EditMode Awake() hasn't run, so ensure the LineRenderer exists for RefreshPathNow().
            if (tool.GetComponentInChildren<LineRenderer>() == null)
            {
                var lineGo = new GameObject("Path");
                lineGo.transform.SetParent(tool.transform, false);
                var lr = lineGo.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.widthMultiplier = 0.008f;
                lr.sharedMaterial = tool.lineMaterial;
                lr.positionCount = 0;
                // Bind private `path` field via reflection in EditMode capture only.
                var field = typeof(CameraPathTool).GetField("path",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                field?.SetValue(tool, lr);
            }
        }

        static Camera CreateVrCaptureCamera(Vector3 pos, Vector3 lookAt)
        {
            var go = new GameObject("VR Screenshot Camera");
            go.transform.position = pos;
            go.transform.rotation = Quaternion.LookRotation((lookAt - pos).normalized, Vector3.up);
            var cam = go.AddComponent<Camera>();
            cam.fieldOfView = 68f;
            cam.nearClipPlane = 0.02f;
            cam.farClipPlane = 1000f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.cullingMask = ~0;
            return cam;
        }

        static void SaveShot(Camera cam, string fileName)
        {
            byte[] png = UserStudySceneBuilder.RenderCameraToPng(cam, Width, Height);
            string fullPath = Path.Combine(ScreenshotsDir, fileName);
            File.WriteAllBytes(fullPath, png);
            Debug.Log($"[User Study] Saved screenshot: {fullPath}");
        }
    }
}
