using System.Collections.Generic;
using MixedReality.Toolkit.UX;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRDirector
{
    /// <summary>
    /// Per-camera Precision Framing HUD anchored near each placed 1:1 <see cref="PathCamera"/>:
    /// - When collapsed: shows a compact high-contrast "[ ] Precise" toggle button right beside
    ///   the camera, always facing the viewer horizontally.
    /// - When toggled ON (one camera open at a time): locks a rock-steady HUD around the camera's
    ///   current pose containing:
    ///     * Top center: large 16:9 live view of the current camera with rule-of-thirds guides
    ///     * Top right: "[x] Precise view" toggle button to close
    ///     * Left bank: 3 sliders (X, Y, Z) for fine local position offsets (±0.5 m) + live readouts
    ///     * Right bank: 3 sliders (Yaw, Pitch, Roll) for fine orientation offsets (±45°) + live readouts
    ///   While open, the camera also displays its RGB local axis triad so X / Y / Z directions are obvious.
    /// </summary>
    public class CameraPreciseView : MonoBehaviour
    {
        public const float PosRangeMeters = 0.50f;
        public const float RotRangeDegrees = 45f;

        public static CameraPreciseView ActiveExpanded { get; private set; }

        public bool IsExpanded { get; private set; }
        public PathCamera TargetCamera => target;

        static readonly Color PanelBg = new(0.04f, 0.05f, 0.08f, 1f);
        static readonly Color PanelBorder = new(0.18f, 0.24f, 0.34f, 1f);
        static readonly Color ToggleIdleRim = new(1.00f, 0.42f, 0.06f, 1f);
        static readonly Color ToggleActiveRim = new(0.24f, 0.90f, 0.56f, 1f);
        static readonly Color TrackDark = new(0.14f, 0.17f, 0.23f, 1f);

        static readonly Vector3 CollapsedToggleLocalPos = new(0.165f, 0.095f, 0f);
        static readonly Vector3 ExpandedToggleLocalPos = new(0.37f, 0.345f, 0f);

        struct SliderRow
        {
            public Slider slider;
            public Transform fillBar;
            public Transform thumbDot;
            public TextMeshPro valueLabel;
            public float minVal, maxVal;
            public float trackWidth;
            public float currentValue;
        }

        PathCamera target;
        GameObject expandedRoot;
        Transform toggleRoot;
        PressableButton toggleButton;
        Renderer toggleRimRenderer;
        Material toggleRimMat;
        Material previewMat;
        TextMeshPro previewCaption;

        readonly SliderRow[] posRows = new SliderRow[3]; // X, Y, Z
        readonly SliderRow[] rotRows = new SliderRow[3]; // Yaw, Pitch, Roll
        readonly List<Material> runtimeMaterials = new();

        Vector3 anchorPos;
        Quaternion anchorRot = Quaternion.identity;
        bool visible = true;
        bool interactive = true;
        bool suppressCallbacks;
        bool wasTargetGrabbed;
        int cameraNumber = 1;

        public static CameraPreciseView Create(Transform parent, PathCamera targetCamera,
                                               GameObject buttonPrefab, GameObject sliderPrefab,
                                               Material bodyTemplate, Material screenTemplate,
                                               TMP_FontAsset font)
        {
            var go = new GameObject("Camera Precise View");
            go.transform.SetParent(parent, false);
            var view = go.AddComponent<CameraPreciseView>();
            view.Build(targetCamera, buttonPrefab, sliderPrefab, bodyTemplate, screenTemplate, font);
            return view;
        }

        void Build(PathCamera targetCamera, GameObject buttonPrefab, GameObject sliderPrefab,
                   Material bodyTemplate, Material screenTemplate, TMP_FontAsset font)
        {
            target = targetCamera;
            var bgMat = MakeUnlit(bodyTemplate, PanelBg);
            var borderMat = MakeUnlit(bodyTemplate, PanelBorder);
            toggleRimMat = MakeUnlit(bodyTemplate, ToggleIdleRim);

            // --- Compact Toggle Button (always visible beside placed camera) ---
            toggleRoot = new GameObject("Precise Toggle").transform;
            toggleRoot.SetParent(transform, false);
            toggleRoot.localPosition = CollapsedToggleLocalPos;

            var rim = GameObject.CreatePrimitive(PrimitiveType.Quad);
            rim.name = "Toggle Rim";
            MiniatureCameraProxy.SafeDestroy(rim.GetComponent<Collider>());
            rim.transform.SetParent(toggleRoot, false);
            rim.transform.localPosition = new Vector3(0f, 0f, 0.008f);
            rim.transform.localScale = new Vector3(0.156f, 0.044f, 1f);
            toggleRimRenderer = rim.GetComponent<Renderer>();
            toggleRimRenderer.sharedMaterial = toggleRimMat;
            toggleRimRenderer.shadowCastingMode = ShadowCastingMode.Off;
            toggleRimRenderer.receiveShadows = false;

            if (buttonPrefab != null)
            {
                var btnGo = Instantiate(buttonPrefab, toggleRoot);
                btnGo.name = "Toggle Button";
                btnGo.transform.localPosition = Vector3.zero;
                btnGo.transform.localRotation = Quaternion.identity;
                btnGo.transform.localScale = Vector3.one * 1.15f;
                toggleButton = btnGo.GetComponent<PressableButton>();
                StyleMiniButton(btnGo, "[ ] Precise", font, bgMat);
                if (toggleButton != null)
                    toggleButton.OnClicked.AddListener(ToggleExpanded);
            }
            else
            {
                // Clean visual fallback if button prefab was not serialized.
                var fallbackBg = AddQuad(toggleRoot, "Fallback Bg", new Vector3(0f, 0f, 0.004f), new Vector2(0.104f, 0.028f), bgMat);
                var lbl = AddText(toggleRoot, "Fallback Label", new Vector3(0f, 0f, -0.002f), "[ ] Precise", font, 0.14f, Color.white, TextAlignmentOptions.Center, new Vector2(0.10f, 0.026f));
                _ = fallbackBg; _ = lbl;
            }

            // --- Expanded HUD (Top Live View + Left X/Y/Z + Right Yaw/Pitch/Roll) ---
            expandedRoot = new GameObject("Expanded Panel");
            expandedRoot.transform.SetParent(transform, false);

            BuildTopLiveView(expandedRoot.transform, bodyTemplate, screenTemplate, font, bgMat);
            BuildPositionBank(expandedRoot.transform, sliderPrefab, bodyTemplate, font, bgMat, borderMat);
            BuildOrientationBank(expandedRoot.transform, sliderPrefab, bodyTemplate, font, bgMat, borderMat);

            expandedRoot.SetActive(false);
            SnapRootToCamera(viewerOverride: null);
        }

        void BuildTopLiveView(Transform parent, Material bodyTemplate, Material screenTemplate, TMP_FontAsset font, Material bgMat)
        {
            var root = new GameObject("Live View").transform;
            root.SetParent(parent, false);
            float vw = 0.38f, vh = vw / PathCamera.Aspect; // 0.38 x 0.214 m
            root.localPosition = new Vector3(0f, 0.335f, 0f);

            var goldRimMat = MakeUnlit(bodyTemplate, new Color(1.00f, 0.78f, 0.16f, 1f));
            var guideMat = MakeUnlit(bodyTemplate, new Color(1f, 1f, 1f, 0.75f));
            previewMat = screenTemplate != null
                ? new Material(screenTemplate)
                : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            previewMat.color = Color.white;
            previewMat.SetColor("_BaseColor", Color.white);
            if (target != null && target.PreviewTexture != null)
            {
                previewMat.mainTexture = target.PreviewTexture;
                previewMat.SetTexture("_BaseMap", target.PreviewTexture);
            }
            runtimeMaterials.Add(previewMat);

            AddQuad(root, "Rim", new Vector3(0f, 0f, 0.005f), new Vector2(vw + 0.020f, vh + 0.020f), goldRimMat);
            AddQuad(root, "Bezel", new Vector3(0f, 0f, 0.003f), new Vector2(vw + 0.010f, vh + 0.010f), bgMat);
            AddQuad(root, "Preview Quad", Vector3.zero, new Vector2(vw, vh), previewMat);

            // Subtle rule-of-thirds guides for shot composition.
            AddQuad(root, "Thirds V1", new Vector3(-vw / 6f, 0f, -0.001f), new Vector2(0.0012f, vh), guideMat);
            AddQuad(root, "Thirds V2", new Vector3( vw / 6f, 0f, -0.001f), new Vector2(0.0012f, vh), guideMat);
            AddQuad(root, "Thirds H1", new Vector3(0f, -vh / 6f, -0.001f), new Vector2(vw, 0.0012f), guideMat);
            AddQuad(root, "Thirds H2", new Vector3(0f,  vh / 6f, -0.001f), new Vector2(vw, 0.0012f), guideMat);

            // Header bar above the preview rectangle ("View of Camera #N").
            AddQuad(root, "Header Bg", new Vector3(0f, vh * 0.5f + 0.026f, 0.003f), new Vector2(vw + 0.020f, 0.032f), bgMat);
            previewCaption = AddText(root, "Header Label", new Vector3(0f, vh * 0.5f + 0.026f, -0.001f),
                                     "View of Camera #1", font, 0.165f, new Color(1f, 0.90f, 0.48f, 1f),
                                     TextAlignmentOptions.Center, new Vector2(vw, 0.030f));
            previewCaption.fontStyle = FontStyles.Bold;
        }

        void BuildPositionBank(Transform parent, GameObject sliderPrefab, Material bodyTemplate, TMP_FontAsset font,
                               Material bgMat, Material borderMat)
        {
            var bank = new GameObject("Position Bank").transform;
            bank.SetParent(parent, false);
            bank.localPosition = new Vector3(-0.37f, -0.015f, 0f);

            float bw = 0.32f, bh = 0.225f;
            AddQuad(bank, "Border", new Vector3(0f, 0f, 0.012f), new Vector2(bw + 0.010f, bh + 0.010f), borderMat);
            AddQuad(bank, "Bg", new Vector3(0f, 0f, 0.010f), new Vector2(bw, bh), bgMat);
            var header = AddText(bank, "Header", new Vector3(0f, 0.090f, -0.001f), "POSITION (LOCAL)", font, 0.11f,
                                 new Color(0.72f, 0.82f, 0.94f, 1f), TextAlignmentOptions.Center, new Vector2(bw - 0.02f, 0.024f));
            header.fontStyle = FontStyles.Bold;
            header.characterSpacing = 3f;

            string[] names = { "X", "Y", "Z" };
            Color[] colors = { new(1.0f, 0.34f, 0.34f, 1f), new(0.28f, 0.92f, 0.48f, 1f), new(0.22f, 0.72f, 1.0f, 1f) };
            float[] rowYs = { 0.046f, -0.014f, -0.074f };

            for (int i = 0; i < 3; i++)
            {
                int axis = i;
                posRows[i] = BuildSliderRow(bank, sliderPrefab, bodyTemplate, font,
                                            rowY: rowYs[i],
                                            labelOnLeft: true,
                                            axisLabel: names[i],
                                            accentColor: colors[i],
                                            minVal: -PosRangeMeters,
                                            maxVal: PosRangeMeters,
                                            initialReadout: "+0.00 m",
                                            onChanged: v => HandleSliderChanged(isRotation: false, axis, v));
            }
        }

        void BuildOrientationBank(Transform parent, GameObject sliderPrefab, Material bodyTemplate, TMP_FontAsset font,
                                  Material bgMat, Material borderMat)
        {
            var bank = new GameObject("Orientation Bank").transform;
            bank.SetParent(parent, false);
            bank.localPosition = new Vector3(0.37f, -0.015f, 0f);

            float bw = 0.35f, bh = 0.225f;
            AddQuad(bank, "Border", new Vector3(0f, 0f, 0.012f), new Vector2(bw + 0.010f, bh + 0.010f), borderMat);
            AddQuad(bank, "Bg", new Vector3(0f, 0f, 0.010f), new Vector2(bw, bh), bgMat);
            var header = AddText(bank, "Header", new Vector3(0f, 0.090f, -0.001f), "ORIENTATION", font, 0.11f,
                                 new Color(0.72f, 0.82f, 0.94f, 1f), TextAlignmentOptions.Center, new Vector2(bw - 0.02f, 0.024f));
            header.fontStyle = FontStyles.Bold;
            header.characterSpacing = 3f;

            string[] names = { "Yaw", "Pitch", "Roll" };
            Color[] colors = { new(0.24f, 0.84f, 1.0f, 1f), new(1.0f, 0.82f, 0.22f, 1f), new(1.0f, 0.42f, 0.72f, 1f) };
            float[] rowYs = { 0.046f, -0.014f, -0.074f };

            for (int i = 0; i < 3; i++)
            {
                int axis = i;
                rotRows[i] = BuildSliderRow(bank, sliderPrefab, bodyTemplate, font,
                                            rowY: rowYs[i],
                                            labelOnLeft: false,
                                            axisLabel: names[i],
                                            accentColor: colors[i],
                                            minVal: -RotRangeDegrees,
                                            maxVal: RotRangeDegrees,
                                            initialReadout: "+0.0°",
                                            onChanged: v => HandleSliderChanged(isRotation: true, axis, v));
            }
        }

        SliderRow BuildSliderRow(Transform parent, GameObject sliderPrefab, Material bodyTemplate, TMP_FontAsset font,
                                 float rowY, bool labelOnLeft, string axisLabel, Color accentColor,
                                 float minVal, float maxVal, string initialReadout, System.Action<float> onChanged)
        {
            var rowRoot = new GameObject($"Row_{axisLabel}").transform;
            rowRoot.SetParent(parent, false);
            rowRoot.localPosition = new Vector3(0f, rowY, 0f);

            const float trackWidth = 0.140f;
            float sliderX = labelOnLeft ? -0.010f : -0.075f;
            float labelX = labelOnLeft ? -0.122f : 0.044f;
            float valueX = labelOnLeft ? 0.108f : 0.116f;

            var lbl = AddText(rowRoot, "AxisLabel", new Vector3(labelX, 0f, -0.002f), axisLabel, font, 0.145f,
                              accentColor, labelOnLeft ? TextAlignmentOptions.Center : TextAlignmentOptions.Left,
                              new Vector2(0.062f, 0.032f));
            lbl.fontStyle = FontStyles.Bold;

            var valLbl = AddText(rowRoot, "ValueLabel", new Vector3(valueX, 0f, -0.002f), initialReadout, font, 0.120f,
                                 Color.white, TextAlignmentOptions.Right, new Vector2(0.084f, 0.028f));

            // High-contrast custom track visual + center zero tick + vivid accent fill + thumb pill
            // so sliders remain crystal clear over bright white walls in both headset and Editor previews.
            var trackRoot = new GameObject("TrackVisuals").transform;
            trackRoot.SetParent(rowRoot, false);
            trackRoot.localPosition = new Vector3(sliderX, 0f, 0.001f);

            var trackBgMat = MakeUnlit(bodyTemplate, TrackDark);
            var accentMat = MakeUnlit(bodyTemplate, accentColor);
            var tickMat = MakeUnlit(bodyTemplate, new Color(0.65f, 0.72f, 0.82f, 1f));
            var thumbMat = MakeUnlit(bodyTemplate, Color.white);

            AddQuad(trackRoot, "TrackBg", new Vector3(0f, 0f, 0.002f), new Vector2(trackWidth, 0.009f), trackBgMat);
            AddQuad(trackRoot, "CenterTick", new Vector3(0f, 0f, 0.001f), new Vector2(0.0022f, 0.022f), tickMat);
            var fillGo = AddQuad(trackRoot, "Fill", new Vector3(0f, 0f, 0.0005f), new Vector2(0.001f, 0.010f), accentMat);

            var thumbRoot = new GameObject("Thumb").transform;
            thumbRoot.SetParent(trackRoot, false);
            thumbRoot.localPosition = new Vector3(0f, 0f, -0.004f);
            AddQuad(thumbRoot, "ThumbRim", new Vector3(0f, 0f, 0.001f), new Vector2(0.018f, 0.030f), accentMat);
            AddQuad(thumbRoot, "ThumbCore", Vector3.zero, new Vector2(0.012f, 0.024f), thumbMat);

            // Real MRTK3 non-canvas Slider for native Galaxy XR hand-poke & pinch-grab dragging.
            Slider mrtkSlider = null;
            if (sliderPrefab != null)
            {
                var sliderGo = Instantiate(sliderPrefab, rowRoot);
                sliderGo.name = $"MRTKSlider_{axisLabel}";
                sliderGo.transform.localPosition = new Vector3(sliderX, 0f, -0.002f);
                sliderGo.transform.localRotation = Quaternion.identity;
                // Slider_168x40mm_Base is 0.168 m wide; scale to match our trackWidth (~0.145 m).
                sliderGo.transform.localScale = Vector3.one * (trackWidth / 0.168f);

                // Hide MRTK's translucent grey default visuals so our crisp color-coded track & thumb lead visually,
                // while keeping all MRTK colliders and interactable handlers 100% active for hand interaction!
                foreach (var r in sliderGo.GetComponentsInChildren<Renderer>(true))
                    r.enabled = false;

                mrtkSlider = sliderGo.GetComponentInChildren<Slider>(true);
                if (mrtkSlider != null)
                {
                    mrtkSlider.IsTouchable = true;
                    mrtkSlider.SnapToPosition = true;
                    mrtkSlider.MaxValue = Mathf.Max(maxVal, mrtkSlider.MaxValue);
                    mrtkSlider.MinValue = minVal;
                    mrtkSlider.MaxValue = maxVal;
                    mrtkSlider.Value = 0f;
                    mrtkSlider.OnValueUpdated.AddListener(data =>
                    {
                        if (!suppressCallbacks) onChanged?.Invoke(data.NewValue);
                    });
                }
            }

            var row = new SliderRow
            {
                slider = mrtkSlider,
                fillBar = fillGo.transform,
                thumbDot = thumbRoot,
                valueLabel = valLbl,
                minVal = minVal,
                maxVal = maxVal,
                trackWidth = trackWidth,
                currentValue = 0f,
            };
            UpdateRowVisual(ref row, 0f, isRotation: maxVal > 5f);
            return row;
        }

        // --- Public controls --------------------------------------------------

        public void SetCameraNumber(int n)
        {
            cameraNumber = n;
            if (previewCaption != null)
                previewCaption.text = $"View of Camera #{cameraNumber}";
        }

        public void ToggleExpanded() => SetExpanded(!IsExpanded);

        public void SetExpanded(bool on, Transform viewerOverride = null)
        {
            if (on && (!visible || !interactive)) on = false;
            if (IsExpanded == on) return;

            if (on)
            {
                if (ActiveExpanded != null && ActiveExpanded != this)
                    ActiveExpanded.SetExpanded(false);
                ActiveExpanded = this;

                IsExpanded = true;
                ReanchorFromCamera(viewerOverride);
                expandedRoot.SetActive(true);
                toggleRoot.localPosition = ExpandedToggleLocalPos;
                UpdateToggleVisuals();
                if (target != null)
                {
                    target.SetPreview(true);
                    target.SetAxisGizmoVisible(true);
                }
            }
            else
            {
                if (ActiveExpanded == this) ActiveExpanded = null;
                IsExpanded = false;
                expandedRoot.SetActive(false);
                toggleRoot.localPosition = CollapsedToggleLocalPos;
                UpdateToggleVisuals();
                if (target != null)
                {
                    target.SetPreview(false);
                    target.SetAxisGizmoVisible(false);
                }
                SnapRootToCamera(viewerOverride);
            }
        }

        /// <summary>Programmatically sets all 6 offsets (used by tests & desktop preview).</summary>
        public void SetOffsets(float x, float y, float z, float yawDeg, float pitchDeg, float rollDeg)
        {
            float[] p = { x, y, z };
            float[] r = { yawDeg, pitchDeg, rollDeg };
            suppressCallbacks = true;
            for (int i = 0; i < 3; i++)
            {
                posRows[i].currentValue = Mathf.Clamp(p[i], posRows[i].minVal, posRows[i].maxVal);
                if (posRows[i].slider != null) posRows[i].slider.Value = posRows[i].currentValue;
                UpdateRowVisual(ref posRows[i], posRows[i].currentValue, isRotation: false);

                rotRows[i].currentValue = Mathf.Clamp(r[i], rotRows[i].minVal, rotRows[i].maxVal);
                if (rotRows[i].slider != null) rotRows[i].slider.Value = rotRows[i].currentValue;
                UpdateRowVisual(ref rotRows[i], rotRows[i].currentValue, isRotation: true);
            }
            suppressCallbacks = false;
            ApplyOffsetsToCamera();
        }

        public void SetVisible(bool on)
        {
            visible = on;
            if (!on && IsExpanded) SetExpanded(false);
            gameObject.SetActive(on);
        }

        public void SetInteractive(bool on)
        {
            interactive = on;
            if (!on && IsExpanded) SetExpanded(false);
            if (toggleButton != null) toggleButton.enabled = on;
            gameObject.SetActive(on && visible);
        }

        /// <summary>Updates billboard orientation immediately (used in EditMode visual tests).</summary>
        public void SyncOrientationNow(Transform viewerOverride = null)
        {
            if (IsExpanded) ReanchorFromCamera(viewerOverride);
            else SnapRootToCamera(viewerOverride);
        }

        // --- Runtime update & slider math -------------------------------------

        void LateUpdate()
        {
            if (target == null)
            {
                MiniatureCameraProxy.SafeDestroy(gameObject);
                return;
            }

            if (!IsExpanded)
            {
                SnapRootToCamera(viewerOverride: null);
            }
            else
            {
                // Keep live preview texture bound.
                if (previewMat != null && target.PreviewTexture != null && previewMat.mainTexture != target.PreviewTexture)
                {
                    previewMat.mainTexture = target.PreviewTexture;
                    previewMat.SetTexture("_BaseMap", target.PreviewTexture);
                }

                // If the user grabs and moves the camera by hand while Precise View is open,
                // re-anchor cleanly once they let go so sliders re-center around the new pose.
                if (target.IsGrabbed)
                {
                    wasTargetGrabbed = true;
                }
                else if (wasTargetGrabbed)
                {
                    wasTargetGrabbed = false;
                    ReanchorFromCamera(viewerOverride: null);
                }
            }
        }

        void HandleSliderChanged(bool isRotation, int axis, float newValue)
        {
            if (!IsExpanded || target == null || target.IsGrabbed) return;
            if (isRotation)
            {
                rotRows[axis].currentValue = newValue;
                UpdateRowVisual(ref rotRows[axis], newValue, isRotation: true);
            }
            else
            {
                posRows[axis].currentValue = newValue;
                UpdateRowVisual(ref posRows[axis], newValue, isRotation: false);
            }
            ApplyOffsetsToCamera();
        }

        void ApplyOffsetsToCamera()
        {
            if (target == null) return;
            Vector3 localOffset = new(posRows[0].currentValue, posRows[1].currentValue, posRows[2].currentValue);
            Vector3 newPos = anchorPos + anchorRot * localOffset;

            float yaw = rotRows[0].currentValue;
            float pitch = rotRows[1].currentValue;
            float roll = rotRows[2].currentValue;
            Quaternion newRot = Quaternion.AngleAxis(yaw, Vector3.up)
                              * anchorRot
                              * Quaternion.AngleAxis(pitch, Vector3.right)
                              * Quaternion.AngleAxis(roll, Vector3.forward);

            target.transform.SetPositionAndRotation(newPos, newRot);
        }

        void ReanchorFromCamera(Transform viewerOverride)
        {
            if (target == null) return;
            anchorPos = target.transform.position;
            anchorRot = target.transform.rotation;
            SnapRootToCamera(viewerOverride);

            suppressCallbacks = true;
            for (int i = 0; i < 3; i++)
            {
                posRows[i].currentValue = 0f;
                if (posRows[i].slider != null) posRows[i].slider.Value = 0f;
                UpdateRowVisual(ref posRows[i], 0f, isRotation: false);

                rotRows[i].currentValue = 0f;
                if (rotRows[i].slider != null) rotRows[i].slider.Value = 0f;
                UpdateRowVisual(ref rotRows[i], 0f, isRotation: true);
            }
            suppressCallbacks = false;
        }

        void SnapRootToCamera(Transform viewerOverride)
        {
            if (target == null) return;
            Vector3 camPos = target.transform.position;
            Transform viewer = viewerOverride != null ? viewerOverride : (Camera.main != null ? Camera.main.transform : null);
            Quaternion rot;
            if (viewer != null)
            {
                Vector3 toViewer = Vector3.ProjectOnPlane(viewer.position - camPos, Vector3.up);
                rot = toViewer.sqrMagnitude > 1e-4f
                    ? Quaternion.LookRotation(-toViewer.normalized, Vector3.up)
                    : Quaternion.identity;
            }
            else
            {
                rot = Quaternion.LookRotation(Vector3.ProjectOnPlane(target.transform.forward, Vector3.up).normalized, Vector3.up);
            }
            transform.SetPositionAndRotation(camPos, rot);
        }

        void UpdateToggleVisuals()
        {
            string txt = IsExpanded ? "[x] Precise view" : "[ ] Precise";
            if (toggleButton != null) PathMenu.SetLabel(toggleButton, txt);
            if (toggleRimMat != null)
            {
                Color c = IsExpanded ? ToggleActiveRim : ToggleIdleRim;
                toggleRimMat.color = c;
                toggleRimMat.SetColor("_BaseColor", c);
            }
        }

        static void UpdateRowVisual(ref SliderRow row, float value, bool isRotation)
        {
            float range = Mathf.Max(row.maxVal - row.minVal, 1e-4f);
            float t = Mathf.Clamp01((value - row.minVal) / range);
            float halfW = row.trackWidth * 0.5f;
            float thumbX = Mathf.Lerp(-halfW, halfW, t);

            if (row.thumbDot != null)
                row.thumbDot.localPosition = new Vector3(thumbX, 0f, -0.004f);

            if (row.fillBar != null)
            {
                float fillW = Mathf.Max(Mathf.Abs(thumbX), 0.001f);
                row.fillBar.localPosition = new Vector3(thumbX * 0.5f, 0f, 0.0005f);
                row.fillBar.localScale = new Vector3(fillW, 0.010f, 1f);
            }

            if (row.valueLabel != null)
            {
                row.valueLabel.text = isRotation
                    ? $"{value:+0.0;-0.0;0.0}°"
                    : $"{value:+0.00;-0.00;0.00} m";
            }
        }

        // --- Visual helpers ---------------------------------------------------

        static void StyleMiniButton(GameObject button, string label, TMP_FontAsset font, Material blackMat)
        {
            PathMenu.SetLabel(button.transform, label);
            foreach (var t in button.GetComponentsInChildren<TMP_Text>(true))
            {
                if (!t.gameObject.name.Contains("Icon"))
                {
                    if (font != null) t.font = font;
                    t.fontSize = 0.115f;
                    t.fontStyle = FontStyles.Bold;
                    t.color = Color.white;
                    t.alignment = TextAlignmentOptions.Center;
                    t.rectTransform.localPosition = new Vector3(0f, 0f, t.rectTransform.localPosition.z);
                    t.rectTransform.sizeDelta = new Vector2(0.122f, 0.028f);
                }
            }
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = "Black Backing";
            MiniatureCameraProxy.SafeDestroy(quad.GetComponent<Collider>());
            quad.transform.SetParent(button.transform, false);
            quad.transform.localPosition = new Vector3(0f, 0f, 0.006f);
            quad.transform.localScale = new Vector3(0.128f, 0.032f, 1f);
            var r = quad.GetComponent<Renderer>();
            r.sharedMaterial = blackMat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        Material MakeUnlit(Material template, Color color)
        {
            var mat = template != null
                ? new Material(template)
                : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            mat.SetColor("_BaseColor", color);
            mat.color = color;
            runtimeMaterials.Add(mat);
            return mat;
        }

        static GameObject AddQuad(Transform parent, string name, Vector3 pos, Vector2 size, Material mat)
        {
            var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
            q.name = name;
            MiniatureCameraProxy.SafeDestroy(q.GetComponent<Collider>());
            q.transform.SetParent(parent, false);
            q.transform.localPosition = pos;
            q.transform.localScale = new Vector3(size.x, size.y, 1f);
            var r = q.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            return q;
        }

        static TextMeshPro AddText(Transform parent, string name, Vector3 pos, string text, TMP_FontAsset font,
                                   float fontSize, Color color, TextAlignmentOptions align, Vector2 sizeDelta)
        {
            var tmp = new GameObject(name).AddComponent<TextMeshPro>();
            tmp.transform.SetParent(parent, false);
            tmp.transform.localPosition = pos;
            tmp.font = font;
            tmp.fontSize = fontSize;
            tmp.color = color;
            tmp.alignment = align;
            tmp.rectTransform.sizeDelta = sizeDelta;
            tmp.text = text;
            return tmp;
        }

        void OnDestroy()
        {
            if (ActiveExpanded == this) ActiveExpanded = null;
            foreach (var m in runtimeMaterials)
                MiniatureCameraProxy.SafeDestroy(m);
            runtimeMaterials.Clear();
        }
    }
}
