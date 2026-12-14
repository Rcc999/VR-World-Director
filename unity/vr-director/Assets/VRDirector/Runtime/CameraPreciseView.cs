using System.Collections.Generic;
using MixedReality.Toolkit.UX;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRDirector
{
    /// <summary>
    /// Per-camera Precision Framing HUD anchored near each placed 1:1 <see cref="PathCamera"/>:
    /// - When collapsed: compact dark-slate/amber "Precise" pill beside the camera.
    /// - When expanded (one camera open at a time):
    ///     * Top center: large 16:9 live view of the camera with rule-of-thirds guides
    ///     * Precision toolbar: Fine / Normal / Coarse sensitivity modes (auto-re-anchoring
    ///       without jumping) + Level (zeroes Pitch &amp; Roll) + Reset (pose on open)
    ///     * Left bank: Local X, Y, Z rows — each with jitter-free − / + micro-steppers and
    ///       an 18 cm non-snapping, center-precision cubic slider + live readout
    ///     * Right bank: Yaw, Pitch, Roll rows with the same stepper + cubic slider controls
    /// </summary>
    public class CameraPreciseView : MonoBehaviour
    {
        public enum PrecisionScale { Fine, Normal, Coarse }

        public const float PosRangeMeters = 0.60f;
        public const float RotRangeDegrees = 45f;

        public static CameraPreciseView ActiveExpanded { get; private set; }

        public bool IsExpanded { get; private set; }
        public PrecisionScale CurrentScale { get; private set; } = PrecisionScale.Fine;
        public PathCamera TargetCamera => target;

        static readonly Color TrackDark = VRMenuTheme.Hex(0x161F2D);
        static readonly Color TrackBorder = VRMenuTheme.Hex(0x2A384D);
        static readonly Color TickColor = VRMenuTheme.Hex(0x6E8099);
        static readonly Color SubtleTick = VRMenuTheme.Hex(0x3B4A61);
        static readonly Color GoldRim = new(1.00f, 0.72f, 0.14f, 1f);

        static readonly Vector3 CollapsedToggleLocalPos = new(0.165f, 0.095f, 0f);
        static readonly Vector3 ExpandedToggleLocalPos = new(0.315f, 0.345f, 0f);
        static readonly Vector3 CollapsedLiveViewPos = new(0f, 0.275f, 0f);
        static readonly Vector3 ExpandedLiveViewPos = new(0f, 0.345f, 0f);
        const float CollapsedLiveViewScale = 0.78f;

        struct ScaleSpec
        {
            public float posRange, rotRange;
            public float posStep, rotStep;
            public string label;
        }

        static readonly ScaleSpec[] Scales =
        {
            new() { posRange = 0.15f, rotRange = 15f,  posStep = 0.01f, rotStep = 0.5f, label = "FINE" },
            new() { posRange = 0.60f, rotRange = 45f,  posStep = 0.05f, rotStep = 2.0f, label = "NORMAL" },
            new() { posRange = 2.00f, rotRange = 180f, posStep = 0.20f, rotStep = 10f,  label = "COARSE" },
        };

        struct SliderRow
        {
            public Slider slider;
            public Transform fillBar;
            public Transform thumbDot;
            public TextMeshPro valueLabel;
            public float trackWidth;
            public float currentValue;
        }

        PathCamera target;
        Transform liveViewRoot;
        GameObject expandedRoot;
        Transform toggleRoot;
        PressableButton toggleButton;
        VRStyledButton toggleStyled;
        VRStyledButton fineStyle, normalStyle, coarseStyle;
        Material previewMat;
        TextMeshPro previewCaption;
        TextMeshPro posHeader, rotHeader;

        readonly SliderRow[] posRows = new SliderRow[3]; // X, Y, Z
        readonly SliderRow[] rotRows = new SliderRow[3]; // Yaw, Pitch, Roll
        readonly List<Material> runtimeMaterials = new();

        Vector3 openPos;
        Quaternion openRot = Quaternion.identity;
        Vector3 anchorPos;
        Quaternion anchorRot = Quaternion.identity;
        bool visible = true;
        bool interactive = true;
        bool suppressCallbacks;
        bool wasTargetGrabbed;
        int cameraNumber = 1;

        ScaleSpec Spec => Scales[(int)CurrentScale];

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

            // --- Compact Toggle Pill beside placed camera ---
            toggleRoot = new GameObject("Precise Toggle").transform;
            toggleRoot.SetParent(transform, false);
            toggleRoot.localPosition = CollapsedToggleLocalPos;

            if (buttonPrefab != null)
            {
                var btnGo = Instantiate(buttonPrefab, toggleRoot);
                btnGo.name = "Toggle Button";
                btnGo.transform.localPosition = Vector3.zero;
                btnGo.transform.localRotation = Quaternion.identity;
                toggleButton = btnGo.GetComponent<PressableButton>();
                toggleStyled = VRMenuTheme.StyleButton(toggleButton, new Vector2(0.156f, 0.044f),
                    VRMenuTheme.ButtonStyle.PrimaryAmber, font, fontSize: 0.135f, radius: 0.010f);
                toggleStyled?.SetLabel("Precise");
                if (toggleButton != null)
                    toggleButton.OnClicked.AddListener(ToggleExpanded);
            }
            else
            {
                VRMenuTheme.CreateCard(toggleRoot, "Fallback Bg", new Vector3(0f, 0f, 0.004f),
                    new Vector2(0.120f, 0.032f), VRMenuTheme.PanelFill, GoldRim, radius: 0.008f);
                AddText(toggleRoot, "Fallback Label", new Vector3(0f, 0f, -0.002f), "Precise",
                    font, 0.12f, Color.white, TextAlignmentOptions.Center, new Vector2(0.11f, 0.028f));
            }

            // --- Always-on Live View monitor above the placed camera (even outside Precise mode) ---
            BuildTopLiveView(transform, bodyTemplate, screenTemplate, font);
            ApplyLiveViewLayout(expanded: false);

            // --- Expanded HUD (Precision Toolbar + Left X/Y/Z + Right Yaw/Pitch/Roll) ---
            expandedRoot = new GameObject("Expanded Panel");
            expandedRoot.transform.SetParent(transform, false);

            BuildPrecisionToolbar(expandedRoot.transform, buttonPrefab, font);
            BuildPositionBank(expandedRoot.transform, buttonPrefab, sliderPrefab, bodyTemplate, font);
            BuildOrientationBank(expandedRoot.transform, buttonPrefab, sliderPrefab, bodyTemplate, font);

            UpdateScaleVisuals();
            if (SceneLayers.Overlay >= 0) SceneLayers.SetLayerRecursively(gameObject, SceneLayers.Overlay);
            expandedRoot.SetActive(false);
            SnapRootToCamera(viewerOverride: null);
        }

        void BuildTopLiveView(Transform parent, Material bodyTemplate, Material screenTemplate, TMP_FontAsset font)
        {
            var root = new GameObject("Live View").transform;
            liveViewRoot = root;
            root.SetParent(parent, false);
            float vw = 0.40f, vh = vw / PathCamera.Aspect; // 0.40 x 0.225 m
            root.localPosition = ExpandedLiveViewPos;

            var guideMat = MakeUnlit(bodyTemplate, new Color(1f, 1f, 1f, 0.55f));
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

            VRMenuTheme.CreateCard(root, "Bezel", new Vector3(0f, 0f, 0.005f),
                new Vector2(vw + 0.018f, vh + 0.018f), VRMenuTheme.PanelFill, GoldRim,
                radius: 0.012f, borderWidth: 0.0024f);
            AddQuad(root, "Preview Quad", Vector3.zero, new Vector2(vw, vh), previewMat);

            // Subtle rule-of-thirds guides for shot composition.
            AddQuad(root, "Thirds V1", new Vector3(-vw / 6f, 0f, -0.001f), new Vector2(0.0012f, vh), guideMat);
            AddQuad(root, "Thirds V2", new Vector3( vw / 6f, 0f, -0.001f), new Vector2(0.0012f, vh), guideMat);
            AddQuad(root, "Thirds H1", new Vector3(0f, -vh / 6f, -0.001f), new Vector2(vw, 0.0012f), guideMat);
            AddQuad(root, "Thirds H2", new Vector3(0f,  vh / 6f, -0.001f), new Vector2(vw, 0.0012f), guideMat);

            VRMenuTheme.CreateCard(root, "Header Bg", new Vector3(0f, vh * 0.5f + 0.028f, 0.005f),
                new Vector2(vw + 0.018f, 0.032f), VRMenuTheme.PanelFill, VRMenuTheme.PanelBorder,
                radius: 0.009f, borderWidth: 0.0016f);
            previewCaption = AddText(root, "Header Label", new Vector3(0f, vh * 0.5f + 0.028f, -0.001f),
                                     "Camera #1  ·  Live View", font, 0.145f, new Color(1f, 0.90f, 0.48f, 1f),
                                     TextAlignmentOptions.Center, new Vector2(vw, 0.028f));
            previewCaption.fontStyle = FontStyles.Bold;
        }

        void BuildPrecisionToolbar(Transform parent, GameObject buttonPrefab, TMP_FontAsset font)
        {
            var bar = new GameObject("Precision Toolbar").transform;
            bar.SetParent(parent, false);
            bar.localPosition = new Vector3(0f, 0.175f, 0f);

            VRMenuTheme.CreateCard(bar, "BarBg", new Vector3(0f, 0f, 0.012f),
                new Vector2(0.540f, 0.052f), VRMenuTheme.PanelFill, VRMenuTheme.PanelBorder,
                radius: 0.013f, borderWidth: 0.0018f);

            // Left segmented rail behind Fine / Normal / Coarse.
            VRMenuTheme.CreateCard(bar, "ScaleRail", new Vector3(-0.108f, 0f, 0.006f),
                new Vector2(0.278f, 0.040f), VRMenuTheme.RailFill, VRMenuTheme.RailBorder,
                radius: 0.010f, borderWidth: 0.0012f);

            if (buttonPrefab == null) return;

            fineStyle = CreateToolbarButton(bar, buttonPrefab, "Scale_Fine", "Fine",
                new Vector3(-0.198f, 0f, -0.004f), new Vector2(0.084f, 0.035f),
                VRMenuTheme.ButtonStyle.TabActive, font, () => SetScale(PrecisionScale.Fine));
            normalStyle = CreateToolbarButton(bar, buttonPrefab, "Scale_Normal", "Normal",
                new Vector3(-0.108f, 0f, -0.004f), new Vector2(0.090f, 0.035f),
                VRMenuTheme.ButtonStyle.TabIdle, font, () => SetScale(PrecisionScale.Normal));
            coarseStyle = CreateToolbarButton(bar, buttonPrefab, "Scale_Coarse", "Coarse",
                new Vector3(-0.018f, 0f, -0.004f), new Vector2(0.088f, 0.035f),
                VRMenuTheme.ButtonStyle.TabIdle, font, () => SetScale(PrecisionScale.Coarse));

            CreateToolbarButton(bar, buttonPrefab, "Cmd_Level", "Level",
                new Vector3(0.100f, 0f, -0.004f), new Vector2(0.092f, 0.035f),
                VRMenuTheme.ButtonStyle.AccentBlue, font, LevelHorizon);
            CreateToolbarButton(bar, buttonPrefab, "Cmd_Reset", "Reset",
                new Vector3(0.200f, 0f, -0.004f), new Vector2(0.092f, 0.035f),
                VRMenuTheme.ButtonStyle.Danger, font, ResetToOpenPose);
        }

        static VRStyledButton CreateToolbarButton(Transform parent, GameObject prefab, string name, string label,
                                                  Vector3 pos, Vector2 size, VRMenuTheme.ButtonStyle style,
                                                  TMP_FontAsset font, UnityEngine.Events.UnityAction onClick)
        {
            var go = Instantiate(prefab, parent);
            go.name = name;
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.identity;
            var btn = go.GetComponent<PressableButton>();
            if (btn != null) btn.OnClicked.AddListener(onClick);
            var styled = VRMenuTheme.StyleButton(btn, size, style, font, fontSize: 0.115f, radius: 0.008f);
            styled?.SetLabel(label);
            return styled;
        }

        void BuildPositionBank(Transform parent, GameObject buttonPrefab, GameObject sliderPrefab,
                               Material bodyTemplate, TMP_FontAsset font)
        {
            var bank = new GameObject("Position Bank").transform;
            bank.SetParent(parent, false);
            bank.localPosition = new Vector3(-0.345f, -0.025f, 0f);

            const float bw = 0.440f, bh = 0.245f;
            VRMenuTheme.CreateCard(bank, "Bg", new Vector3(0f, 0f, 0.012f),
                new Vector2(bw, bh), VRMenuTheme.PanelFill, VRMenuTheme.PanelBorder,
                radius: 0.015f, borderWidth: 0.0018f);

            posHeader = AddText(bank, "Header", new Vector3(0f, 0.098f, -0.001f), "POSITION (LOCAL)", font, 0.122f,
                                VRMenuTheme.MutedText, TextAlignmentOptions.Center, new Vector2(bw - 0.02f, 0.026f));
            posHeader.fontStyle = FontStyles.Bold;
            posHeader.characterSpacing = 2.5f;

            string[] names = { "X", "Y", "Z" };
            Color[] colors = { new(1.0f, 0.36f, 0.36f, 1f), new(0.28f, 0.92f, 0.50f, 1f), new(0.22f, 0.74f, 1.0f, 1f) };
            float[] rowYs = { 0.048f, -0.016f, -0.080f };

            for (int i = 0; i < 3; i++)
            {
                int axis = i;
                posRows[i] = BuildSliderRow(bank, buttonPrefab, sliderPrefab, bodyTemplate, font,
                                            rowY: rowYs[i],
                                            axisLabel: names[i],
                                            accentColor: colors[i],
                                            isRotation: false,
                                            onSliderNormalized: n => HandleSliderNormalized(isRotation: false, axis, n),
                                            onStep: dir => StepAxis(isRotation: false, axis, dir));
            }
        }

        void BuildOrientationBank(Transform parent, GameObject buttonPrefab, GameObject sliderPrefab,
                                  Material bodyTemplate, TMP_FontAsset font)
        {
            var bank = new GameObject("Orientation Bank").transform;
            bank.SetParent(parent, false);
            bank.localPosition = new Vector3(0.345f, -0.025f, 0f);

            const float bw = 0.440f, bh = 0.245f;
            VRMenuTheme.CreateCard(bank, "Bg", new Vector3(0f, 0f, 0.012f),
                new Vector2(bw, bh), VRMenuTheme.PanelFill, VRMenuTheme.PanelBorder,
                radius: 0.015f, borderWidth: 0.0018f);

            rotHeader = AddText(bank, "Header", new Vector3(0f, 0.098f, -0.001f), "ORIENTATION", font, 0.122f,
                                VRMenuTheme.MutedText, TextAlignmentOptions.Center, new Vector2(bw - 0.02f, 0.026f));
            rotHeader.fontStyle = FontStyles.Bold;
            rotHeader.characterSpacing = 2.5f;

            string[] names = { "Yaw", "Pitch", "Roll" };
            Color[] colors = { new(0.24f, 0.84f, 1.0f, 1f), new(1.0f, 0.82f, 0.24f, 1f), new(1.0f, 0.44f, 0.74f, 1f) };
            float[] rowYs = { 0.048f, -0.016f, -0.080f };

            for (int i = 0; i < 3; i++)
            {
                int axis = i;
                rotRows[i] = BuildSliderRow(bank, buttonPrefab, sliderPrefab, bodyTemplate, font,
                                            rowY: rowYs[i],
                                            axisLabel: names[i],
                                            accentColor: colors[i],
                                            isRotation: true,
                                            onSliderNormalized: n => HandleSliderNormalized(isRotation: true, axis, n),
                                            onStep: dir => StepAxis(isRotation: true, axis, dir));
            }
        }

        SliderRow BuildSliderRow(Transform parent, GameObject buttonPrefab, GameObject sliderPrefab,
                                 Material bodyTemplate, TMP_FontAsset font, float rowY, string axisLabel,
                                 Color accentColor, bool isRotation, System.Action<float> onSliderNormalized,
                                 System.Action<int> onStep)
        {
            var rowRoot = new GameObject($"Row_{axisLabel}").transform;
            rowRoot.SetParent(parent, false);
            rowRoot.localPosition = new Vector3(0f, rowY, 0f);

            const float trackWidth = 0.180f;
            const float labelX = -0.184f;
            const float minusX = -0.138f;
            const float sliderX = -0.024f;
            const float plusX = 0.090f;
            const float valueX = 0.162f;

            var lbl = AddText(rowRoot, "AxisLabel", new Vector3(labelX, 0f, -0.002f), axisLabel, font, 0.145f,
                              accentColor, TextAlignmentOptions.Center, new Vector2(0.056f, 0.032f));
            lbl.fontStyle = FontStyles.Bold;

            var valLbl = AddText(rowRoot, "ValueLabel", new Vector3(valueX, 0f, -0.002f),
                                 isRotation ? "0.0°" : "0.00 m", font, 0.132f,
                                 Color.white, TextAlignmentOptions.Right, new Vector2(0.098f, 0.030f));

            // Jitter-free − / + micro-nudge stepper buttons.
            if (buttonPrefab != null)
            {
                CreateStepperButton(rowRoot, buttonPrefab, $"Minus_{axisLabel}", "−",
                    new Vector3(minusX, 0f, -0.004f), font, () => onStep?.Invoke(-1));
                CreateStepperButton(rowRoot, buttonPrefab, $"Plus_{axisLabel}", "+",
                    new Vector3(plusX, 0f, -0.004f), font, () => onStep?.Invoke(+1));
            }

            // Sleek rounded track + center zero tick + quarter ticks + vivid accent fill + rounded thumb.
            var trackRoot = new GameObject("TrackVisuals").transform;
            trackRoot.SetParent(rowRoot, false);
            trackRoot.localPosition = new Vector3(sliderX, 0f, 0.002f);

            var accentMat = MakeUnlit(bodyTemplate, accentColor);
            var tickMat = MakeUnlit(bodyTemplate, TickColor);
            var subtleTickMat = MakeUnlit(bodyTemplate, SubtleTick);

            VRMenuTheme.CreateCard(trackRoot, "TrackBg", new Vector3(0f, 0f, 0.003f),
                new Vector2(trackWidth, 0.011f), TrackDark, TrackBorder, radius: 0.0055f, borderWidth: 0.0010f);
            AddQuad(trackRoot, "CenterTick", new Vector3(0f, 0f, 0.0015f), new Vector2(0.0022f, 0.024f), tickMat);
            AddQuad(trackRoot, "TickL", new Vector3(-trackWidth * 0.25f, 0f, 0.002f), new Vector2(0.0014f, 0.016f), subtleTickMat);
            AddQuad(trackRoot, "TickR", new Vector3( trackWidth * 0.25f, 0f, 0.002f), new Vector2(0.0014f, 0.016f), subtleTickMat);
            var fillGo = AddQuad(trackRoot, "Fill", new Vector3(0f, 0f, 0.001f), new Vector2(0.001f, 0.009f), accentMat);

            var thumbRoot = new GameObject("Thumb").transform;
            thumbRoot.SetParent(trackRoot, false);
            thumbRoot.localPosition = new Vector3(0f, 0f, -0.005f);
            VRMenuTheme.CreateCard(thumbRoot, "ThumbPill", Vector3.zero,
                new Vector2(0.020f, 0.032f), Color.white, accentColor, radius: 0.008f, borderWidth: 0.0024f);

            // Real MRTK3 non-canvas Slider in normalized [-1, +1] space with SnapToPosition = false
            // so accidental track brushes never teleport the camera!
            Slider mrtkSlider = null;
            if (sliderPrefab != null)
            {
                var sliderGo = Instantiate(sliderPrefab, rowRoot);
                sliderGo.name = $"MRTKSlider_{axisLabel}";
                sliderGo.transform.localPosition = new Vector3(sliderX, 0f, -0.003f);
                sliderGo.transform.localRotation = Quaternion.identity;
                // Slider_168x40mm_Base is 0.168 m wide; scale to match our 0.180 m track.
                sliderGo.transform.localScale = Vector3.one * (trackWidth / 0.168f);

                foreach (var r in sliderGo.GetComponentsInChildren<Renderer>(true))
                    r.enabled = false;

                mrtkSlider = sliderGo.GetComponentInChildren<Slider>(true);
                if (mrtkSlider != null)
                {
                    mrtkSlider.IsTouchable = true;
                    mrtkSlider.SnapToPosition = false; // critical: prevents touch-jump imprecision
                    mrtkSlider.MaxValue = 1f;
                    mrtkSlider.MinValue = -1f;
                    mrtkSlider.Value = 0f;
                    mrtkSlider.OnValueUpdated.AddListener(data =>
                    {
                        if (!suppressCallbacks) onSliderNormalized?.Invoke(data.NewValue);
                    });
                }
            }

            var row = new SliderRow
            {
                slider = mrtkSlider,
                fillBar = fillGo.transform,
                thumbDot = thumbRoot,
                valueLabel = valLbl,
                trackWidth = trackWidth,
                currentValue = 0f,
            };
            UpdateRowVisual(ref row, 0f, isRotation);
            return row;
        }

        static void CreateStepperButton(Transform parent, GameObject prefab, string name, string symbol,
                                        Vector3 pos, TMP_FontAsset font, UnityEngine.Events.UnityAction onClick)
        {
            var go = Instantiate(prefab, parent);
            go.name = name;
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.identity;
            var btn = go.GetComponent<PressableButton>();
            if (btn != null) btn.OnClicked.AddListener(onClick);
            var styled = VRMenuTheme.StyleButton(btn, new Vector2(0.034f, 0.034f),
                VRMenuTheme.ButtonStyle.Neutral, font, fontSize: 0.210f, radius: 0.008f);
            styled?.SetLabel(symbol);
        }

        // --- Public controls --------------------------------------------------

        public void SetCameraNumber(int n)
        {
            cameraNumber = n;
            if (previewCaption != null)
                previewCaption.text = $"Camera #{cameraNumber}  ·  Live View";
        }

        public void ToggleExpanded() => SetExpanded(!IsExpanded);

        public void SetScale(PrecisionScale scale)
        {
            if (CurrentScale == scale) return;
            CurrentScale = scale;
            // Re-anchor at the camera's current pose so switching precision never causes a jump.
            if (IsExpanded && target != null)
                ReanchorFromCamera(viewerOverride: null, repositionHud: false);
            UpdateScaleVisuals();
        }

        public void LevelHorizon()
        {
            if (!IsExpanded || target == null) return;
            target.transform.rotation = PathCamera.Level(target.transform.rotation);
            ReanchorFromCamera(viewerOverride: null, repositionHud: false);
        }

        public void ResetToOpenPose()
        {
            if (!IsExpanded || target == null) return;
            target.transform.SetPositionAndRotation(openPos, openRot);
            ReanchorFromCamera(viewerOverride: null, repositionHud: false);
        }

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
                if (target != null)
                {
                    openPos = target.transform.position;
                    openRot = target.transform.rotation;
                }
                ReanchorFromCamera(viewerOverride, repositionHud: true);
                expandedRoot.SetActive(true);
                ApplyLiveViewLayout(expanded: true);
                toggleRoot.localPosition = ExpandedToggleLocalPos;
                UpdateToggleVisuals();
                UpdateScaleVisuals();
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
                ApplyLiveViewLayout(expanded: false);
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

        void ApplyLiveViewLayout(bool expanded)
        {
            if (liveViewRoot == null) return;
            liveViewRoot.localPosition = expanded ? ExpandedLiveViewPos : CollapsedLiveViewPos;
            liveViewRoot.localScale = Vector3.one * (expanded ? 1f : CollapsedLiveViewScale);
        }

        /// <summary>Programmatically sets all 6 offsets (used by tests &amp; desktop preview).</summary>
        public void SetOffsets(float x, float y, float z, float yawDeg, float pitchDeg, float rollDeg)
        {
            float maxP = Mathf.Max(Mathf.Abs(x), Mathf.Max(Mathf.Abs(y), Mathf.Abs(z)));
            float maxR = Mathf.Max(Mathf.Abs(yawDeg), Mathf.Max(Mathf.Abs(pitchDeg), Mathf.Abs(rollDeg)));
            if (maxP > Spec.posRange || maxR > Spec.rotRange)
            {
                if (maxP <= Scales[(int)PrecisionScale.Normal].posRange && maxR <= Scales[(int)PrecisionScale.Normal].rotRange)
                    CurrentScale = PrecisionScale.Normal;
                else
                    CurrentScale = PrecisionScale.Coarse;
                UpdateScaleVisuals();
            }

            float[] p = { x, y, z };
            float[] r = { yawDeg, pitchDeg, rollDeg };
            suppressCallbacks = true;
            for (int i = 0; i < 3; i++)
            {
                posRows[i].currentValue = Mathf.Clamp(p[i], -Spec.posRange, Spec.posRange);
                float normP = ValueToNormalized(posRows[i].currentValue, Spec.posRange);
                if (posRows[i].slider != null) posRows[i].slider.Value = normP;
                UpdateRowVisual(ref posRows[i], posRows[i].currentValue, isRotation: false);

                rotRows[i].currentValue = Mathf.Clamp(r[i], -Spec.rotRange, Spec.rotRange);
                float normR = ValueToNormalized(rotRows[i].currentValue, Spec.rotRange);
                if (rotRows[i].slider != null) rotRows[i].slider.Value = normR;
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
            if (IsExpanded) ReanchorFromCamera(viewerOverride, repositionHud: true);
            else SnapRootToCamera(viewerOverride);
        }

        // --- Runtime update & non-linear precision math -----------------------

        void LateUpdate()
        {
            if (target == null)
            {
                MiniatureCameraProxy.SafeDestroy(gameObject);
                return;
            }

            if (previewMat != null && target.PreviewTexture != null && previewMat.mainTexture != target.PreviewTexture)
            {
                previewMat.mainTexture = target.PreviewTexture;
                previewMat.SetTexture("_BaseMap", target.PreviewTexture);
            }

            if (!IsExpanded)
            {
                // Keep the Live View & Precise pill rock-steady while your finger or hand ray hovers it.
                if (toggleButton == null || !toggleButton.isHovered)
                    SnapRootToCamera(viewerOverride: null);
            }
            else
            {
                // If the user grabs and moves the camera by hand while Precise View is open,
                // re-anchor cleanly once they let go so sliders re-center around the new pose.
                if (target.IsGrabbed)
                {
                    wasTargetGrabbed = true;
                }
                else if (wasTargetGrabbed)
                {
                    wasTargetGrabbed = false;
                    ReanchorFromCamera(viewerOverride: null, repositionHud: true);
                }
            }
        }

        /// <summary>
        /// Center-precision cubic mapping: normalized [-1, +1] -> value in [-range, +range].
        /// Gives ~3x finer control near zero while still reaching full range smoothly.
        /// </summary>
        static float NormalizedToValue(float norm, float range)
        {
            norm = Mathf.Clamp(norm, -1f, 1f);
            if (Mathf.Abs(norm) < 0.025f) return 0f; // clean snap-to-zero deadzone
            float a = Mathf.Abs(norm);
            return Mathf.Sign(norm) * range * (0.28f * a + 0.72f * a * a * a);
        }

        /// <summary>Inverse of <see cref="NormalizedToValue"/> via fast bisection.</summary>
        static float ValueToNormalized(float val, float range)
        {
            if (range <= 1e-5f) return 0f;
            float targetAbs = Mathf.Clamp01(Mathf.Abs(val) / range);
            float lo = 0f, hi = 1f;
            for (int i = 0; i < 14; i++)
            {
                float mid = 0.5f * (lo + hi);
                if (0.28f * mid + 0.72f * mid * mid * mid < targetAbs) lo = mid;
                else hi = mid;
            }
            return Mathf.Sign(val) * 0.5f * (lo + hi);
        }

        void HandleSliderNormalized(bool isRotation, int axis, float norm)
        {
            if (!IsExpanded || target == null || target.IsGrabbed) return;
            float range = isRotation ? Spec.rotRange : Spec.posRange;
            float val = NormalizedToValue(norm, range);
            if (isRotation)
            {
                rotRows[axis].currentValue = val;
                UpdateRowVisual(ref rotRows[axis], val, isRotation: true);
            }
            else
            {
                posRows[axis].currentValue = val;
                UpdateRowVisual(ref posRows[axis], val, isRotation: false);
            }
            ApplyOffsetsToCamera();
        }

        void StepAxis(bool isRotation, int axis, int dir)
        {
            if (!IsExpanded || target == null || target.IsGrabbed) return;
            float step = isRotation ? Spec.rotStep : Spec.posStep;
            float range = isRotation ? Spec.rotRange : Spec.posRange;
            ref SliderRow row = ref (isRotation ? ref rotRows[axis] : ref posRows[axis]);
            float next = row.currentValue + dir * step;

            // If stepping past the current range, seamlessly re-anchor so you can keep nudging indefinitely.
            if (Mathf.Abs(next) > range)
            {
                ReanchorFromCamera(viewerOverride: null, repositionHud: false);
                next = dir * step;
            }

            suppressCallbacks = true;
            row.currentValue = next;
            if (row.slider != null) row.slider.Value = ValueToNormalized(next, range);
            UpdateRowVisual(ref row, next, isRotation);
            suppressCallbacks = false;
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

        void ReanchorFromCamera(Transform viewerOverride, bool repositionHud)
        {
            if (target == null) return;
            anchorPos = target.transform.position;
            anchorRot = target.transform.rotation;
            if (repositionHud) SnapRootToCamera(viewerOverride);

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
                Vector3 fwd = Vector3.ProjectOnPlane(target.transform.forward, Vector3.up);
                rot = fwd.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(fwd.normalized, Vector3.up) : Quaternion.identity;
            }
            transform.SetPositionAndRotation(camPos, rot);
        }

        void UpdateToggleVisuals()
        {
            if (toggleStyled != null)
            {
                toggleStyled.SetStyle(IsExpanded ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.PrimaryAmber);
                toggleStyled.SetLabel(IsExpanded ? "Done" : "Precise");
            }
            else if (toggleButton != null)
            {
                PathMenu.SetLabel(toggleButton, IsExpanded ? "Done" : "Precise");
            }
        }

        void UpdateScaleVisuals()
        {
            fineStyle?.SetStyle(CurrentScale == PrecisionScale.Fine ? VRMenuTheme.ButtonStyle.TabActive : VRMenuTheme.ButtonStyle.TabIdle);
            normalStyle?.SetStyle(CurrentScale == PrecisionScale.Normal ? VRMenuTheme.ButtonStyle.TabActive : VRMenuTheme.ButtonStyle.TabIdle);
            coarseStyle?.SetStyle(CurrentScale == PrecisionScale.Coarse ? VRMenuTheme.ButtonStyle.TabActive : VRMenuTheme.ButtonStyle.TabIdle);

            if (posHeader != null)
                posHeader.text = $"POSITION (LOCAL)  ·  {Spec.label} (±{Spec.posRange:0.##} m, step {Spec.posStep * 100f:0} cm)";
            if (rotHeader != null)
                rotHeader.text = $"ORIENTATION  ·  {Spec.label} (±{Spec.rotRange:0}°, step {Spec.rotStep:0.#}°)";
        }

        void UpdateRowVisual(ref SliderRow row, float value, bool isRotation)
        {
            float range = isRotation ? Spec.rotRange : Spec.posRange;
            float norm = ValueToNormalized(value, range);
            float halfW = row.trackWidth * 0.5f;
            float thumbX = norm * halfW;

            if (row.thumbDot != null)
                row.thumbDot.localPosition = new Vector3(thumbX, 0f, -0.005f);

            if (row.fillBar != null)
            {
                float fillW = Mathf.Max(Mathf.Abs(thumbX), 0.001f);
                row.fillBar.localPosition = new Vector3(thumbX * 0.5f, 0f, 0.001f);
                row.fillBar.localScale = new Vector3(fillW, 0.009f, 1f);
            }

            if (row.valueLabel != null)
            {
                row.valueLabel.text = isRotation
                    ? $"{value:+0.0;-0.0;0.0}°"
                    : $"{value:+0.00;-0.00;0.00} m";
            }
        }

        // --- Visual helpers ---------------------------------------------------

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
