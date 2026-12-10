using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace VRDirector.UserStudy
{
    /// <summary>
    /// Fair, responsive Mouse + Keyboard Desktop Editor baseline for the VR vs. Desktop user study.
    /// Shares the exact same <see cref="CameraPathTool"/>, <see cref="PathCamera"/> (60 deg FoV, 16:9,
    /// level horizon, Catmull-Rom spline), and <see cref="StudyManager"/> as the VR scenes.
    ///
    /// Controls:
    /// - RMB + Drag: look around (free-fly) or aim camera (when inside camera POV)
    /// - WASD / Arrows: move horizontally; E / Q (or Space / C): move up / down
    /// - Mouse wheel: adjust movement speed; Shift: fine precision (0.25x speed)
    /// - F: place a new camera at current viewport pose (updates Cam 1 in Task 1)
    /// - LMB on camera / keys 1..9: select camera (opens live PiP viewfinder)
    /// - Tab: Enter / Exit selected camera POV (live lens view with red->green alignment frame)
    /// - Z: Undo last camera; Delete / Backspace: delete selected; R: reset view to spawn
    /// </summary>
    public class DesktopDirectorController : MonoBehaviour
    {
        public Camera mainCamera;
        public CameraPathTool cameraTool;
        public StudyManager study;
        public DesktopStudyHUD hud;

        [Header("Spawn & Movement")]
        public Vector3 spawnPosition = new(0f, 1.55f, -0.6f);
        public Vector3 spawnEuler = new(0f, 0f, 0f);
        public float flySpeed = 2.6f;
        public float lookSensitivity = 0.22f;

        public CameraPathTool CameraTool => cameraTool;
        public float FlySpeed => flySpeed;
        public int SelectedIndex => selectedIndex;
        public bool IsInsideCamera => insideCamera && SelectedCamera != null;

        public PathCamera SelectedCamera =>
            cameraTool != null && selectedIndex >= 0 && selectedIndex < cameraTool.Cameras.Count
                ? cameraTool.Cameras[selectedIndex]
                : null;

        int selectedIndex = -1;
        bool insideCamera;
        float yaw;
        float pitch;
        Vector3 savedFreePos;
        float savedFreeYaw;
        float savedFreePitch;
        int fullWorldCullingMask;

        void Awake()
        {
            if (mainCamera == null) mainCamera = Camera.main;
            if (cameraTool == null) cameraTool = FindFirstObjectByType<CameraPathTool>();
            if (study == null) study = FindFirstObjectByType<StudyManager>();
            if (hud == null) hud = FindFirstObjectByType<DesktopStudyHUD>();

            if (cameraTool != null)
                cameraTool.loadOnStart = false;

            if (mainCamera != null)
            {
                mainCamera.fieldOfView = PathCamera.VerticalFov;
                mainCamera.nearClipPlane = 0.02f;
                mainCamera.farClipPlane = 1000f;
                fullWorldCullingMask = ~0;
                mainCamera.cullingMask = fullWorldCullingMask;
            }
        }

        void Start()
        {
            hud?.BuildIfNeeded();
            ResetViewToSpawn();
            if (study != null)
            {
                study.trackedUserTransform = mainCamera != null ? mainCamera.transform : transform;
                study.OnTaskOrStateChanged += HandleStudyChanged;
            }
        }

        void OnDestroy()
        {
            if (study != null) study.OnTaskOrStateChanged -= HandleStudyChanged;
        }

        void HandleStudyChanged()
        {
            if (cameraTool == null) return;
            if (selectedIndex >= cameraTool.Cameras.Count)
            {
                selectedIndex = cameraTool.Cameras.Count - 1;
                if (selectedIndex < 0 && insideCamera) ExitCameraView();
            }
            UpdatePreviewCameras();
        }

        void Update()
        {
            HandleKeyboardShortcuts();
            HandleNavigationAndAiming();
            HandleMousePick();
            UpdatePreviewCameras();
        }

        void HandleKeyboardShortcuts()
        {
            var kb = Keyboard.current;
            if (kb == null) return;

            if (kb.fKey.wasPressedThisFrame) PlaceCameraAtView();
            if (kb.tabKey.wasPressedThisFrame) ToggleEnterCamera();
            if (kb.escapeKey.wasPressedThisFrame && insideCamera) ExitCameraView();
            if (kb.rKey.wasPressedThisFrame && !insideCamera) ResetViewToSpawn();
            if (kb.zKey.wasPressedThisFrame) UndoLast();
            if (kb.deleteKey.wasPressedThisFrame || kb.backspaceKey.wasPressedThisFrame) DeleteSelected();

            // Number keys 1..9 select camera directly.
            Key[] digits = { Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5, Key.Digit6, Key.Digit7, Key.Digit8, Key.Digit9 };
            for (int i = 0; i < digits.Length; i++)
            {
                if (kb[digits[i]].wasPressedThisFrame)
                    SelectCamera(i);
            }
        }

        void HandleNavigationAndAiming()
        {
            if (mainCamera == null) return;
            var kb = Keyboard.current;
            var mouse = Mouse.current;

            bool uiHover = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();

            if (mouse != null && !uiHover)
            {
                float scroll = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scroll) > 0.01f)
                    flySpeed = Mathf.Clamp(flySpeed * (scroll > 0f ? 1.15f : 0.87f), 0.35f, 10f);
            }

            bool fine = kb != null && (kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed);
            float precision = fine ? 0.22f : (insideCamera ? 0.55f : 1.0f);

            bool movedOrTurned = false;

            if (mouse != null && mouse.rightButton.isPressed)
            {
                Vector2 delta = mouse.delta.ReadValue();
                if (delta.sqrMagnitude > 1e-6f)
                {
                    float sens = lookSensitivity * (fine ? 0.35f : 1f);
                    yaw += delta.x * sens;
                    pitch = Mathf.Clamp(pitch - delta.y * sens, -85f, 85f);
                    movedOrTurned = true;
                }
            }

            Vector3 moveLocal = Vector3.zero;
            if (kb != null)
            {
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) moveLocal.z += 1f;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) moveLocal.z -= 1f;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) moveLocal.x += 1f;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) moveLocal.x -= 1f;
                if (kb.eKey.isPressed || kb.spaceKey.isPressed) moveLocal.y += 1f;
                if (kb.qKey.isPressed || kb.cKey.isPressed) moveLocal.y -= 1f;
            }

            Quaternion rot = Quaternion.Euler(pitch, yaw, 0f);
            Vector3 worldDelta = Vector3.zero;
            if (moveLocal.sqrMagnitude > 1e-6f)
            {
                Vector3 fwd = rot * Vector3.forward;
                Vector3 right = rot * Vector3.right;
                worldDelta = (fwd * moveLocal.z + right * moveLocal.x + Vector3.up * moveLocal.y).normalized
                             * (flySpeed * precision * Time.deltaTime);
                movedOrTurned = true;
            }

            if (insideCamera && SelectedCamera != null)
            {
                if (movedOrTurned)
                {
                    SelectedCamera.transform.position += worldDelta;
                    SelectedCamera.transform.rotation = PathCamera.Level(rot);
                    cameraTool?.RefreshPathNow();
                }
                SyncMainCameraToSelectedLens();
            }
            else
            {
                mainCamera.transform.position += worldDelta;
                mainCamera.transform.rotation = rot;
            }
        }

        void HandleMousePick()
        {
            if (insideCamera || mainCamera == null || cameraTool == null) return;
            var mouse = Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame) return;
            if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject()) return;

            Ray ray = mainCamera.ScreenPointToRay(mouse.position.ReadValue());
            if (Physics.Raycast(ray, out RaycastHit hit, 100f))
            {
                var pc = hit.collider.GetComponentInParent<PathCamera>();
                if (pc != null)
                {
                    for (int i = 0; i < cameraTool.Cameras.Count; i++)
                    {
                        if (cameraTool.Cameras[i] == pc)
                        {
                            SelectCamera(i);
                            break;
                        }
                    }
                }
            }
        }

        public void ResetViewToSpawn()
        {
            if (insideCamera) ExitCameraView();
            if (mainCamera == null) return;
            mainCamera.transform.position = spawnPosition;
            yaw = spawnEuler.y;
            pitch = spawnEuler.x;
            mainCamera.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
        }

        public void PlaceCameraAtView()
        {
            if (cameraTool == null || mainCamera == null) return;

            if (insideCamera)
            {
                ExitCameraView();
                return;
            }

            Vector3 pos = mainCamera.transform.position;
            Quaternion rot = PathCamera.Level(mainCamera.transform.rotation);

            // Task 1 uses strictly 1 camera: pressing F repositions Camera 1 cleanly.
            if (study != null && study.activeTask == StudyTaskKind.Task1_SingleFraming && cameraTool.Cameras.Count >= 1)
            {
                cameraTool.Cameras[0].transform.SetPositionAndRotation(pos, rot);
                cameraTool.RefreshPathNow();
                SelectCamera(0);
                study.NotifyCameraEdit();
                hud?.ShowToast("Updated Camera 1 pose.", 1.8f);
                return;
            }

            var cam = cameraTool.AddCameraAt(pos, rot, grabbable: false);
            TargetCameraGhost.EnsureViewfinderBrackets(cam, study != null && study.activeTask == StudyTaskKind.Task2_GuidedPath);
            cameraTool.RefreshPathNow();
            SelectCamera(cameraTool.Cameras.Count - 1);
            study?.NotifyCameraPlacement();
        }

        public void SelectCamera(int index)
        {
            if (cameraTool == null || index < 0 || index >= cameraTool.Cameras.Count) return;
            selectedIndex = index;
            if (study != null) study.FocusedCameraIndex = selectedIndex;
            if (insideCamera)
            {
                var cam = SelectedCamera;
                if (cam != null)
                {
                    ReadYawPitch(cam.transform.rotation);
                    SyncMainCameraToSelectedLens();
                }
            }
            UpdatePreviewCameras();
        }

        public void ToggleEnterCamera()
        {
            if (insideCamera) ExitCameraView();
            else EnterCameraView();
        }

        public void EnterCameraView()
        {
            if (mainCamera == null) return;
            if (SelectedCamera == null && cameraTool != null && cameraTool.Cameras.Count > 0)
                selectedIndex = cameraTool.Cameras.Count - 1;
            if (SelectedCamera == null)
            {
                hud?.ShowToast("Place a camera first (press F).", 2.0f);
                return;
            }

            savedFreePos = mainCamera.transform.position;
            savedFreeYaw = yaw;
            savedFreePitch = pitch;

            insideCamera = true;
            if (study != null)
            {
                study.FocusedCameraIndex = selectedIndex;
                study.NotifyEnterCamera();
            }

            ReadYawPitch(SelectedCamera.transform.rotation);
            int uiLayer = LayerMask.NameToLayer("UI");
            int uiMask = uiLayer >= 0 ? (1 << uiLayer) : 0;
            mainCamera.fieldOfView = PathCamera.VerticalFov;
            mainCamera.cullingMask = SceneLayers.PreviewMask | uiMask; // scene + red/green alignment rectangle + Desktop HUD
            SyncMainCameraToSelectedLens();
            UpdatePreviewCameras();
        }

        public void ExitCameraView()
        {
            if (!insideCamera) return;
            insideCamera = false;
            if (mainCamera != null)
            {
                mainCamera.cullingMask = fullWorldCullingMask;
                if (SelectedCamera != null)
                {
                    // Step neatly back behind the edited camera so user sees it in 3D context.
                    Vector3 back = SelectedCamera.transform.position - SelectedCamera.transform.forward * 1.15f + Vector3.up * 0.25f;
                    mainCamera.transform.position = back;
                    Quaternion look = Quaternion.LookRotation((SelectedCamera.transform.position - back).normalized, Vector3.up);
                    ReadYawPitch(look);
                    mainCamera.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
                }
                else
                {
                    mainCamera.transform.position = savedFreePos;
                    yaw = savedFreeYaw;
                    pitch = savedFreePitch;
                    mainCamera.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
                }
            }
            UpdatePreviewCameras();
        }

        public void UndoLast()
        {
            if (cameraTool == null || cameraTool.Cameras.Count == 0) return;
            if (insideCamera) ExitCameraView();
            cameraTool.Undo();
            study?.NotifyUndo();
            selectedIndex = Mathf.Min(selectedIndex, cameraTool.Cameras.Count - 1);
            if (study != null) study.FocusedCameraIndex = selectedIndex;
        }

        public void DeleteSelected()
        {
            if (cameraTool == null || selectedIndex < 0 || selectedIndex >= cameraTool.Cameras.Count) return;
            if (insideCamera) ExitCameraView();
            cameraTool.RemoveCameraAt(selectedIndex);
            study?.NotifyUndo();
            selectedIndex = Mathf.Min(selectedIndex, cameraTool.Cameras.Count - 1);
            if (study != null) study.FocusedCameraIndex = selectedIndex;
        }

        void SyncMainCameraToSelectedLens()
        {
            var cam = SelectedCamera;
            if (cam == null || mainCamera == null) return;
            // Match PathCamera's Preview Camera localPosition (0, 0, 0.06) so the 84% alignment rectangle aligns identically.
            mainCamera.transform.SetPositionAndRotation(
                cam.transform.TransformPoint(new Vector3(0f, 0f, 0.06f)),
                cam.transform.rotation);
        }

        void UpdatePreviewCameras()
        {
            if (cameraTool == null) return;
            for (int i = 0; i < cameraTool.Cameras.Count; i++)
            {
                var c = cameraTool.Cameras[i];
                if (c == null) continue;
                bool activePreview = !insideCamera && i == selectedIndex;
                c.SetPreview(activePreview);
            }
        }

        void ReadYawPitch(Quaternion q)
        {
            Vector3 f = (q * Vector3.forward).normalized;
            yaw = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
            pitch = -Mathf.Asin(Mathf.Clamp(f.y, -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>Helper for EditMode screenshot generation to configure exact free-fly or inside-camera state.</summary>
        public void SetEditorialViewForCapture(Vector3 freePos, Vector3 freeLookAt, int selectIdx, bool enterCam)
        {
            if (mainCamera == null) mainCamera = Camera.main;
            int uiLayer = LayerMask.NameToLayer("UI");
            int uiMask = uiLayer >= 0 ? (1 << uiLayer) : 0;
            fullWorldCullingMask = ~0;

            selectedIndex = selectIdx;
            if (study != null) study.FocusedCameraIndex = selectIdx;

            if (enterCam && SelectedCamera != null)
            {
                insideCamera = true;
                mainCamera.fieldOfView = PathCamera.VerticalFov;
                mainCamera.cullingMask = SceneLayers.PreviewMask | uiMask;
                SyncMainCameraToSelectedLens();
            }
            else
            {
                insideCamera = false;
                mainCamera.fieldOfView = PathCamera.VerticalFov;
                mainCamera.cullingMask = fullWorldCullingMask;
                mainCamera.transform.position = freePos;
                mainCamera.transform.rotation = Quaternion.LookRotation((freeLookAt - freePos).normalized, Vector3.up);
                ReadYawPitch(mainCamera.transform.rotation);
            }
            UpdatePreviewCameras();
            study?.EvaluateNow();
            if (!insideCamera && SelectedCamera != null)
                SelectedCamera.RenderPreviewNow();
            hud?.BuildIfNeeded();
            hud?.RefreshUI();
            hud?.ForceRebuildForCapture();
        }
    }
}
