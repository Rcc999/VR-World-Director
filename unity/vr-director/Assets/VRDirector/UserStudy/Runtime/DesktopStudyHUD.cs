using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace VRDirector.UserStudy
{
    /// <summary>
    /// Modern dark-studio uGUI HUD for the Desktop baseline editor.
    /// Uses a ScreenSpaceCamera Canvas directly attached to <see cref="mainCamera"/> at a tight
    /// planeDistance (0.03 m, just past the 0.02 m near clip plane) so it renders reliably in
    /// Play Mode, Standalone Desktop builds, and single-camera batchmode screenshots without
    /// ever depth-clipping against 3D world geometry.
    /// </summary>
    public class DesktopStudyHUD : MonoBehaviour
    {
        public DesktopDirectorController controller;
        public StudyManager study;
        public Camera mainCamera;
        public TMP_FontAsset font;

        Canvas canvas;

        // Top bar
        TextMeshProUGUI badgeText;
        TextMeshProUGUI taskTitleText;
        TextMeshProUGUI timerText;
        TextMeshProUGUI progressText;
        Image progressBadgeBg;
        TextMeshProUGUI switchTaskBtnLabel;
        TextMeshProUGUI submitBtnLabel;

        // Left sidebar
        GameObject leftSidebarGo;
        RectTransform camListContainer;
        readonly List<GameObject> camRowPool = new();
        TextMeshProUGUI enterCamBtnLabel;
        TextMeshProUGUI speedReadoutText;

        // Bottom-right previews (Free-Fly mode)
        GameObject previewDock;
        GameObject referenceCard;
        RawImage referenceRawImage;
        GameObject viewfinderCard;
        RawImage viewfinderRawImage;
        TextMeshProUGUI viewfinderCaption;
        GameObject pipBracketsRoot;

        // Full-screen Enter-Camera overlay
        GameObject enterOverlayRoot;
        RectTransform enterBracketsRoot;
        readonly List<Image> enterBracketImages = new();
        TextMeshProUGUI enterBannerTitle;
        TextMeshProUGUI enterStatusPillText;
        Image enterStatusPillBg;

        // Toast notification
        GameObject toastGo;
        TextMeshProUGUI toastText;
        float toastUntil = -1f;

        static readonly Color PanelBg = new(0.06f, 0.07f, 0.10f, 0.86f);
        static readonly Color CardBg = new(0.10f, 0.12f, 0.17f, 0.92f);
        static readonly Color AccentBlue = new(0.16f, 0.56f, 0.98f, 1.0f);
        static readonly Color AccentGreen = new(0.12f, 0.84f, 0.42f, 1.0f);
        static readonly Color AccentRed = new(0.95f, 0.25f, 0.27f, 1.0f);
        static readonly Color AccentAmber = new(0.96f, 0.68f, 0.16f, 1.0f);
        static readonly Color MutedText = new(0.74f, 0.78f, 0.86f, 1.0f);

        public void BuildIfNeeded()
        {
            if (canvas != null) return;
            if (mainCamera == null) mainCamera = Camera.main;
            if (study == null) study = FindFirstObjectByType<StudyManager>();
            if (controller == null) controller = FindFirstObjectByType<DesktopDirectorController>();

            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer < 0) uiLayer = 5;

            var canvasGo = new GameObject("Desktop Study Canvas");
            canvasGo.transform.SetParent(transform, false);
            canvasGo.layer = uiLayer;
            canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = mainCamera;
            canvas.planeDistance = 0.08f;
            canvas.pixelPerfect = false;
            canvas.sortingOrder = 100;

            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            canvasGo.AddComponent<GraphicRaycaster>();

            BuildEnterCameraOverlay(canvasGo.transform);
            BuildTopBar(canvasGo.transform);
            BuildLeftSidebar(canvasGo.transform);
            BuildPreviewDock(canvasGo.transform);
            BuildToast(canvasGo.transform);

            SceneLayers.SetLayerRecursively(canvasGo, uiLayer);
        }

        void BuildTopBar(Transform root)
        {
            var bar = CreatePanel("Top Bar", root, new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, 0f), new Vector2(0f, 68f), PanelBg);

            // Mode & Scene pill (left)
            var modePill = CreatePanel("Mode Pill", bar.transform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(18f, 0f), new Vector2(250f, 40f), AccentBlue);
            badgeText = CreateText("Badge", modePill.transform, "DESKTOP  ·  RUIN", 19f, FontStyles.Bold,
                Color.white, TextAlignmentOptions.Center);
            StretchFull(badgeText.rectTransform);

            // Task Title
            taskTitleText = CreateText("Task Title", bar.transform, "TASK 2 · GUIDED CAMERA PATH FITTING",
                22f, FontStyles.Bold, Color.white, TextAlignmentOptions.Left);
            SetRect(taskTitleText.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(288f, 0f), new Vector2(560f, 44f));

            // Timer
            timerText = CreateText("Timer", bar.transform, "00:00.0", 24f, FontStyles.Bold,
                new Color(0.86f, 0.94f, 1f), TextAlignmentOptions.Center);
            SetRect(timerText.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), new Vector2(70f, 0f), new Vector2(140f, 40f));

            // Progress badge
            var progPanel = CreatePanel("Progress Badge", bar.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(160f, 0f), new Vector2(215f, 40f), new Color(0.75f, 0.18f, 0.20f, 0.95f));
            progressBadgeBg = progPanel.GetComponent<Image>();
            progressText = CreateText("Progress Text", progPanel.transform, "0 / 4 MATCHED", 18f, FontStyles.Bold,
                Color.white, TextAlignmentOptions.Center);
            StretchFull(progressText.rectTransform);

            // Right buttons: Switch Task | Reset | Submit
            switchTaskBtnLabel = CreateButton("Switch Task Btn", bar.transform, "Switch to Task 1",
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-340f, 0f), new Vector2(175f, 40f), CardBg, () =>
                {
                    if (study == null) return;
                    controller?.ExitCameraView();
                    var next = study.activeTask == StudyTaskKind.Task1_SingleFraming
                        ? StudyTaskKind.Task2_GuidedPath
                        : StudyTaskKind.Task1_SingleFraming;
                    study.SetTask(next);
                });

            CreateButton("Reset Trial Btn", bar.transform, "Reset Trial",
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-190f, 0f), new Vector2(138f, 40f), CardBg, () =>
                {
                    controller?.ExitCameraView();
                    study?.ResetTrial();
                    ShowToast("Trial reset.");
                });

            submitBtnLabel = CreateButton("Submit Trial Btn", bar.transform, "Submit Trial",
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-18f, 0f), new Vector2(160f, 40f), AccentGreen, () =>
                {
                    if (study == null) return;
                    var log = study.SubmitTrial();
                    ShowToast($"Submitted! Time {log.durationSeconds:F1}s | {log.matchedCount}/{log.targetCount} matched");
                });
        }

        void BuildLeftSidebar(Transform root)
        {
            var side = CreatePanel("Left Sidebar", root, new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(0f, 1f), new Vector2(18f, -86f), new Vector2(304f, 650f), PanelBg);
            leftSidebarGo = side;

            var hdr = CreateText("Cameras Hdr", side.transform, "CAMERAS & CONTROLS", 15f, FontStyles.Bold,
                MutedText, TextAlignmentOptions.Left);
            SetRect(hdr.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -14f), new Vector2(-28f, 24f));

            // Primary action buttons
            CreateButton("Place Cam Btn", side.transform, "+ Place Camera  [F]",
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -48f), new Vector2(272f, 40f), AccentBlue, () => controller?.PlaceCameraAtView());

            enterCamBtnLabel = CreateButton("Enter Cam Btn", side.transform, "Enter Camera POV  [Tab]",
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -96f), new Vector2(272f, 40f), new Color(0.24f, 0.28f, 0.38f, 1f),
                () => controller?.ToggleEnterCamera());

            // Row: Undo | Delete | Reset View
            CreateButton("Undo Btn", side.transform, "Undo [Z]",
                new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(16f, -144f), new Vector2(86f, 34f), CardBg, () => controller?.UndoLast());

            CreateButton("Delete Btn", side.transform, "Del",
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -144f), new Vector2(80f, 34f), CardBg, () => controller?.DeleteSelected());

            CreateButton("Reset View Btn", side.transform, "Spawn [R]",
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(-16f, -144f), new Vector2(92f, 34f), CardBg, () => controller?.ResetViewToSpawn());

            // Camera list section
            var listHdr = CreateText("List Hdr", side.transform, "KEYFRAME LIST", 14f, FontStyles.Bold,
                MutedText, TextAlignmentOptions.Left);
            SetRect(listHdr.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -194f), new Vector2(-28f, 22f));

            var listGo = new GameObject("Camera List");
            listGo.transform.SetParent(side.transform, false);
            camListContainer = listGo.AddComponent<RectTransform>();
            SetRect(camListContainer, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -222f), new Vector2(272f, 250f));

            // Controls cheat-sheet at bottom of sidebar
            var guideBg = CreatePanel("Controls Box", side.transform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 16f), new Vector2(272f, 156f), CardBg);

            speedReadoutText = CreateText("Controls Text", guideBg.transform, "", 14f, FontStyles.Normal,
                new Color(0.86f, 0.90f, 0.96f), TextAlignmentOptions.TopLeft);
            SetRect(speedReadoutText.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(248f, 136f));
        }

        void BuildPreviewDock(Transform root)
        {
            previewDock = new GameObject("Preview Dock");
            previewDock.transform.SetParent(root, false);
            var dockRt = previewDock.AddComponent<RectTransform>();
            SetRect(dockRt, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f),
                new Vector2(-18f, 18f), new Vector2(900f, 300f));

            // Selected camera live viewfinder PiP (bottom-right)
            viewfinderCard = CreatePanel("Viewfinder Card", previewDock.transform,
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f),
                new Vector2(0f, 0f), new Vector2(436f, 286f), PanelBg);

            viewfinderCaption = CreateText("VF Caption", viewfinderCard.transform, "CAMERA VIEWFINDER (60 deg · 16:9)",
                14f, FontStyles.Bold, new Color(0.65f, 0.86f, 1f), TextAlignmentOptions.Left);
            SetRect(viewfinderCaption.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -10f), new Vector2(-24f, 24f));

            var vfImgGo = new GameObject("VF RawImage");
            vfImgGo.transform.SetParent(viewfinderCard.transform, false);
            viewfinderRawImage = vfImgGo.AddComponent<RawImage>();
            viewfinderRawImage.color = Color.white;
            SetRect(viewfinderRawImage.rectTransform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 12f), new Vector2(412f, 232f));

            // 84% alignment corner brackets over PiP viewfinder (shown in Task 2)
            pipBracketsRoot = CreateAlignmentBrackets("PiP Brackets", viewfinderRawImage.rectTransform,
                412f, 232f, 3f, 24f, new Color(1f, 1f, 1f, 0.85f), out _);

            // Reference Shot card (shown side-by-side to the left of Viewfinder in Task 1)
            referenceCard = CreatePanel("Reference Card", previewDock.transform,
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f),
                new Vector2(-452f, 0f), new Vector2(436f, 286f), PanelBg);

            var refCap = CreateText("Ref Caption", referenceCard.transform, "TARGET REFERENCE SHOT (MATCH THIS)",
                14f, FontStyles.Bold, AccentAmber, TextAlignmentOptions.Left);
            SetRect(refCap.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -10f), new Vector2(-24f, 24f));

            var refImgGo = new GameObject("Ref RawImage");
            refImgGo.transform.SetParent(referenceCard.transform, false);
            referenceRawImage = refImgGo.AddComponent<RawImage>();
            referenceRawImage.color = Color.white;
            SetRect(referenceRawImage.rectTransform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 12f), new Vector2(412f, 232f));
        }

        void BuildEnterCameraOverlay(Transform root)
        {
            enterOverlayRoot = new GameObject("Enter Camera Overlay");
            enterOverlayRoot.transform.SetParent(root, false);
            var rt = enterOverlayRoot.AddComponent<RectTransform>();
            StretchFull(rt);

            // Full-screen 84% white corner brackets + center reticle matching TargetCameraGhost.AlignmentFillRatio
            var brackets = CreateAlignmentBrackets("Full Viewfinder Brackets", rt,
                1920f, 1080f, 4.5f, 72f, new Color(1f, 1f, 1f, 0.90f), out var imgs);
            enterBracketsRoot = brackets.GetComponent<RectTransform>();
            enterBracketImages.Clear();
            enterBracketImages.AddRange(imgs);

            // Bottom center status bar while inside camera POV
            var banner = CreatePanel("Enter POV Banner", enterOverlayRoot.transform,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0f, 22f), new Vector2(760f, 62f), PanelBg);

            enterBannerTitle = CreateText("POV Title", banner.transform,
                "INSIDE CAMERA 1  ·  WASD/QE: Move  ·  RMB: Aim  ·  Shift: Fine  ·  Tab: Exit",
                17f, FontStyles.Bold, Color.white, TextAlignmentOptions.Left);
            SetRect(enterBannerTitle.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(20f, 0f), new Vector2(530f, 40f));

            var pill = CreatePanel("POV Match Pill", banner.transform,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-14f, 0f), new Vector2(185f, 38f), AccentRed);
            enterStatusPillBg = pill.GetComponent<Image>();
            enterStatusPillText = CreateText("POV Match Text", pill.transform, "ALIGNING",
                17f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
            StretchFull(enterStatusPillText.rectTransform);

            enterOverlayRoot.SetActive(false);
        }

        void BuildToast(Transform root)
        {
            toastGo = CreatePanel("Toast", root, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -84f), new Vector2(620f, 44f), new Color(0.08f, 0.45f, 0.24f, 0.95f));
            toastText = CreateText("Toast Text", toastGo.transform, "", 18f, FontStyles.Bold,
                Color.white, TextAlignmentOptions.Center);
            StretchFull(toastText.rectTransform);
            toastGo.SetActive(false);
        }

        public void ShowToast(string msg, float seconds = 3.5f)
        {
            if (toastGo == null) return;
            toastText.text = msg;
            toastGo.SetActive(true);
            toastUntil = Time.time + seconds;
        }

        void LateUpdate()
        {
            RefreshUI();
        }

        public void RefreshUI()
        {
            if (canvas == null || study == null || controller == null) return;

            bool isTask1 = study.activeTask == StudyTaskKind.Task1_SingleFraming;
            bool inCam = controller.IsInsideCamera;
            var cams = controller.CameraTool != null ? controller.CameraTool.Cameras : Array.Empty<PathCamera>();

            badgeText.text = $"DESKTOP  ·  {study.sceneKey.ToUpperInvariant()}";
            taskTitleText.text = isTask1
                ? "TASK 1  ·  REFERENCE FRAMING (1 CAMERA)"
                : "TASK 2  ·  GUIDED PATH FITTING (RED -> GREEN)";

            int min = Mathf.FloorToInt(study.ElapsedSeconds / 60f);
            float sec = study.ElapsedSeconds - min * 60f;
            timerText.text = $"{min:00}:{sec:00.0}";

            if (isTask1)
            {
                progressText.text = $"{cams.Count} / 1 CAMERA";
                progressBadgeBg.color = cams.Count >= 1 ? AccentBlue : new Color(0.28f, 0.32f, 0.42f, 0.95f);
                switchTaskBtnLabel.text = "Switch to Task 2";
            }
            else
            {
                progressText.text = $"{study.MatchedCount} / {study.TargetCount} MATCHED";
                progressBadgeBg.color = study.AllTargetsMatched ? AccentGreen : new Color(0.76f, 0.18f, 0.20f, 0.95f);
                switchTaskBtnLabel.text = "Switch to Task 1";
            }

            enterCamBtnLabel.text = inCam
                ? $"Exit Camera {controller.SelectedIndex + 1}  [Tab]"
                : controller.SelectedIndex >= 0
                    ? $"Enter Camera {controller.SelectedIndex + 1}  [Tab]"
                    : "Enter Camera POV  [Tab]";

            speedReadoutText.text =
                $"Speed: {controller.FlySpeed:F1} m/s  (Scroll)\n" +
                "• RMB + Drag : Look / Aim\n" +
                "• WASD / Arrows : Move\n" +
                "• E / Q : Fly Up / Down\n" +
                "• Shift : Fine Precision (0.25x)\n" +
                "• F : Place   |   Tab : Enter Cam\n" +
                "• 1-9 or Click : Select Camera";

            RebuildCameraRows(cams, isTask1);

            // Hide left sidebar while inside camera POV so the 84% alignment frame is 100% unobstructed.
            if (leftSidebarGo != null) leftSidebarGo.SetActive(!inCam);

            // Enter-Camera full-screen alignment overlay
            enterOverlayRoot.SetActive(inCam);
            if (inCam)
            {
                int idx = controller.SelectedIndex;
                enterBracketsRoot.gameObject.SetActive(!isTask1);
                if (!isTask1 && idx >= 0 && idx < study.Evaluations.Count)
                {
                    var eval = study.Evaluations[idx];
                    bool ok = eval.isMatched;
                    enterStatusPillBg.color = ok ? AccentGreen : AccentRed;
                    enterStatusPillText.text = ok
                        ? $"MATCHED ({eval.posErrCm:F1}cm, {eval.angleErrDeg:F1}°)"
                        : $"ALIGNING ({eval.posErrCm:F1}cm, {eval.angleErrDeg:F1}°)";
                    Color bracketCol = ok ? new Color(0.18f, 0.98f, 0.50f, 0.95f) : new Color(1f, 1f, 1f, 0.90f);
                    foreach (var img in enterBracketImages) img.color = bracketCol;
                }
                else
                {
                    enterStatusPillBg.color = AccentBlue;
                    enterStatusPillText.text = "LIVE LENS (60°)";
                }
                enterBannerTitle.text = $"INSIDE CAMERA {idx + 1}  ·  WASD/QE Move  ·  RMB Aim  ·  Shift Fine  ·  Tab Exit";
            }

            // Bottom-right preview dock
            bool showRef = isTask1 && study.task1ReferenceImage != null;
            bool showVf = !inCam && controller.SelectedCamera != null;
            previewDock.SetActive(showRef || showVf);

            if (showRef)
            {
                referenceCard.SetActive(true);
                referenceRawImage.texture = study.task1ReferenceImage;
                var rt = referenceCard.GetComponent<RectTransform>();
                rt.anchoredPosition = showVf ? new Vector2(-452f, 0f) : new Vector2(0f, 0f);
            }
            else
            {
                referenceCard.SetActive(false);
            }

            if (showVf)
            {
                viewfinderCard.SetActive(true);
                var sel = controller.SelectedCamera;
                viewfinderRawImage.texture = sel.PreviewTexture;
                pipBracketsRoot.SetActive(!isTask1);

                int idx = controller.SelectedIndex;
                if (!isTask1 && idx >= 0 && idx < study.Evaluations.Count)
                {
                    var ev = study.Evaluations[idx];
                    viewfinderCaption.text = ev.isMatched
                        ? $"CAM {idx + 1} VIEWFINDER  ·  MATCHED ({ev.posErrCm:F1} cm, {ev.angleErrDeg:F1}°)"
                        : $"CAM {idx + 1} VIEWFINDER  ·  {ev.posErrCm:F1} cm, {ev.angleErrDeg:F1}°";
                    viewfinderCaption.color = ev.isMatched ? AccentGreen : new Color(1f, 0.55f, 0.52f);
                }
                else
                {
                    viewfinderCaption.text = $"CAMERA {idx + 1} LIVE VIEWFINDER (60° · 16:9)";
                    viewfinderCaption.color = new Color(0.65f, 0.86f, 1f);
                }
            }
            else
            {
                viewfinderCard.SetActive(false);
            }

            if (toastGo != null && toastGo.activeSelf && Time.time > toastUntil)
                toastGo.SetActive(false);

            if (!Application.isPlaying)
                ForceRebuildForCapture();
        }

        /// <summary>Ensures Canvas layout and all TMP meshes are built when capturing in EditMode.</summary>
        public void ForceRebuildForCapture()
        {
            if (canvas == null) return;
            canvas.worldCamera = mainCamera;
            Canvas.ForceUpdateCanvases();
            foreach (var tmp in canvas.GetComponentsInChildren<TextMeshProUGUI>(false))
            {
                tmp.ForceMeshUpdate(true, true);
                tmp.Rebuild(CanvasUpdate.PreRender);
            }
            Canvas.ForceUpdateCanvases();
        }

        void RebuildCameraRows(IReadOnlyList<PathCamera> cams, bool isTask1)
        {
            int count = isTask1 ? Mathf.Max(1, cams.Count) : Mathf.Max(study.TargetCount, cams.Count);
            while (camRowPool.Count < count)
            {
                int rowIndex = camRowPool.Count;
                var row = CreatePanel($"CamRow_{rowIndex}", camListContainer,
                    new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                    new Vector2(0f, -rowIndex * 46f), new Vector2(272f, 40f), CardBg);
                var btn = row.AddComponent<Button>();
                btn.targetGraphic = row.GetComponent<Image>();
                int captured = rowIndex;
                btn.onClick.AddListener(() => controller?.SelectCamera(captured));

                var dot = CreatePanel("Dot", row.transform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                    new Vector2(0f, 0.5f), new Vector2(14f, 0f), new Vector2(14f, 14f), AccentRed);
                dot.GetComponent<Image>().raycastTarget = false;

                var lbl = CreateText("Label", row.transform, "", 16f, FontStyles.Bold, Color.white, TextAlignmentOptions.Left);
                SetRect(lbl.rectTransform, new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f),
                    new Vector2(16f, 0f), new Vector2(-46f, 34f));
                lbl.raycastTarget = false;

                camRowPool.Add(row);
            }

            for (int i = 0; i < camRowPool.Count; i++)
            {
                bool active = i < count;
                camRowPool[i].SetActive(active);
                if (!active) continue;

                var bg = camRowPool[i].GetComponent<Image>();
                var dotImg = camRowPool[i].transform.Find("Dot").GetComponent<Image>();
                var lbl = camRowPool[i].transform.Find("Label").GetComponent<TextMeshProUGUI>();

                bool placed = i < cams.Count;
                bool selected = i == controller.SelectedIndex;
                bg.color = selected ? new Color(0.18f, 0.34f, 0.56f, 0.98f) : CardBg;

                if (isTask1)
                {
                    dotImg.color = placed ? AccentBlue : new Color(0.42f, 0.46f, 0.54f);
                    lbl.text = placed ? "Camera 1  (Placed)" : "Camera 1  (Press F to place)";
                }
                else
                {
                    bool hasEval = i < study.Evaluations.Count && study.Evaluations[i].hasSubmission;
                    bool matched = hasEval && study.Evaluations[i].isMatched;
                    dotImg.color = matched ? AccentGreen : placed ? AccentAmber : AccentRed;
                    if (matched)
                        lbl.text = $"Cam {i + 1}  ·  MATCHED ({study.Evaluations[i].posErrCm:F1}cm)";
                    else if (hasEval)
                        lbl.text = $"Cam {i + 1}  ·  {study.Evaluations[i].posErrCm:F1}cm, {study.Evaluations[i].angleErrDeg:F1}°";
                    else
                        lbl.text = $"Target {i + 1}  ·  Not placed";
                }
            }
        }

        // --- UI helpers -------------------------------------------------------

        static GameObject CreateAlignmentBrackets(
            string name, Transform parent, float refW, float refH,
            float thickness, float armLen, Color color, out List<Image> outImages)
        {
            outImages = new List<Image>();
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            var rt = root.AddComponent<RectTransform>();
            StretchFull(rt);

            float halfW = refW * 0.5f * TargetCameraGhost.AlignmentFillRatio;
            float halfH = refH * 0.5f * TargetCameraGhost.AlignmentFillRatio;

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    var hImg = CreateUiBox(root.transform, $"H_{sx}_{sy}",
                        new Vector2(sx * (halfW - armLen * 0.5f), sy * halfH), new Vector2(armLen, thickness), color);
                    var vImg = CreateUiBox(root.transform, $"V_{sx}_{sy}",
                        new Vector2(sx * halfW, sy * (halfH - armLen * 0.5f)), new Vector2(thickness, armLen), color);
                    outImages.Add(hImg);
                    outImages.Add(vImg);
                }
            }
            // Subtle center crosshair
            outImages.Add(CreateUiBox(root.transform, "CenterH", Vector2.zero, new Vector2(armLen * 0.35f, thickness * 0.75f), color));
            outImages.Add(CreateUiBox(root.transform, "CenterV", Vector2.zero, new Vector2(thickness * 0.75f, armLen * 0.35f), color));
            return root;
        }

        static Image CreateUiBox(Transform parent, string name, Vector2 pos, Vector2 size, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            SetRect(img.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), pos, size);
            return img;
        }

        GameObject CreatePanel(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax,
                               Vector2 pivot, Vector2 anchoredPos, Vector2 size, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            img.color = color;
            SetRect(img.rectTransform, anchorMin, anchorMax, pivot, anchoredPos, size);
            return go;
        }

        TextMeshProUGUI CreateText(string name, Transform parent, string text, float size,
                                   FontStyles style, Color color, TextAlignmentOptions align)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var tmp = go.AddComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;
            tmp.text = text;
            tmp.fontSize = size;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = align;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            return tmp;
        }

        TextMeshProUGUI CreateButton(string name, Transform parent, string label,
                                     Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot,
                                     Vector2 pos, Vector2 size, Color bgColor, Action onClick)
        {
            var panel = CreatePanel(name, parent, anchorMin, anchorMax, pivot, pos, size, bgColor);
            var btn = panel.AddComponent<Button>();
            btn.targetGraphic = panel.GetComponent<Image>();
            var colors = btn.colors;
            colors.highlightedColor = new Color(1.15f, 1.15f, 1.15f, 1f);
            colors.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            btn.colors = colors;
            if (onClick != null) btn.onClick.AddListener(() => onClick());

            var txt = CreateText("Text", panel.transform, label, 16f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
            txt.raycastTarget = false;
            StretchFull(txt.rectTransform);
            return txt;
        }

        static void SetRect(RectTransform rt, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
        }

        static void StretchFull(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }
    }
}
