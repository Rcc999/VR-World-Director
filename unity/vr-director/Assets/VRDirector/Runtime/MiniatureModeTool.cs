using System;
using System.Collections.Generic;
using System.Linq;
using GaussianSplatting.Runtime;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
#if UNITY_EDITOR
using UnityEngine.InputSystem;
#endif

namespace VRDirector
{
    /// <summary>
    /// World-in-Miniature (WIM) tabletop viewing and camera authoring mode:
    /// - The user stays inside the 1:1 scene while a scaled-down miniature of the scene
    ///   floats right in front of them inside an open-front, pure-black 3D diorama space
    ///   so every mesh, point cloud, Gaussian splat, camera, and path line is crisp and
    ///   readable against the 1:1 background.
    /// - Works across all scene types (Puffin depth meshes, 3DGS splats, point clouds,
    ///   and World State scenes), clipping zoomed geometry strictly to the black diorama box
    ///   and hiding 150 m sky domes so the core architecture stays unobstructed.
    /// - Hands-only gestures while active:
    ///     * One-hand empty-space pinch-drag: pan the miniature in 3D inside the box.
    ///     * Two-hand empty-space pinch: rotate (yaw), pan, and spread/pinch to zoom.
    ///     * Menu -> New camera: hold a pinchable miniature camera with live 1:1 preview
    ///       on its back AND a larger floating 1:1 viewfinder above the diorama; pinch to place.
    ///     * Pinch any placed miniature camera to move/rotate it in real time; edits sync
    ///       immediately to the canonical 1:1 cameras and Catmull-Rom path.
    /// - Leaving Miniature Mode always restores the exact 1:1 rig pose you stood at before entering.
    /// </summary>
    public class MiniatureModeTool : MonoBehaviour
    {
        [Header("Scene References")]
        public XROrigin origin;
        public VRLocomotion locomotion;
        public CameraPathTool cameraTool;
        public VRJumpTool jumpTool;
        public WorldState worldState;

        [Header("Materials & Shaders")]
        public Shader backdropShader;
        public Shader meshClipShader;
        public Shader pointCloudClipShader;
        public Shader lineClipShader;
        public Material bodyMaterial;
        public Material lineMaterial;
        public Material screenMaterial;
        public Material outlineMaterial;
        public TMP_FontAsset font;

        [Header("Diorama Box Layout (m)")]
        [Tooltip("Interior width, height, and depth of the black diorama box in front of you.")]
        public Vector3 boxSize = new(0.76f, 0.48f, 0.64f);
        [Tooltip("Horizontal distance from your eyes to the center of the diorama box (m).")]
        public float boxDistance = 0.78f;
        [Tooltip("Vertical offset from eye height to the center of the diorama box (m).")]
        public float boxHeightOffset = -0.18f;
        [Tooltip("Where a held miniature camera sits ahead of the right pinch point (m).")]
        public float holdDistance = 0.085f;

        [Header("Zoom & Manipulation")]
        public float minZoom = 0.4f;
        public float maxZoom = 14.0f;
        public float dragGain = 1.15f;
        public float dragStartDistance = 0.025f;

        [Header("Baked Focus Bounds (set by CameraToolsBuilder; auto-computed if false)")]
        public bool hasBakedBounds;
        public Vector3 bakedBoundsCenter;
        public Vector3 bakedBoundsSize;
        public bool bakedIndoorHint;

        public bool IsActive { get; private set; }
        public bool IsHolding => heldProxy != null;
        public bool CeilingCutEnabled => ceilingCutEnabled;
        public float CurrentZoom => zoom;
        public float CurrentWorldScale => baseScale * zoom;
        public Transform DioramaRoot => dioramaRoot;
        public Transform MiniWorldRoot => miniWorldRoot;

        // Global shader property IDs shared with MiniatureMesh / MiniaturePointCloud / MiniatureLine.
        static readonly int MiniBoxInvMatrixId = Shader.PropertyToID("_VRDMiniBoxInvMatrix");
        static readonly int MiniBoxHalfExtentsId = Shader.PropertyToID("_VRDMiniBoxHalfExtents");
        static readonly int MiniWorldInvMatrixId = Shader.PropertyToID("_VRDMiniWorldInvMatrix");
        static readonly int MiniCeilingCutEnabledId = Shader.PropertyToID("_VRDMiniCeilingCutEnabled");
        static readonly int MiniCeilingMaxYId = Shader.PropertyToID("_VRDMiniCeilingMaxY");

        // Diorama hierarchy
        Transform dioramaRoot;
        Transform miniWorldRoot;
        Transform proxiesRoot;
        MeshRenderer backdropRenderer;
        MeshFilter backdropFilter;
        Material backdropMat, frameMat, miniPathMat, beaconMat, viewfinderMat, viewfinderBorderMat, guideMat;
        LineRenderer miniPathLine;
        TextMeshPro headerLabel;

        // Floating viewfinder above the top-back rim of the diorama box (active when holding/grabbing a camera).
        GameObject viewfinderRoot;
        Renderer viewfinderScreenRenderer;
        TextMeshPro viewfinderLabel;

        // Dedicated 1:1 preview camera for a held (not-yet-placed) miniature camera.
        Camera heldPreviewCam;
        RenderTexture heldPreviewRT;

        // 1:1 "You are here" beacon inside the miniature.
        Transform userBeacon;
        Transform userBeaconDot;
        Transform userBeaconStem;
        LineRenderer userBeaconCone;

        // Cloned miniature scene objects
        bool miniatureBuilt;
        bool hasGaussianSplats;
        readonly List<(GameObject source, GameObject clone)> mirroredObjects = new();
        readonly List<Material> runtimeMaterials = new();
        readonly List<GaussianSplatRenderer> miniatureSplats = new();
        Transform splatBoxCutoutTransform;
        Transform splatCeilingCutoutTransform;
        GaussianCutout splatBoxCutout;
        GaussianCutout splatCeilingCutout;

        // Scene bounds & miniature camera framing state
        Bounds focusBounds;
        float baseScale = 0.05f;
        float zoom = 1f;
        float miniYaw;
        Vector3 focusPoint;
        bool ceilingCutEnabled;
        float ceilingCutY = 2.2f;

        // Saved 1:1 pose (always restored on Exit)
        Pose savedRigPose;
        bool hasSavedRigPose;
        bool interactive = true;

        // Synchronized camera proxies
        readonly List<MiniatureCameraProxy> proxies = new();
        MiniatureCameraProxy heldProxy;
        int activeGrabIndex = -1;
        bool suppressingSync;

        // Hands-only diorama manipulation
        enum HandMode { None, Undecided, Drag }
        class HandState
        {
            public HandInput input;
            public List<XRBaseInteractor> interactors;
            public HandMode mode;
            public Vector3 startPos, lastPos;
        }
        readonly HandState[] hands = { new(), new() };
        Vector3 lastMid, lastSpan;
        float lastSpanDist;
        bool twoHanded;
        float heldStartedAt;
        const float PlaceGraceSeconds = 0.2f;
        const int PathSamplesPerSegment = 20;

#if UNITY_EDITOR
        float editorYaw, editorPitch;
        bool editorCameraInitialized;
        float editorAimDepth;
        HelpPanel cachedHelpPanel;
#endif

        void Awake()
        {
            if (origin == null) origin = FindFirstObjectByType<XROrigin>();
            if (locomotion == null && origin != null) locomotion = origin.GetComponent<VRLocomotion>();
            if (cameraTool == null) cameraTool = FindFirstObjectByType<CameraPathTool>();
            if (jumpTool == null) jumpTool = FindFirstObjectByType<VRJumpTool>();
            if (worldState == null) worldState = FindFirstObjectByType<WorldState>();

            for (int h = 0; h < 2; h++)
            {
                hands[h].input = new HandInput((Hand)h);
                hands[h].interactors = origin != null
                    ? HandInput.InteractorsOf(origin, (Hand)h)
                    : new List<XRBaseInteractor>();
            }
        }

        void OnEnable()
        {
            foreach (var h in hands) h.input.Enable();
            if (cameraTool != null) cameraTool.OnCamerasChanged += HandleCanonicalCamerasChanged;
        }

        void OnDisable()
        {
            if (IsActive) Exit();
            foreach (var h in hands) h.input.Disable();
            if (cameraTool != null) cameraTool.OnCamerasChanged -= HandleCanonicalCamerasChanged;
        }

        void OnDestroy()
        {
            UnregisterSplatBackdrop();
            if (heldPreviewCam != null) heldPreviewCam.targetTexture = null;
            if (heldPreviewRT != null) heldPreviewRT.Release();
            foreach (var m in runtimeMaterials)
                MiniatureCameraProxy.SafeDestroy(m);
            runtimeMaterials.Clear();
        }

        // --- Public API -------------------------------------------------------

        public void Toggle()
        {
            if (IsActive) Exit();
            else Enter();
        }

        public void Enter()
        {
            if (!interactive || IsActive || origin == null) return;

            if (jumpTool != null) jumpTool.StopMotion();
            if (cameraTool != null && cameraTool.IsHolding) cameraTool.CancelHeld();

#if UNITY_EDITOR
            EnsureEditorCamera();
#endif
            savedRigPose = new Pose(origin.transform.position, origin.transform.rotation);
            hasSavedRigPose = true;

            EnsureDioramaBuilt();
            PositionDioramaInFrontOfUser();
            ResetView(alignToUserHeading: true);

            IsActive = true;
            dioramaRoot.gameObject.SetActive(true);
            SyncBackdropMode();

            if (locomotion != null) locomotion.enabled = false;
            if (jumpTool != null) jumpTool.SetInteractive(false);
            if (cameraTool != null)
            {
                cameraTool.SetCamerasGrabbable(false);
                cameraTool.SetVisualsVisible(false);
            }

            RebuildCameraProxies();
            UpdateWorldTransform();
            PushShaderGlobals();
            UpdateMiniaturePath();
            UpdateUserBeacon();
            UpdateHeaderLabel();
        }

        public void Exit()
        {
            if (!IsActive) return;

            CancelHeld();
            ReleaseGrabbedPreview();
            UnregisterSplatBackdrop();

            IsActive = false;
            if (dioramaRoot != null) dioramaRoot.gameObject.SetActive(false);

            if (hasSavedRigPose && origin != null)
                origin.transform.SetPositionAndRotation(savedRigPose.position, savedRigPose.rotation);
            hasSavedRigPose = false;

            if (locomotion != null) locomotion.enabled = true;
            if (jumpTool != null) jumpTool.SetInteractive(interactive);
            if (cameraTool != null)
            {
                cameraTool.SetVisualsVisible(true);
                cameraTool.SetCamerasGrabbable(interactive);
            }

            twoHanded = false;
            foreach (var h in hands) h.mode = HandMode.None;
        }

        /// <summary>Locks or unlocks Miniature Mode (e.g. while ShotRenderer renders or rides).</summary>
        public void SetInteractive(bool on)
        {
            interactive = on;
            if (!on && IsActive) Exit();
        }

        /// <summary>Resets miniature pan, zoom, and rotation to the default fitted tabletop view.</summary>
        public void ResetView(bool alignToUserHeading = true)
        {
            focusPoint = focusBounds.center;
            zoom = 1f;
            if (alignToUserHeading && dioramaRoot != null)
            {
                // Align miniature world heading with diorama forward so "straight ahead in 1:1"
                // matches "straight ahead in the miniature".
                miniYaw = -dioramaRoot.eulerAngles.y;
            }
            else
            {
                miniYaw = 0f;
            }
            UpdateWorldTransform();
            PushShaderGlobals();
        }

        /// <summary>Toggles ceiling / roof cutaway on/off for looking into indoor rooms from above.</summary>
        public void ToggleCeilingCut() => SetCeilingCut(!ceilingCutEnabled);

        public void SetCeilingCut(bool enabledCut)
        {
            ceilingCutEnabled = enabledCut;
            UpdateSplatCutouts();
            PushShaderGlobals();
            UpdateHeaderLabel();
        }

        /// <summary>Programmatically adjust zoom (used by gestures, Editor preview, and visual tests).</summary>
        public void SetZoom(float targetZoom)
        {
            zoom = Mathf.Clamp(targetZoom, minZoom, maxZoom);
            UpdateWorldTransform();
            PushShaderGlobals();
            UpdateHeaderLabel();
        }

        public void SetYaw(float degrees)
        {
            miniYaw = degrees;
            UpdateWorldTransform();
            PushShaderGlobals();
        }

        public void SetFocusPoint(Vector3 canonicalPoint)
        {
            focusPoint = canonicalPoint;
            UpdateWorldTransform();
            PushShaderGlobals();
        }

        /// <summary>Spawns a pinchable miniature camera in the right hand with live 1:1 preview.</summary>
        public void NewCamera()
        {
            if (!IsActive || heldProxy != null || cameraTool == null) return;
            EnsureHeldPreviewCamera();
            heldProxy = MiniatureCameraProxy.Create(proxiesRoot, bodyMaterial, lineMaterial, screenMaterial, font, outlineMaterial);
            heldProxy.name = "Held Mini Camera";
            heldProxy.SetNumber(cameraTool.Cameras.Count + 1);
            heldProxy.SetHighlight(true);
            heldProxy.SetGrabbable(false);
            heldProxy.SetPreviewTexture(heldPreviewRT);
            heldStartedAt = Time.time;
#if UNITY_EDITOR
            editorAimDepth = boxDistance;
#endif
            FollowHeldHand(snap: true);
        }

        public void CancelHeld()
        {
            if (heldProxy == null) return;
            MiniatureCameraProxy.SafeDestroy(heldProxy.gameObject);
            heldProxy = null;
            if (heldPreviewCam != null) heldPreviewCam.enabled = false;
            HideViewfinderIfIdle();
        }

        /// <summary>Updates miniature transform, shader clipping, proxies, path, beacon, and label synchronously (used by Editor visual tests).</summary>
        public void RefreshVisualsNow(int previewCameraIndex = -1)
        {
            if (!IsActive) return;
            MirrorSourceVisibility();
            UpdateWorldTransform();
            PushShaderGlobals();
            UpdateSplatCutouts();
            if (cameraTool != null && proxies.Count != cameraTool.Cameras.Count)
                RebuildCameraProxies();
            else
                SyncProxiesFromCanonical();
            UpdateMiniaturePath();
            UpdateUserBeacon();
            UpdateHeaderLabel();

            if (cameraTool != null && previewCameraIndex >= 0 && previewCameraIndex < cameraTool.Cameras.Count)
            {
                var c = cameraTool.Cameras[previewCameraIndex];
                if (c != null)
                {
                    EnsureHeldPreviewCamera();
                    heldPreviewCam.transform.SetPositionAndRotation(c.transform.position, c.transform.rotation);
                    heldPreviewCam.Render();
                    if (previewCameraIndex < proxies.Count && proxies[previewCameraIndex] != null)
                    {
                        proxies[previewCameraIndex].SetHighlight(true);
                        proxies[previewCameraIndex].SetPreviewTexture(heldPreviewRT);
                    }
                    ShowViewfinder(heldPreviewRT, $"Camera #{previewCameraIndex + 1}  ·  1:1 Viewfinder");
                }
            }
            else
            {
                foreach (var p in proxies) if (p != null) p.SetHighlight(false);
                if (viewfinderRoot != null) viewfinderRoot.SetActive(false);
            }
        }

        // --- Update loop ------------------------------------------------------

        void Update()
        {
            for (int h = 0; h < 2; h++) hands[h].input.Update();

#if UNITY_EDITOR
            UpdateEditorPreview();
#endif
            if (!IsActive) return;

            MirrorSourceVisibility();
            UpdateCameraSyncAndEditing();
            UpdateHandManipulation();
            UpdateWorldTransform();
            PushShaderGlobals();
            UpdateMiniaturePath();
            UpdateUserBeacon();
            UpdateHeaderLabel();
        }

        void HandleCanonicalCamerasChanged()
        {
            if (!IsActive || suppressingSync) return;
            RebuildCameraProxies();
        }

        // --- Diorama construction & scene cloning -----------------------------

        void EnsureDioramaBuilt()
        {
            if (miniatureBuilt) return;
            miniatureBuilt = true;

            var rootGo = new GameObject("Miniature Diorama");
            rootGo.transform.SetParent(transform, false);
            dioramaRoot = rootGo.transform;

            BuildBackdropAndFrame();
            BuildViewfinder();

            var worldGo = new GameObject("Mini World Root");
            worldGo.transform.SetParent(dioramaRoot, false);
            miniWorldRoot = worldGo.transform;

            var proxiesGo = new GameObject("Mini Cameras");
            proxiesGo.transform.SetParent(dioramaRoot, false);
            proxiesRoot = proxiesGo.transform;

            BuildMiniaturePathLine();
            BuildUserBeacon();

            CloneSceneIntoMiniature();
            ComputeFitBounds();
            ConfigureDefaultCeilingCut();
            BuildSplatCutoutsIfNeeded();

            dioramaRoot.gameObject.SetActive(false);
        }

        void BuildBackdropAndFrame()
        {
            // Pure-black inward-facing diorama cube (Cull Front: near faces open, far faces black).
            var backdropGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            backdropGo.name = "Black Diorama Space";
            MiniatureCameraProxy.SafeDestroy(backdropGo.GetComponent<Collider>());
            backdropGo.transform.SetParent(dioramaRoot, false);
            backdropGo.transform.localScale = boxSize;
            backdropFilter = backdropGo.GetComponent<MeshFilter>();
            backdropRenderer = backdropGo.GetComponent<MeshRenderer>();
            backdropRenderer.shadowCastingMode = ShadowCastingMode.Off;
            backdropRenderer.receiveShadows = false;

            Shader bgShader = backdropShader != null ? backdropShader : Shader.Find("VRDirector/MiniatureBackdrop");
            backdropMat = new Material(bgShader != null ? bgShader : Shader.Find("Universal Render Pipeline/Unlit"));
            backdropMat.SetColor("_BaseColor", Color.black);
            runtimeMaterials.Add(backdropMat);
            backdropRenderer.sharedMaterial = backdropMat;

            // Sleek architectural wireframe outlining all 12 edges of the black diorama box.
            frameMat = MiniatureCameraProxy.MakeOverlayOpaque(lineMaterial, new Color(0.28f, 0.72f, 0.92f, 1f), 2555);
            runtimeMaterials.Add(frameMat);

            var frameGo = new GameObject("Diorama Frame");
            frameGo.transform.SetParent(dioramaRoot, false);
            Vector3 h = boxSize * 0.5f;
            float thickness = 0.0032f;

            // 4 X-edges
            for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                    AddFrameEdge(frameGo.transform, new Vector3(0f, sy * h.y, sz * h.z),
                                 new Vector3(boxSize.x + thickness, thickness, thickness));
            // 4 Y-edges
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                    AddFrameEdge(frameGo.transform, new Vector3(sx * h.x, 0f, sz * h.z),
                                 new Vector3(thickness, boxSize.y + thickness, thickness));
            // 4 Z-edges
            for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                    AddFrameEdge(frameGo.transform, new Vector3(sx * h.x, sy * h.y, 0f),
                                 new Vector3(thickness, thickness, boxSize.z + thickness));

            // Compact dark pill + status caption neatly along the bottom-front rim
            // (so it never overlaps the floating 1:1 viewfinder mounted above the top rim).
            var headerRoot = new GameObject("Header Pill");
            headerRoot.transform.SetParent(dioramaRoot, false);
            headerRoot.transform.localPosition = new Vector3(0f, -h.y - 0.026f, -h.z);
            headerRoot.transform.localRotation = Quaternion.identity;

            var pillMat = MiniatureCameraProxy.MakeOverlayOpaque(bodyMaterial, new Color(0.03f, 0.05f, 0.08f, 1f), 2556);
            runtimeMaterials.Add(pillMat);
            var pillBg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            pillBg.name = "Pill Backing";
            MiniatureCameraProxy.SafeDestroy(pillBg.GetComponent<Collider>());
            pillBg.transform.SetParent(headerRoot.transform, false);
            pillBg.transform.localPosition = new Vector3(0f, 0f, 0.002f);
            pillBg.transform.localScale = new Vector3(boxSize.x * 0.88f, 0.034f, 1f);
            var pillRenderer = pillBg.GetComponent<Renderer>();
            pillRenderer.sharedMaterial = pillMat;
            pillRenderer.shadowCastingMode = ShadowCastingMode.Off;
            pillRenderer.receiveShadows = false;

            headerLabel = new GameObject("Header Label").AddComponent<TextMeshPro>();
            headerLabel.transform.SetParent(headerRoot.transform, false);
            headerLabel.transform.localPosition = Vector3.zero;
            headerLabel.font = font;
            headerLabel.fontSize = 0.175f;
            headerLabel.color = new Color(0.84f, 0.96f, 1f, 1f);
            headerLabel.alignment = TextAlignmentOptions.Center;
            headerLabel.rectTransform.sizeDelta = new Vector2(boxSize.x * 0.86f, 0.032f);
        }

        void AddFrameEdge(Transform parent, Vector3 localPos, Vector3 localScale)
        {
            var bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
            bar.name = "Edge";
            MiniatureCameraProxy.SafeDestroy(bar.GetComponent<Collider>());
            bar.transform.SetParent(parent, false);
            bar.transform.localPosition = localPos;
            bar.transform.localScale = localScale;
            var r = bar.GetComponent<Renderer>();
            r.sharedMaterial = frameMat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        void BuildViewfinder()
        {
            // Larger floating 1:1 viewfinder mounted neatly above the top-back rim when placing/editing a camera.
            viewfinderRoot = new GameObject("Floating Viewfinder");
            viewfinderRoot.transform.SetParent(dioramaRoot, false);
            Vector3 h = boxSize * 0.5f;
            float vw = 0.36f, vh = vw / PathCamera.Aspect;
            viewfinderRoot.transform.localPosition = new Vector3(0f, h.y + vh * 0.5f + 0.042f, h.z * 0.22f);
            viewfinderRoot.transform.localRotation = Quaternion.Euler(10f, 0f, 0f); // tilted slightly toward viewer

            viewfinderBorderMat = MiniatureCameraProxy.MakeOverlayOpaque(bodyMaterial, new Color(0.18f, 0.55f, 0.72f, 1f), 2568);
            viewfinderMat = MiniatureCameraProxy.MakeOverlayOpaque(screenMaterial, Color.white, 2570);
            guideMat = MiniatureCameraProxy.MakeOverlayOpaque(lineMaterial, new Color(1f, 1f, 1f, 0.75f), 2572);
            runtimeMaterials.Add(viewfinderBorderMat);
            runtimeMaterials.Add(viewfinderMat);
            runtimeMaterials.Add(guideMat);

            var border = GameObject.CreatePrimitive(PrimitiveType.Quad);
            border.name = "Border";
            MiniatureCameraProxy.SafeDestroy(border.GetComponent<Collider>());
            border.transform.SetParent(viewfinderRoot.transform, false);
            border.transform.localPosition = new Vector3(0f, 0f, 0.002f);
            border.transform.localScale = new Vector3(vw + 0.012f, vh + 0.012f, 1f);
            border.GetComponent<Renderer>().sharedMaterial = viewfinderBorderMat;

            var screen = GameObject.CreatePrimitive(PrimitiveType.Quad);
            screen.name = "Screen";
            MiniatureCameraProxy.SafeDestroy(screen.GetComponent<Collider>());
            screen.transform.SetParent(viewfinderRoot.transform, false);
            screen.transform.localScale = new Vector3(vw, vh, 1f);
            viewfinderScreenRenderer = screen.GetComponent<Renderer>();
            viewfinderScreenRenderer.sharedMaterial = viewfinderMat;

            // Subtle rule-of-thirds guides across the viewfinder.
            AddGuideBar(viewfinderRoot.transform, new Vector3(-vw / 6f, 0f, -0.001f), new Vector3(0.001f, vh, 1f));
            AddGuideBar(viewfinderRoot.transform, new Vector3(vw / 6f, 0f, -0.001f), new Vector3(0.001f, vh, 1f));
            AddGuideBar(viewfinderRoot.transform, new Vector3(0f, -vh / 6f, -0.001f), new Vector3(vw, 0.001f, 1f));
            AddGuideBar(viewfinderRoot.transform, new Vector3(0f, vh / 6f, -0.001f), new Vector3(vw, 0.001f, 1f));

            var capBgMat = MiniatureCameraProxy.MakeOverlayOpaque(bodyMaterial, new Color(0.03f, 0.05f, 0.08f, 1f), 2569);
            runtimeMaterials.Add(capBgMat);
            var capBg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            capBg.name = "Caption Backing";
            MiniatureCameraProxy.SafeDestroy(capBg.GetComponent<Collider>());
            capBg.transform.SetParent(viewfinderRoot.transform, false);
            capBg.transform.localPosition = new Vector3(0f, vh * 0.5f + 0.024f, 0.001f);
            capBg.transform.localScale = new Vector3(vw + 0.012f, 0.032f, 1f);
            capBg.GetComponent<Renderer>().sharedMaterial = capBgMat;

            viewfinderLabel = new GameObject("Caption").AddComponent<TextMeshPro>();
            viewfinderLabel.transform.SetParent(viewfinderRoot.transform, false);
            viewfinderLabel.transform.localPosition = new Vector3(0f, vh * 0.5f + 0.024f, -0.001f);
            viewfinderLabel.font = font;
            viewfinderLabel.fontSize = 0.165f;
            viewfinderLabel.color = new Color(1f, 0.90f, 0.48f, 1f);
            viewfinderLabel.alignment = TextAlignmentOptions.Center;
            viewfinderLabel.rectTransform.sizeDelta = new Vector2(vw + 0.04f, 0.032f);

            viewfinderRoot.SetActive(false);
        }

        void AddGuideBar(Transform parent, Vector3 pos, Vector3 scale)
        {
            var g = GameObject.CreatePrimitive(PrimitiveType.Quad);
            g.name = "RuleOfThirds";
            MiniatureCameraProxy.SafeDestroy(g.GetComponent<Collider>());
            g.transform.SetParent(parent, false);
            g.transform.localPosition = pos;
            g.transform.localScale = scale;
            g.GetComponent<Renderer>().sharedMaterial = guideMat;
        }

        void BuildMiniaturePathLine()
        {
            Shader ls = lineClipShader != null ? lineClipShader : Shader.Find("VRDirector/MiniatureLine");
            miniPathMat = new Material(ls != null ? ls : Shader.Find("Universal Render Pipeline/Unlit"));
            // Warm bright gold-white so the Catmull-Rom trajectory stands out distinctly from cyan view cones.
            Color pathColor = new(1f, 0.90f, 0.35f, 1f);
            miniPathMat.SetColor("_BaseColor", pathColor);
            miniPathMat.color = pathColor;
            runtimeMaterials.Add(miniPathMat);

            var go = new GameObject("Mini Path");
            go.transform.SetParent(dioramaRoot, false);
            miniPathLine = go.AddComponent<LineRenderer>();
            miniPathLine.useWorldSpace = true;
            miniPathLine.widthMultiplier = 0.0068f;
            miniPathLine.sharedMaterial = miniPathMat;
            miniPathLine.shadowCastingMode = ShadowCastingMode.Off;
            miniPathLine.receiveShadows = false;
            miniPathLine.positionCount = 0;
        }

        void BuildUserBeacon()
        {
            // Compact "You are here" marker showing where you stand & look in the 1:1 world.
            var root = new GameObject("User Beacon");
            root.transform.SetParent(dioramaRoot, false);
            userBeacon = root.transform;

            beaconMat = MiniatureCameraProxy.MakeOverlayOpaque(bodyMaterial, new Color(0.25f, 1f, 0.55f, 1f), 2562);
            runtimeMaterials.Add(beaconMat);

            var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            dot.name = "Head";
            MiniatureCameraProxy.SafeDestroy(dot.GetComponent<Collider>());
            dot.transform.SetParent(userBeacon, false);
            dot.transform.localScale = Vector3.one * 0.018f;
            dot.GetComponent<Renderer>().sharedMaterial = beaconMat;
            userBeaconDot = dot.transform;

            var stem = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            stem.name = "Stem";
            MiniatureCameraProxy.SafeDestroy(stem.GetComponent<Collider>());
            stem.transform.SetParent(userBeacon, false);
            stem.GetComponent<Renderer>().sharedMaterial = beaconMat;
            userBeaconStem = stem.transform;

            userBeaconCone = new GameObject("Gaze Wedge").AddComponent<LineRenderer>();
            userBeaconCone.transform.SetParent(userBeacon, false);
            userBeaconCone.useWorldSpace = false;
            userBeaconCone.widthMultiplier = 0.002f;
            userBeaconCone.sharedMaterial = beaconMat;
            userBeaconCone.positionCount = 3;
            userBeaconCone.SetPositions(new[]
            {
                new Vector3(-0.025f, 0f, 0.045f),
                Vector3.zero,
                new Vector3(0.025f, 0f, 0.045f),
            });
        }

        void CloneSceneIntoMiniature()
        {
            int sceneLayer = SceneLayers.Scene;
            if (sceneLayer < 0) return;

            Shader meshShader = meshClipShader != null ? meshClipShader : Shader.Find("VRDirector/MiniatureMesh");
            Shader pcShader = pointCloudClipShader != null ? pointCloudClipShader : Shader.Find("VRDirector/MiniaturePointCloud");

            // 1) Clone all MeshRenderers on the Scene layer (Puffin depth meshes, point clouds, WorldStates).
            var allRenderers = FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var srcRenderer in allRenderers)
            {
                if (srcRenderer == null || srcRenderer.gameObject.layer != sceneLayer) continue;
                if (srcRenderer.transform.IsChildOf(dioramaRoot)) continue;
                if (IsSkyDomeObject(srcRenderer.gameObject)) continue;

                var srcFilter = srcRenderer.GetComponent<MeshFilter>();
                if (srcFilter == null || srcFilter.sharedMesh == null) continue;

                var cloneGo = new GameObject($"Mini_{srcRenderer.gameObject.name}");
                cloneGo.transform.SetParent(miniWorldRoot, false);
                cloneGo.transform.localPosition = srcRenderer.transform.position;
                cloneGo.transform.localRotation = srcRenderer.transform.rotation;
                cloneGo.transform.localScale = srcRenderer.transform.lossyScale;

                cloneGo.AddComponent<MeshFilter>().sharedMesh = srcFilter.sharedMesh;
                var dstRenderer = cloneGo.AddComponent<MeshRenderer>();
                dstRenderer.shadowCastingMode = ShadowCastingMode.Off;
                dstRenderer.receiveShadows = false;
                dstRenderer.lightProbeUsage = LightProbeUsage.Off;
                dstRenderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

                var srcMats = srcRenderer.sharedMaterials;
                var dstMats = new Material[srcMats.Length];
                for (int i = 0; i < srcMats.Length; i++)
                    dstMats[i] = CreateMiniatureMaterial(srcMats[i], meshShader, pcShader);
                dstRenderer.sharedMaterials = dstMats;

                cloneGo.SetActive(srcRenderer.gameObject.activeInHierarchy);
                mirroredObjects.Add((srcRenderer.gameObject, cloneGo));
            }

            // 2) Clone all GaussianSplatRenderers on the Scene layer (3DGS room, Puffin splat worlds).
            var allSplats = FindObjectsByType<GaussianSplatRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var srcSplat in allSplats)
            {
                if (srcSplat == null || srcSplat.gameObject.layer != sceneLayer) continue;
                if (srcSplat.transform.IsChildOf(dioramaRoot)) continue;
                if (srcSplat.m_Asset == null) continue;

                var cloneGo = new GameObject($"Mini_{srcSplat.gameObject.name}");
                cloneGo.SetActive(false); // configure before OnEnable initializes GPU buffers
                cloneGo.transform.SetParent(miniWorldRoot, false);
                cloneGo.transform.localPosition = srcSplat.transform.position;
                cloneGo.transform.localRotation = srcSplat.transform.rotation;
                cloneGo.transform.localScale = srcSplat.transform.lossyScale;
                cloneGo.layer = 0; // Default layer: hidden from ShotRenderer & PathCamera preview cameras

                var dst = cloneGo.AddComponent<GaussianSplatRenderer>();
                dst.m_Asset = srcSplat.m_Asset;
                dst.m_RenderOrder = 10; // Stage 3 overlay pass: renders after black diorama backdrop
                dst.m_SplatScale = srcSplat.m_SplatScale;
                dst.m_OpacityScale = srcSplat.m_OpacityScale;
                dst.m_SHOrder = srcSplat.m_SHOrder;
                dst.m_SHOnly = srcSplat.m_SHOnly;
                dst.m_SortNthFrame = srcSplat.m_SortNthFrame;
                dst.m_AdaptiveSort = srcSplat.m_AdaptiveSort;
                dst.m_QuadExtent = srcSplat.m_QuadExtent;
                dst.m_HighPrecisionRT = srcSplat.m_HighPrecisionRT;
                dst.m_RuntimeHalfPrecisionSH = srcSplat.m_RuntimeHalfPrecisionSH;
                dst.m_SHLodEnabled = srcSplat.m_SHLodEnabled;
                dst.m_RenderScale = Mathf.Max(srcSplat.m_RenderScale, 0.75f);
                dst.m_ContributionCullThreshold = srcSplat.m_ContributionCullThreshold;
                dst.m_SortPasses = srcSplat.m_SortPasses;
                dst.m_ShaderSplats = srcSplat.m_ShaderSplats;
                dst.m_ShaderComposite = srcSplat.m_ShaderComposite;
                dst.m_ShaderDebugPoints = srcSplat.m_ShaderDebugPoints;
                dst.m_ShaderDebugBoxes = srcSplat.m_ShaderDebugBoxes;
                dst.m_CSSplatUtilities = srcSplat.m_CSSplatUtilities;

                cloneGo.SetActive(srcSplat.gameObject.activeInHierarchy);
                miniatureSplats.Add(dst);
                mirroredObjects.Add((srcSplat.gameObject, cloneGo));
                hasGaussianSplats = true;
            }
        }

        Material CreateMiniatureMaterial(Material src, Shader meshShader, Shader pcShader)
        {
            bool isPointCloud = src != null && src.shader != null && src.shader.name.Contains("PointCloud");
            if (isPointCloud && pcShader != null)
            {
                var mat = new Material(pcShader);
                if (src.HasProperty("_SizeScale")) mat.SetFloat("_SizeScale", src.GetFloat("_SizeScale"));
                if (src.HasProperty("_SizePerMeter")) mat.SetFloat("_SizePerMeter", src.GetFloat("_SizePerMeter"));
                if (src.HasProperty("_MinSize")) mat.SetFloat("_MinSize", src.GetFloat("_MinSize"));
                if (src.HasProperty("_CaptureOrigin")) mat.SetVector("_CaptureOrigin", src.GetVector("_CaptureOrigin"));
                runtimeMaterials.Add(mat);
                return mat;
            }

            var meshMat = new Material(meshShader != null ? meshShader : Shader.Find("Universal Render Pipeline/Unlit"));
            if (src != null)
            {
                if (src.HasProperty("_BaseMap") && src.GetTexture("_BaseMap") != null)
                    meshMat.SetTexture("_BaseMap", src.GetTexture("_BaseMap"));
                else if (src.mainTexture != null)
                    meshMat.SetTexture("_BaseMap", src.mainTexture);

                if (src.HasProperty("_BaseColor"))
                    meshMat.SetColor("_BaseColor", src.GetColor("_BaseColor"));
                else if (src.HasProperty("_Color"))
                    meshMat.SetColor("_BaseColor", src.color);
            }
            runtimeMaterials.Add(meshMat);
            return meshMat;
        }

        void BuildSplatCutoutsIfNeeded()
        {
            if (!hasGaussianSplats) return;

            // Cutout 0 (evaluated FIRST in SplatUtilities.compute): optional ceiling slab (invert = true -> cuts above ceilingCutY).
            var ceilGo = new GameObject("Splat Ceiling Cutout");
            ceilGo.transform.SetParent(miniWorldRoot, false);
            splatCeilingCutoutTransform = ceilGo.transform;
            splatCeilingCutout = ceilGo.AddComponent<GaussianCutout>();
            splatCeilingCutout.m_Type = GaussianCutout.Type.Box;
            splatCeilingCutout.m_Invert = true;

            // Cutout 1 (evaluated SECOND): diorama box keep-volume (invert = false -> keeps inside [-1, +1]^3).
            // Slightly inset (0.45 vs 0.50) so wide edge splat ellipses stay neatly inside the cyan diorama frame.
            var boxGo = new GameObject("Splat Diorama Cutout");
            boxGo.transform.SetParent(dioramaRoot, false);
            splatBoxCutoutTransform = boxGo.transform;
            splatBoxCutoutTransform.localPosition = Vector3.zero;
            splatBoxCutoutTransform.localRotation = Quaternion.identity;
            splatBoxCutoutTransform.localScale = boxSize * 0.45f; // GaussianCutout box spans [-1, +1]
            splatBoxCutout = boxGo.AddComponent<GaussianCutout>();
            splatBoxCutout.m_Type = GaussianCutout.Type.Box;
            splatBoxCutout.m_Invert = false;

            var cutouts = new[] { splatCeilingCutout, splatBoxCutout };
            foreach (var gs in miniatureSplats)
                if (gs != null) gs.m_Cutouts = cutouts;

            UpdateSplatCutouts();
        }

        void UpdateSplatCutouts()
        {
            if (!hasGaussianSplats) return;
            if (splatBoxCutoutTransform != null)
                splatBoxCutoutTransform.localScale = boxSize * 0.45f;
            if (splatCeilingCutout != null && splatCeilingCutoutTransform != null)
            {
                splatCeilingCutout.enabled = ceilingCutEnabled;
                const float slabHalfHeight = 50f;
                splatCeilingCutoutTransform.localPosition = new Vector3(0f, ceilingCutY + slabHalfHeight, 0f);
                splatCeilingCutoutTransform.localRotation = Quaternion.identity;
                splatCeilingCutoutTransform.localScale = new Vector3(100f, slabHalfHeight, 100f);
            }
        }

        void SyncBackdropMode()
        {
            if (backdropRenderer == null) return;
            if (hasGaussianSplats)
            {
                // In Gaussian Splat scenes, GaussianSplatURPFeature draws the backdrop directly
                // between the 1:1 splat pass and the miniature splat pass.
                backdropRenderer.enabled = false;
                GaussianSplatRenderer.s_OverlayBackdropMesh = backdropFilter != null ? backdropFilter.sharedMesh : null;
                GaussianSplatRenderer.s_OverlayBackdropTransform = backdropRenderer.transform;
                GaussianSplatRenderer.s_OverlayBackdropMaterial = backdropMat;
            }
            else
            {
                backdropRenderer.enabled = true;
                UnregisterSplatBackdrop();
            }
        }

        void UnregisterSplatBackdrop()
        {
            if (GaussianSplatRenderer.s_OverlayBackdropTransform == (backdropRenderer != null ? backdropRenderer.transform : null))
            {
                GaussianSplatRenderer.s_OverlayBackdropMesh = null;
                GaussianSplatRenderer.s_OverlayBackdropTransform = null;
                GaussianSplatRenderer.s_OverlayBackdropMaterial = null;
            }
        }

        void MirrorSourceVisibility()
        {
            for (int i = 0; i < mirroredObjects.Count; i++)
            {
                var (src, clone) = mirroredObjects[i];
                if (src == null || clone == null) continue;
                bool active = src.activeInHierarchy;
                if (clone.activeSelf != active) clone.SetActive(active);
            }
        }

        static bool IsSkyDomeObject(GameObject go)
        {
            for (var t = go.transform; t != null; t = t.parent)
                if (t.name.IndexOf("dome", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        // --- Bounds & auto-fit ------------------------------------------------

        void ComputeFitBounds()
        {
            if (hasBakedBounds && bakedBoundsSize.sqrMagnitude > 0.01f)
            {
                focusBounds = new Bounds(bakedBoundsCenter, bakedBoundsSize);
            }
            else
            {
                focusBounds = ComputeRuntimeFallbackBounds();
            }

            // Fit core focus bounds inside ~86% of the diorama box while preserving aspect ratio.
            Vector3 s = focusBounds.size;
            float sx = (boxSize.x * 0.86f) / Mathf.Max(s.x, 0.5f);
            float sy = (boxSize.y * 0.84f) / Mathf.Max(s.y, 0.5f);
            float sz = (boxSize.z * 0.86f) / Mathf.Max(s.z, 0.5f);
            baseScale = Mathf.Clamp(Mathf.Min(sx, Mathf.Min(sy, sz)), 0.002f, 0.5f);
        }

        Bounds ComputeRuntimeFallbackBounds()
        {
            int sceneLayer = SceneLayers.Scene;
            bool hasTight = false;
            Bounds tight = default;
            bool hasAny = false;
            Bounds any = default;

            foreach (var r in FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (r.gameObject.layer != sceneLayer || r.transform.IsChildOf(dioramaRoot)) continue;
                if (IsSkyDomeObject(r.gameObject)) continue;
                Bounds b = r.bounds;
                if (!hasAny) { any = b; hasAny = true; } else any.Encapsulate(b);

                // Ignore sky-polluted views (> 50 m extent) when computing core walkable bounds.
                float maxDim = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                if (maxDim < 50f)
                {
                    if (!hasTight) { tight = b; hasTight = true; } else tight.Encapsulate(b);
                }
            }

            foreach (var gs in FindObjectsByType<GaussianSplatRenderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (gs.gameObject.layer != sceneLayer || gs.transform.IsChildOf(dioramaRoot) || gs.m_Asset == null) continue;
                Bounds b = TransformBounds(gs.transform.localToWorldMatrix,
                                           new Bounds((gs.m_Asset.boundsMin + gs.m_Asset.boundsMax) * 0.5f,
                                                      gs.m_Asset.boundsMax - gs.m_Asset.boundsMin));
                // Clamp extreme splat floaters around the origin so the room fills the diorama nicely.
                Vector3 min = Vector3.Max(b.min, new Vector3(-6f, -0.5f, -6f));
                Vector3 max = Vector3.Min(b.max, new Vector3(6f, 3.8f, 6f));
                if (max.x > min.x && max.y > min.y && max.z > min.z)
                {
                    var clamped = new Bounds((min + max) * 0.5f, max - min);
                    if (!hasTight) { tight = clamped; hasTight = true; } else tight.Encapsulate(clamped);
                }
                if (!hasAny) { any = b; hasAny = true; } else any.Encapsulate(b);
            }

            if (hasTight) return tight;
            if (hasAny)
            {
                // Sky-polluted outdoor fallback: frame a 32 m core box around the origin.
                Vector3 min = Vector3.Max(any.min, new Vector3(-18f, -0.5f, -12f));
                Vector3 max = Vector3.Min(any.max, new Vector3(18f, 12f, 22f));
                return new Bounds((min + max) * 0.5f, Vector3.Max(max - min, Vector3.one * 4f));
            }
            return new Bounds(new Vector3(0f, 1.5f, 2f), new Vector3(6f, 3f, 6f));
        }

        void ConfigureDefaultCeilingCut()
        {
            // Indoor scenes have enclosed roofs/ceilings around y = 2.2..3.5 m that occlude the room
            // from a tabletop top-down angle; default to an open-top dollhouse cut for indoor rooms,
            // and keep outdoor scenes (plaza, ruin) uncut.
            float spanXZ = Mathf.Max(focusBounds.size.x, focusBounds.size.z);
            bool looksIndoor = hasBakedBounds
                ? bakedIndoorHint
                : (focusBounds.size.y < 4.5f && spanXZ < 14f);

            ceilingCutY = Mathf.Clamp(focusBounds.max.y - Mathf.Max(0.45f, focusBounds.size.y * 0.22f),
                                      focusBounds.min.y + 1.5f,
                                      focusBounds.max.y - 0.25f);
            ceilingCutEnabled = looksIndoor;
        }

        public static Bounds TransformBounds(Matrix4x4 m, Bounds localBounds)
        {
            Vector3 c = localBounds.center, e = localBounds.extents;
            Bounds result = new(m.MultiplyPoint3x4(c + new Vector3(-e.x, -e.y, -e.z)), Vector3.zero);
            for (int i = 1; i < 8; i++)
            {
                Vector3 corner = c + new Vector3((i & 1) != 0 ? e.x : -e.x,
                                                 (i & 2) != 0 ? e.y : -e.y,
                                                 (i & 4) != 0 ? e.z : -e.z);
                result.Encapsulate(m.MultiplyPoint3x4(corner));
            }
            return result;
        }

        // --- Diorama placement & transform math -------------------------------

        void PositionDioramaInFrontOfUser()
        {
            if (origin == null || origin.Camera == null || dioramaRoot == null) return;
            var head = origin.Camera.transform;
            Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            Vector3 center = head.position + fwd * boxDistance + Vector3.up * boxHeightOffset;
            dioramaRoot.SetPositionAndRotation(center, Quaternion.LookRotation(fwd, Vector3.up));
        }

        void UpdateWorldTransform()
        {
            if (miniWorldRoot == null) return;
            float s = baseScale * zoom;
            Quaternion rot = Quaternion.Euler(0f, miniYaw, 0f);
            miniWorldRoot.localRotation = rot;
            miniWorldRoot.localScale = Vector3.one * s;
            miniWorldRoot.localPosition = -(rot * (focusPoint * s));
        }

        void PushShaderGlobals()
        {
            if (dioramaRoot == null || miniWorldRoot == null) return;
            Shader.SetGlobalMatrix(MiniBoxInvMatrixId, dioramaRoot.worldToLocalMatrix);
            // Slightly inset clip extents by 2 mm so clipped faces never z-fight the black walls.
            Vector3 half = boxSize * 0.5f - Vector3.one * 0.002f;
            Shader.SetGlobalVector(MiniBoxHalfExtentsId, new Vector4(half.x, half.y, half.z, 0f));
            Shader.SetGlobalMatrix(MiniWorldInvMatrixId, miniWorldRoot.worldToLocalMatrix);
            Shader.SetGlobalFloat(MiniCeilingCutEnabledId, ceilingCutEnabled ? 1f : 0f);
            Shader.SetGlobalFloat(MiniCeilingMaxYId, ceilingCutY);
        }

        public Vector3 CanonicalToMiniWorld(Vector3 canonicalPos) => miniWorldRoot.TransformPoint(canonicalPos);
        public Quaternion CanonicalToMiniRot(Quaternion canonicalRot) => PathCamera.Level(miniWorldRoot.rotation * canonicalRot);
        public Vector3 MiniToCanonicalWorld(Vector3 miniWorldPos) => miniWorldRoot.InverseTransformPoint(miniWorldPos);
        public Quaternion MiniToCanonicalRot(Quaternion miniWorldRot) => PathCamera.Level(Quaternion.Inverse(miniWorldRoot.rotation) * miniWorldRot);

        bool IsInsideDioramaBox(Vector3 worldPos, float pad = 0.025f)
        {
            if (dioramaRoot == null) return false;
            Vector3 local = dioramaRoot.InverseTransformPoint(worldPos);
            Vector3 lim = boxSize * 0.5f + Vector3.one * pad;
            return Mathf.Abs(local.x) <= lim.x && Mathf.Abs(local.y) <= lim.y && Mathf.Abs(local.z) <= lim.z;
        }

        // --- Camera proxies & live 1:1 viewfinder sync ------------------------

        void RebuildCameraProxies()
        {
            foreach (var p in proxies)
                if (p != null) MiniatureCameraProxy.SafeDestroy(p.gameObject);
            proxies.Clear();
            activeGrabIndex = -1;

            if (cameraTool == null || proxiesRoot == null) return;
            var cams = cameraTool.Cameras;
            for (int i = 0; i < cams.Count; i++)
            {
                var proxy = MiniatureCameraProxy.Create(proxiesRoot, bodyMaterial, lineMaterial, screenMaterial, font, outlineMaterial);
                proxy.name = $"Mini Camera {i + 1}";
                proxy.SetNumber(i + 1);
                proxy.SetPreviewTexture(cams[i].PreviewTexture);
                proxies.Add(proxy);
            }
            SyncProxiesFromCanonical();
        }

        void SyncProxiesFromCanonical()
        {
            if (cameraTool == null) return;
            var cams = cameraTool.Cameras;
            int count = Mathf.Min(proxies.Count, cams.Count);
            for (int i = 0; i < count; i++)
            {
                var p = proxies[i];
                var c = cams[i];
                if (p == null || c == null || p.IsGrabbed) continue;
                Vector3 wp = CanonicalToMiniWorld(c.transform.position);
                Quaternion wr = CanonicalToMiniRot(c.transform.rotation);
                p.transform.SetPositionAndRotation(wp, wr);
                p.SetNumber(i + 1);
                p.SetVisible(IsInsideDioramaBox(wp), allowGrab: heldProxy == null);
            }
        }

        void UpdateCameraSyncAndEditing()
        {
            if (cameraTool == null) return;

            if (proxies.Count != cameraTool.Cameras.Count)
                RebuildCameraProxies();

            // 1) Held new camera in miniature
            if (heldProxy != null)
            {
                FollowHeldHand(snap: false);

                Vector3 canonPos = MiniToCanonicalWorld(heldProxy.transform.position);
                Quaternion canonRot = MiniToCanonicalRot(heldProxy.transform.rotation);
                if (heldPreviewCam != null)
                {
                    heldPreviewCam.transform.SetPositionAndRotation(canonPos, canonRot);
                    heldPreviewCam.enabled = true;
                }
                ShowViewfinder(heldPreviewRT, $"Camera #{cameraTool.Cameras.Count + 1}  ·  Pinch to place");

                if (Time.time - heldStartedAt >= PlaceGraceSeconds
                    && hands[(int)Hand.Right].input.PinchStarted
                    && !HandInput.IsBusy(hands[(int)Hand.Right].interactors))
                {
                    PlaceHeldCamera();
                }
            }

            // 2) Placed cameras: sync grabbed proxy -> 1:1 camera, and ungrabbed 1:1 cameras -> proxies
            var cams = cameraTool.Cameras;
            int grabbedIdx = -1;
            for (int i = 0; i < proxies.Count && i < cams.Count; i++)
            {
                var p = proxies[i];
                var c = cams[i];
                if (p == null || c == null) continue;

                if (p.IsGrabbed)
                {
                    grabbedIdx = i;
                    Vector3 canonPos = MiniToCanonicalWorld(p.transform.position);
                    Quaternion canonRot = MiniToCanonicalRot(p.transform.rotation);
                    c.transform.SetPositionAndRotation(canonPos, canonRot);
                    c.SetPreview(true);
                    p.SetPreviewTexture(c.PreviewTexture);
                    ShowViewfinder(c.PreviewTexture, $"Camera #{i + 1}  ·  1:1 Viewfinder");
                }
                else
                {
                    c.SetPreview(false);
                    Vector3 wp = CanonicalToMiniWorld(c.transform.position);
                    Quaternion wr = CanonicalToMiniRot(c.transform.rotation);
                    p.transform.SetPositionAndRotation(wp, wr);
                    p.SetNumber(i + 1);
                    p.SetVisible(IsInsideDioramaBox(wp), allowGrab: heldProxy == null);
                }
            }

            activeGrabIndex = grabbedIdx;
            if (heldProxy == null && activeGrabIndex < 0)
                HideViewfinderIfIdle();
        }

        void PlaceHeldCamera()
        {
            if (heldProxy == null || cameraTool == null) return;
            Vector3 canonPos = MiniToCanonicalWorld(heldProxy.transform.position);
            Quaternion canonRot = MiniToCanonicalRot(heldProxy.transform.rotation);

            MiniatureCameraProxy.SafeDestroy(heldProxy.gameObject);
            heldProxy = null;
            if (heldPreviewCam != null) heldPreviewCam.enabled = false;

            suppressingSync = true;
            cameraTool.AddCameraAt(canonPos, canonRot, grabbable: false);
            suppressingSync = false;

            RebuildCameraProxies();
            HideViewfinderIfIdle();
        }

        void ReleaseGrabbedPreview()
        {
            if (cameraTool != null)
            {
                foreach (var c in cameraTool.Cameras)
                    if (c != null) c.SetPreview(false);
            }
            activeGrabIndex = -1;
            HideViewfinderIfIdle();
        }

        void FollowHeldHand(bool snap)
        {
            if (heldProxy == null || origin == null) return;
            var right = hands[(int)Hand.Right].input;
#if UNITY_EDITOR
            if (!right.IsTracked)
            {
                FollowHeldEditorCursor(snap);
                return;
            }
#else
            if (!right.IsTracked && !snap) return;
#endif
            var space = HandInput.TrackingSpace(origin);
            Quaternion aim = space.rotation * right.AimRotation;
            Vector3 pos = space.TransformPoint(right.PinchPosition) + aim * Vector3.forward * holdDistance;
            Quaternion rot = PathCamera.Level(aim);
            float k = snap ? 1f : 1f - Mathf.Exp(-20f * Time.deltaTime);
            heldProxy.transform.SetPositionAndRotation(
                Vector3.Lerp(heldProxy.transform.position, pos, k),
                Quaternion.Slerp(heldProxy.transform.rotation, rot, k));
        }

        void EnsureHeldPreviewCamera()
        {
            if (heldPreviewCam != null) return;
            Vector2Int sz = cameraTool != null ? cameraTool.previewSize : new Vector2Int(384, 216);
            heldPreviewRT = new RenderTexture(sz.x, sz.y, 24) { name = "Mini Held Preview" };
            var go = new GameObject("Mini Held Preview Camera");
            go.transform.SetParent(transform, false);
            heldPreviewCam = go.AddComponent<Camera>();
            heldPreviewCam.stereoTargetEye = StereoTargetEyeMask.None;
            heldPreviewCam.targetTexture = heldPreviewRT;
            heldPreviewCam.fieldOfView = PathCamera.VerticalFov;
            heldPreviewCam.aspect = PathCamera.Aspect;
            heldPreviewCam.nearClipPlane = 0.02f;
            heldPreviewCam.farClipPlane = 1000f;
            heldPreviewCam.clearFlags = CameraClearFlags.SolidColor;
            heldPreviewCam.backgroundColor = Color.black;
            heldPreviewCam.cullingMask = SceneLayers.SceneMask; // pure 1:1 scene only
            heldPreviewCam.enabled = false;
        }

        void ShowViewfinder(Texture tex, string caption)
        {
            if (viewfinderRoot == null) return;
            viewfinderRoot.SetActive(true);
            if (viewfinderMat != null && tex != null)
            {
                viewfinderMat.mainTexture = tex;
                viewfinderMat.SetTexture("_BaseMap", tex);
            }
            if (viewfinderLabel != null && viewfinderLabel.text != caption)
                viewfinderLabel.text = caption;
        }

        void HideViewfinderIfIdle()
        {
            if (viewfinderRoot != null && heldProxy == null && activeGrabIndex < 0)
                viewfinderRoot.SetActive(false);
        }

        void UpdateMiniaturePath()
        {
            if (miniPathLine == null || cameraTool == null) return;
            var pts = new List<Vector3>(cameraTool.Cameras.Count + 1);
            foreach (var c in cameraTool.Cameras)
                if (c != null) pts.Add(CanonicalToMiniWorld(c.transform.position));
            if (heldProxy != null)
                pts.Add(heldProxy.transform.position);

            if (pts.Count < 2)
            {
                miniPathLine.positionCount = 0;
                return;
            }
            int n = (pts.Count - 1) * PathSamplesPerSegment + 1;
            miniPathLine.positionCount = n;
            for (int i = 0; i < n; i++)
                miniPathLine.SetPosition(i, CameraPathTool.CatmullRom(pts, (float)i / PathSamplesPerSegment));
        }

        void UpdateUserBeacon()
        {
            if (userBeacon == null || origin == null || origin.Camera == null) return;
            Vector3 head1to1 = origin.Camera.transform.position;
            float groundY = locomotion != null ? locomotion.SpawnY : origin.transform.position.y;
            Vector3 miniHead = CanonicalToMiniWorld(head1to1);
            Vector3 miniFeet = CanonicalToMiniWorld(new Vector3(head1to1.x, groundY, head1to1.z));

            bool inside = IsInsideDioramaBox(miniHead, -0.005f);
            userBeacon.gameObject.SetActive(inside);
            if (!inside) return;

            Vector3 fwd1to1 = Vector3.ProjectOnPlane(origin.Camera.transform.forward, Vector3.up);
            if (fwd1to1.sqrMagnitude < 1e-4f) fwd1to1 = Vector3.forward;
            Quaternion miniHeading = CanonicalToMiniRot(Quaternion.LookRotation(fwd1to1.normalized, Vector3.up));

            userBeacon.SetPositionAndRotation(miniHead, miniHeading);
            float boxFloorY = dioramaRoot.TransformPoint(new Vector3(0f, -boxSize.y * 0.5f + 0.004f, 0f)).y;
            float clampedFeetY = Mathf.Max(miniFeet.y, boxFloorY);
            float stemLen = Mathf.Max(0.002f, miniHead.y - clampedFeetY);
            if (userBeaconStem != null)
            {
                userBeaconStem.localPosition = new Vector3(0f, -stemLen * 0.5f, 0f);
                userBeaconStem.localScale = new Vector3(0.003f, stemLen * 0.5f, 0.003f);
            }
        }

        void UpdateHeaderLabel()
        {
            if (headerLabel == null) return;
            int ratio = Mathf.Max(1, Mathf.RoundToInt(1f / Mathf.Max(CurrentWorldScale, 0.0001f)));
            int camCount = cameraTool != null ? cameraTool.Cameras.Count : 0;
            string roof = ceilingCutEnabled ? "  ·  Roof cut" : "";
            string text = $"MINIATURE   ·   1:{ratio}   ·   Zoom {zoom:F1}x   ·   {camCount} cam{(camCount == 1 ? "" : "s")}{roof}";
            if (headerLabel.text != text) headerLabel.text = text;
        }

        // --- Hands-only pan / rotate / two-hand zoom --------------------------

        void UpdateHandManipulation()
        {
            for (int h = 0; h < 2; h++)
            {
                var s = hands[h];
                bool handBlocked = (h == (int)Hand.Right && heldProxy != null);
                if (s.input.PinchStarted && !handBlocked && !HandInput.IsBusy(s.interactors))
                {
                    s.mode = HandMode.Undecided;
                    s.startPos = s.lastPos = s.input.PinchPosition;
                }
                else if (!s.input.IsPinching || handBlocked)
                {
                    s.mode = HandMode.None;
                }
            }

            bool leftOn = hands[0].mode != HandMode.None;
            bool rightOn = hands[1].mode != HandMode.None;
            if (leftOn && rightOn)
            {
                TwoHandTransform();
            }
            else
            {
                twoHanded = false;
                for (int h = 0; h < 2; h++) OneHandPan(hands[h]);
            }
        }

        void OneHandPan(HandState s)
        {
            Vector3 p = s.input.PinchPosition;
            if (s.mode == HandMode.Undecided && Vector3.Distance(p, s.startPos) > dragStartDistance)
            {
                s.mode = HandMode.Drag;
                s.lastPos = s.startPos;
            }
            if (s.mode != HandMode.Drag) return;

            var space = HandInput.TrackingSpace(origin);
            Vector3 worldDelta = space.TransformVector(p - s.lastPos) * dragGain;
            PanByWorldDelta(worldDelta);
            s.lastPos = p;
        }

        void TwoHandTransform()
        {
            var space = HandInput.TrackingSpace(origin);
            Vector3 a = space.TransformPoint(hands[0].input.PinchPosition);
            Vector3 b = space.TransformPoint(hands[1].input.PinchPosition);
            Vector3 mid = (a + b) * 0.5f;
            Vector3 span = b - a;
            float spanDist = span.magnitude;

            if (twoHanded && lastSpanDist > 0.03f && spanDist > 0.03f)
            {
                // 1) Pan with midpoint movement
                PanByWorldDelta((mid - lastMid) * dragGain);

                // 2) Rotate around vertical Y (twist hands horizontally -> miniature follows your hands)
                Vector3 prevH = Vector3.ProjectOnPlane(lastSpan, Vector3.up);
                Vector3 currH = Vector3.ProjectOnPlane(span, Vector3.up);
                if (prevH.sqrMagnitude > 1e-4f && currH.sqrMagnitude > 1e-4f)
                    miniYaw += Vector3.SignedAngle(prevH, currH, Vector3.up);

                // 3) Zoom with pinch-spread ratio (anchored smoothly to diorama center)
                float ratio = Mathf.Clamp(spanDist / lastSpanDist, 0.85f, 1.18f);
                zoom = Mathf.Clamp(zoom * ratio, minZoom, maxZoom);
            }

            foreach (var h in hands) h.mode = HandMode.Drag;
            lastMid = mid;
            lastSpan = span;
            lastSpanDist = spanDist;
            twoHanded = true;
            for (int h = 0; h < 2; h++) hands[h].lastPos = hands[h].input.PinchPosition;
        }

        void PanByWorldDelta(Vector3 worldDelta)
        {
            if (dioramaRoot == null) return;
            Vector3 dioramaDelta = dioramaRoot.InverseTransformVector(worldDelta);
            float s = Mathf.Max(baseScale * zoom, 1e-4f);
            Quaternion invRot = Quaternion.Inverse(Quaternion.Euler(0f, miniYaw, 0f));
            focusPoint -= invRot * (dioramaDelta / s);
        }

#if UNITY_EDITOR
        // --- Editor-only desktop preview controls (stripped from Android headset builds) ---

        void EnsureEditorCamera()
        {
            if (origin == null || origin.Camera == null) return;
            var camT = origin.Camera.transform;
            if (!editorCameraInitialized)
            {
                editorCameraInitialized = true;
                if (camT.position.y - origin.transform.position.y < 0.5f)
                {
                    var offset = (origin.CameraFloorOffsetObject != null && origin.CameraFloorOffsetObject != origin.gameObject)
                        ? origin.CameraFloorOffsetObject.transform
                        : camT;
                    var lp = offset.localPosition;
                    if (lp.y < 0.5f) offset.localPosition = new Vector3(lp.x, 1.6f, lp.z);
                }
            }
            SyncEditorAnglesFromCamera();
        }

        void SyncEditorAnglesFromCamera()
        {
            if (origin == null || origin.Camera == null) return;
            var e = origin.Camera.transform.localEulerAngles;
            editorYaw = e.y;
            editorPitch = e.x > 180f ? e.x - 360f : e.x;
        }

        void CloseHelpIfOpen()
        {
            if (cachedHelpPanel == null) cachedHelpPanel = FindFirstObjectByType<HelpPanel>(FindObjectsInactive.Include);
            if (cachedHelpPanel != null && cachedHelpPanel.IsOpen) cachedHelpPanel.Close();
        }

        void UpdateEditorPreview()
        {
            if (hands[0].input.IsTracked || hands[1].input.IsTracked) return;
            if (origin == null || origin.Camera == null) return;
            var kb = Keyboard.current;
            var mouse = Mouse.current;
            if (kb == null && mouse == null) return;

            EnsureEditorCamera();

            // M: toggle Miniature Mode (same physical key on AZERTY & QWERTY).
            if (kb != null && kb.mKey.wasPressedThisFrame)
            {
                CloseHelpIfOpen();
                Toggle();
                return;
            }

            if (!IsActive) return;

            // H or Escape: close Help (or cancel held camera on Escape).
            if (kb != null && kb.escapeKey.wasPressedThisFrame)
            {
                if (heldProxy != null) CancelHeld();
                else CloseHelpIfOpen();
            }
            if (kb != null && kb.hKey.wasPressedThisFrame)
            {
                if (cachedHelpPanel == null) cachedHelpPanel = FindFirstObjectByType<HelpPanel>(FindObjectsInactive.Include);
                if (cachedHelpPanel != null) cachedHelpPanel.Toggle();
            }

            // Right-Mouse Drag: look around the 1:1 room & diorama box.
            if (mouse != null && mouse.rightButton.wasPressedThisFrame)
                SyncEditorAnglesFromCamera();
            if (mouse != null && mouse.rightButton.isPressed)
            {
                Vector2 delta = mouse.delta.ReadValue();
                editorYaw += delta.x * 0.22f;
                editorPitch = Mathf.Clamp(editorPitch - delta.y * 0.22f, -85f, 85f);
                origin.Camera.transform.localRotation = Quaternion.Euler(editorPitch, editorYaw, 0f);
            }

            // Left-Mouse Drag (when not placing a camera): orbit/rotate the miniature yaw.
            if (mouse != null && mouse.leftButton.isPressed && heldProxy == null)
            {
                Vector2 delta = mouse.delta.ReadValue();
                miniYaw -= delta.x * 0.35f;
            }

            // Scroll wheel (or E/C / +/-): zoom miniature in & out (or adjust depth while placing a camera).
            if (heldProxy != null)
            {
                if (mouse != null)
                {
                    float scrollY = mouse.scroll.ReadValue().y;
                    if (Mathf.Abs(scrollY) > 0.01f)
                        editorAimDepth = Mathf.Clamp(editorAimDepth + Mathf.Sign(scrollY) * 0.04f,
                                                     boxDistance - boxSize.z * 0.48f,
                                                     boxDistance + boxSize.z * 0.48f);
                }
                if (kb != null)
                {
                    float step = (kb.eKey.isPressed ? 1f : 0f) - (kb.cKey.isPressed ? 1f : 0f);
                    if (step != 0f)
                        editorAimDepth = Mathf.Clamp(editorAimDepth + step * 0.45f * Time.deltaTime,
                                                     boxDistance - boxSize.z * 0.48f,
                                                     boxDistance + boxSize.z * 0.48f);
                }
                bool confirm = (kb != null && kb.spaceKey.wasPressedThisFrame)
                            || (mouse != null && mouse.leftButton.wasPressedThisFrame);
                if (confirm && Time.time - heldStartedAt >= 0.1f)
                    PlaceHeldCamera();
            }
            else
            {
                if (mouse != null)
                {
                    float scrollY = mouse.scroll.ReadValue().y;
                    if (Mathf.Abs(scrollY) > 0.01f)
                    {
                        float factor = Mathf.Pow(1.12f, Mathf.Clamp(scrollY, -5f, 5f));
                        zoom = Mathf.Clamp(zoom * factor, minZoom, maxZoom);
                    }
                }
                if (kb != null)
                {
                    float zoomKeys = ((kb.eKey.isPressed || kb.equalsKey.isPressed || kb.numpadPlusKey.isPressed) ? 1f : 0f)
                                   - ((kb.cKey.isPressed || kb.minusKey.isPressed || kb.numpadMinusKey.isPressed) ? 1f : 0f);
                    if (zoomKeys != 0f)
                        zoom = Mathf.Clamp(zoom * Mathf.Exp(zoomKeys * 1.4f * Time.deltaTime), minZoom, maxZoom);
                }
            }

            // WASD/ZQSD or Arrows: pan miniature inside the black box; T/G or PageUp/PageDown: vertical pan.
            if (kb != null)
            {
                float fwdIn = (kb.wKey.isPressed || kb.upArrowKey.isPressed ? 1f : 0f)
                            - (kb.sKey.isPressed || kb.downArrowKey.isPressed ? 1f : 0f);
                float sideIn = (kb.dKey.isPressed || kb.rightArrowKey.isPressed ? 1f : 0f)
                             - (kb.aKey.isPressed || kb.leftArrowKey.isPressed ? 1f : 0f);
                float upIn = (kb.tKey.isPressed || kb.pageUpKey.isPressed ? 1f : 0f)
                           - (kb.gKey.isPressed || kb.pageDownKey.isPressed ? 1f : 0f);
                if (fwdIn != 0f || sideIn != 0f || upIn != 0f)
                {
                    float panSpeed = kb.leftShiftKey.isPressed ? 0.65f : 0.30f;
                    Vector3 worldMove = dioramaRoot.TransformDirection(new Vector3(-sideIn, -upIn, -fwdIn)) * (panSpeed * Time.deltaTime);
                    PanByWorldDelta(worldMove);
                }

                // N: place New camera in miniature
                if (kb.nKey.wasPressedThisFrame)
                {
                    if (heldProxy != null) CancelHeld();
                    else NewCamera();
                }

                // Backspace / X: Undo last camera
                if (kb.backspaceKey.wasPressedThisFrame || kb.xKey.wasPressedThisFrame)
                {
                    if (heldProxy != null) CancelHeld();
                    else if (cameraTool != null) cameraTool.Undo();
                }

                // O: toggle Ceiling Cut
                if (kb.oKey.wasPressedThisFrame) ToggleCeilingCut();

                // R: reset miniature framing
                if (kb.rKey.wasPressedThisFrame) ResetView(alignToUserHeading: true);
            }
        }

        void FollowHeldEditorCursor(bool snap)
        {
            var cam = origin.Camera;
            if (cam == null || heldProxy == null) return;
            var mouse = Mouse.current;
            Ray ray;
            if (mouse != null)
            {
                Vector2 mp = mouse.position.ReadValue();
                ray = (mp.x >= 0f && mp.y >= 0f && mp.x <= Screen.width && mp.y <= Screen.height)
                    ? cam.ScreenPointToRay(mp)
                    : new Ray(cam.transform.position, cam.transform.forward);
            }
            else
            {
                ray = new Ray(cam.transform.position, cam.transform.forward);
            }

            Vector3 desiredPos = ray.origin + ray.direction * editorAimDepth;
            // Keep held camera inside the diorama box volume when aiming with mouse.
            Vector3 boxLocal = dioramaRoot.InverseTransformPoint(desiredPos);
            Vector3 lim = boxSize * 0.46f;
            boxLocal = new Vector3(Mathf.Clamp(boxLocal.x, -lim.x, lim.x),
                                   Mathf.Clamp(boxLocal.y, -lim.y, lim.y),
                                   Mathf.Clamp(boxLocal.z, -lim.z, lim.z));
            Vector3 clampedWorld = dioramaRoot.TransformPoint(boxLocal);
            Quaternion desiredRot = PathCamera.Level(Quaternion.LookRotation(ray.direction, Vector3.up));

            float k = snap ? 1f : 1f - Mathf.Exp(-18f * Time.deltaTime);
            heldProxy.transform.SetPositionAndRotation(
                Vector3.Lerp(heldProxy.transform.position, clampedWorld, k),
                Quaternion.Slerp(heldProxy.transform.rotation, desiredRot, k));
        }

        void OnGUI()
        {
            if (hands[0].input.IsTracked || hands[1].input.IsTracked || origin == null) return;
            if (!IsActive)
            {
                // Small unobtrusive hint right below VRJumpTool's top bar.
                GUI.Box(new Rect(12, 44, 210, 24), "  M: Toggle Miniature Mode");
                return;
            }
            int ratio = Mathf.Max(1, Mathf.RoundToInt(1f / Mathf.Max(CurrentWorldScale, 0.0001f)));
            string state = heldProxy != null
                ? "PLACE CAMERA (Scroll/E/C: depth, Click/Space: place, Esc: cancel)"
                : "L-Drag: rotate | R-Drag: look | Scroll/E/C: zoom | ZQSD/T/G: pan | N: camera | O: roof | R: reset | M: exit";
            GUI.Box(new Rect(12, 12, 860, 28),
                    $"  MINIATURE 1:{ratio} (Zoom {zoom:F1}x{(ceilingCutEnabled ? ", Roof cut" : "")})   |   {state}");
        }
#endif
    }
}
