using System.Collections.Generic;
using MixedReality.Toolkit;
using MixedReality.Toolkit.SpatialManipulation;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRDirector
{
    /// <summary>
    /// One camera keyframe of the shot: a high-contrast camera model (vivid electric orange/gold
    /// with a solid black contour outline so it stands out even over white walls), a dark-badged
    /// number, a view cone, a live preview screen on its back, an RGB local axis gizmo when
    /// Precise View is open, and a per-camera <see cref="CameraPreciseView"/> toggle/slider HUD.
    /// Pinch it to move and rotate it (hand grabbing keeps horizon level; roll set via the
    /// Precise View Roll slider persists on the camera, in saved paths, and in rendered shots).
    /// </summary>
    public class PathCamera : MonoBehaviour
    {
        public const float VerticalFov = 60f, Aspect = 16f / 9f;
        static readonly Color Idle = new(1.00f, 0.42f, 0.06f, 1f);
        static readonly Color Active = new(1.00f, 0.88f, 0.14f, 1f);
        static readonly Color ConeIdle = new(0.00f, 0.62f, 0.96f, 1f);
        static readonly Color ConeActive = new(1.00f, 0.84f, 0.16f, 1f);

        public ObjectManipulator Manipulator { get; private set; }
        public bool IsGrabbed => Manipulator != null && Manipulator.isSelected;
        public RenderTexture PreviewTexture => previewRT;
        public Camera PreviewCamera => previewCam;
        public Transform PreviewScreen => screenGo != null ? screenGo.transform : null;
        public CameraPreciseView PreciseView { get; private set; }

        Camera previewCam;
        RenderTexture previewRT;
        Transform labelRoot;
        TextMeshPro label;
        Renderer body;
        Material bodyMat, outlineMat, screenMat, coneMat, badgeBgMat;
        GameObject bodyOutlineGo, lensGo, lensOutlineGo, screenGo, coneGo, axisGizmoGo;
        readonly List<Material> extraMaterials = new();
        bool previewForced;
        bool interactive = true;
        int warmupFrames = 3;
        Vector3 lastRenderedPos;
        Quaternion lastRenderedRot;
        int refreshPhase;
        static int nextRefreshPhase;

        public static PathCamera Create(Transform parent, Material bodyMat, Material lineMat, Material screenMat,
                                        TMP_FontAsset font, Vector2Int previewSize, Material outlineMat = null)
        {
            var go = new GameObject("Path Camera");
            go.transform.SetParent(parent, false);
            var cam = go.AddComponent<PathCamera>();
            cam.Build(bodyMat, lineMat, screenMat, font, previewSize, outlineMat);
            return cam;
        }

        void Build(Material bodyTemplate, Material lineTemplate, Material screenTemplate,
                   TMP_FontAsset font, Vector2Int previewSize, Material outlineTemplate)
        {
            bodyMat = new Material(bodyTemplate);
            bodyMat.color = Idle;
            bodyMat.SetColor("_BaseColor", Idle);

            outlineMat = MiniatureCameraProxy.MakeOutlineMaterial(outlineTemplate, (int)RenderQueue.Geometry);
            coneMat = new Material(lineTemplate);
            coneMat.color = ConeIdle;
            coneMat.SetColor("_BaseColor", ConeIdle);
            badgeBgMat = new Material(bodyTemplate);
            badgeBgMat.color = new Color(0.03f, 0.04f, 0.06f, 1f);
            badgeBgMat.SetColor("_BaseColor", new Color(0.03f, 0.04f, 0.06f, 1f));

            // Body (keeps its BoxCollider: that is what you pinch) + crisp black contour outline.
            var bodyGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            bodyGo.name = "Body";
            bodyGo.transform.SetParent(transform, false);
            bodyGo.transform.localScale = new Vector3(0.10f, 0.065f, 0.05f);
            body = bodyGo.GetComponent<Renderer>();
            body.sharedMaterial = bodyMat;
            body.shadowCastingMode = ShadowCastingMode.Off;
            body.receiveShadows = false;

            bodyOutlineGo = CreateOutlineShell(transform, PrimitiveType.Cube, "Body Outline",
                                               Vector3.zero, Quaternion.identity,
                                               new Vector3(0.112f, 0.077f, 0.062f), outlineMat);

            var lens = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            lens.name = "Lens";
            lensGo = lens;
            MiniatureCameraProxy.SafeDestroy(lens.GetComponent<Collider>());
            lens.transform.SetParent(transform, false);
            lens.transform.localPosition = new Vector3(0, 0, 0.04f);
            lens.transform.localRotation = Quaternion.Euler(90, 0, 0);
            lens.transform.localScale = new Vector3(0.04f, 0.015f, 0.04f);
            var lensR = lens.GetComponent<Renderer>();
            lensR.sharedMaterial = bodyMat;
            lensR.shadowCastingMode = ShadowCastingMode.Off;
            lensR.receiveShadows = false;

            lensOutlineGo = CreateOutlineShell(transform, PrimitiveType.Cylinder, "Lens Outline",
                                               new Vector3(0, 0, 0.04f), Quaternion.Euler(90, 0, 0),
                                               new Vector3(0.050f, 0.020f, 0.050f), outlineMat);

            // Preview: camera in front of the lens -> texture on a screen on the back.
            previewRT = new RenderTexture(previewSize.x, previewSize.y, 24) { name = "Path Camera Preview" };
            var camGo = new GameObject("Preview Camera");
            camGo.transform.SetParent(transform, false);
            camGo.transform.localPosition = new Vector3(0, 0, 0.06f);
            previewCam = camGo.AddComponent<Camera>();
            previewCam.stereoTargetEye = StereoTargetEyeMask.None; // render to the texture, not the headset
            previewCam.targetTexture = previewRT;
            previewCam.fieldOfView = VerticalFov;
            previewCam.aspect = Aspect;
            previewCam.nearClipPlane = 0.02f;
            previewCam.farClipPlane = 1000f; // Puffin worlds reach ~150 m (sky shell)
            previewCam.clearFlags = CameraClearFlags.SolidColor;
            previewCam.backgroundColor = Color.black;
            previewCam.cullingMask = SceneLayers.SceneMask; // the room only, like the final shot
            previewCam.enabled = false;

            var screen = GameObject.CreatePrimitive(PrimitiveType.Quad);
            screen.name = "Preview Screen";
            screenGo = screen;
            MiniatureCameraProxy.SafeDestroy(screen.GetComponent<Collider>());
            screen.transform.SetParent(transform, false);
            screen.transform.localPosition = new Vector3(0, 0, -0.036f);
            screen.transform.localRotation = Quaternion.Euler(0, 180, 0); // faces the person holding it
            screen.transform.localScale = new Vector3(0.135f, 0.135f / Aspect, 1);
            screenMat = new Material(screenTemplate) { mainTexture = previewRT };
            screenMat.SetTexture("_BaseMap", previewRT);
            var screenRenderer = screen.GetComponent<Renderer>();
            screenRenderer.sharedMaterial = screenMat;
            screenRenderer.shadowCastingMode = ShadowCastingMode.Off;
            screenRenderer.receiveShadows = false;
            refreshPhase = (nextRefreshPhase++) % 6;

            // View cone: high-contrast frustum showing where the shot looks.
            var cone = new GameObject("View Cone").AddComponent<LineRenderer>();
            coneGo = cone.gameObject;
            cone.transform.SetParent(transform, false);
            cone.useWorldSpace = false;
            cone.widthMultiplier = 0.0045f;
            cone.sharedMaterial = coneMat;
            cone.shadowCastingMode = ShadowCastingMode.Off;
            cone.receiveShadows = false;
            float d = 0.35f, h = d * Mathf.Tan(VerticalFov * 0.5f * Mathf.Deg2Rad), w = h * Aspect;
            Vector3 apex = new(0, 0, 0.05f), c1 = new(-w, h, d), c2 = new(w, h, d), c3 = new(w, -h, d), c4 = new(-w, -h, d);
            var pts = new[] { c1, c2, c3, c4, c1, apex, c2, c3, apex, c4 };
            for (int i = 0; i < pts.Length; i++) if (pts[i] != apex) pts[i] += apex;
            cone.positionCount = pts.Length;
            cone.SetPositions(pts);

            // High-contrast dark pill badge + vivid border + bold white number above the camera.
            var badge = new GameObject("Number Badge");
            badge.transform.SetParent(transform, false);
            badge.transform.localPosition = new Vector3(0, 0.088f, 0);
            labelRoot = badge.transform;

            var rim = GameObject.CreatePrimitive(PrimitiveType.Quad);
            rim.name = "Badge Rim";
            MiniatureCameraProxy.SafeDestroy(rim.GetComponent<Collider>());
            rim.transform.SetParent(labelRoot, false);
            rim.transform.localPosition = new Vector3(0, 0, 0.002f);
            rim.transform.localScale = new Vector3(0.068f, 0.056f, 1f);
            var rimR = rim.GetComponent<Renderer>();
            rimR.sharedMaterial = bodyMat;
            rimR.shadowCastingMode = ShadowCastingMode.Off;
            rimR.receiveShadows = false;

            var bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bg.name = "Badge Bg";
            MiniatureCameraProxy.SafeDestroy(bg.GetComponent<Collider>());
            bg.transform.SetParent(labelRoot, false);
            bg.transform.localPosition = new Vector3(0, 0, 0.001f);
            bg.transform.localScale = new Vector3(0.058f, 0.046f, 1f);
            var bgR = bg.GetComponent<Renderer>();
            bgR.sharedMaterial = badgeBgMat;
            bgR.shadowCastingMode = ShadowCastingMode.Off;
            bgR.receiveShadows = false;

            label = new GameObject("Number").AddComponent<TextMeshPro>();
            label.transform.SetParent(labelRoot, false);
            label.transform.localPosition = new Vector3(0, 0, -0.001f);
            label.font = font;
            label.fontSize = 0.42f;
            label.fontStyle = FontStyles.Bold;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.Center;
            label.rectTransform.sizeDelta = new Vector2(0.09f, 0.06f);

            // RGB local axis triad (shown while Precise View is open to visualize X/Y/Z slider axes).
            BuildAxisGizmo(bodyTemplate);

            // Pinch to grab: move + rotate, no scaling.
            Manipulator = gameObject.AddComponent<ObjectManipulator>();
            Manipulator.AllowedManipulations = TransformFlags.Move | TransformFlags.Rotate;
        }

        void BuildAxisGizmo(Material template)
        {
            axisGizmoGo = new GameObject("Local Axis Gizmo");
            axisGizmoGo.transform.SetParent(transform, false);
            const float len = 0.145f;
            const float thick = 0.009f;

            AddAxisArrow(axisGizmoGo.transform, "Axis X", Vector3.right, Quaternion.Euler(0, 0, -90), len, thick,
                         new Color(1.0f, 0.25f, 0.25f, 1f), template);
            AddAxisArrow(axisGizmoGo.transform, "Axis Y", Vector3.up, Quaternion.identity, len, thick,
                         new Color(0.22f, 0.92f, 0.44f, 1f), template);
            AddAxisArrow(axisGizmoGo.transform, "Axis Z", Vector3.forward, Quaternion.Euler(90, 0, 0), len, thick,
                         new Color(0.18f, 0.72f, 1.0f, 1f), template);

            axisGizmoGo.SetActive(false);
        }

        void AddAxisArrow(Transform parent, string name, Vector3 dir, Quaternion rot,
                          float length, float thickness, Color color, Material template)
        {
            var mat = new Material(template);
            mat.color = color;
            mat.SetColor("_BaseColor", color);
            extraMaterials.Add(mat);

            var shaft = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            shaft.name = name;
            MiniatureCameraProxy.SafeDestroy(shaft.GetComponent<Collider>());
            shaft.transform.SetParent(parent, false);
            shaft.transform.localPosition = dir * (length * 0.5f);
            shaft.transform.localRotation = rot;
            shaft.transform.localScale = new Vector3(thickness, length * 0.5f, thickness);
            var sr = shaft.GetComponent<Renderer>();
            sr.sharedMaterial = mat;
            sr.shadowCastingMode = ShadowCastingMode.Off;
            sr.receiveShadows = false;

            var tip = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            tip.name = name + " Tip";
            MiniatureCameraProxy.SafeDestroy(tip.GetComponent<Collider>());
            tip.transform.SetParent(parent, false);
            tip.transform.localPosition = dir * length;
            tip.transform.localScale = Vector3.one * (thickness * 2.2f);
            var tr = tip.GetComponent<Renderer>();
            tr.sharedMaterial = mat;
            tr.shadowCastingMode = ShadowCastingMode.Off;
            tr.receiveShadows = false;
        }

        static GameObject CreateOutlineShell(Transform parent, PrimitiveType type, string name,
                                             Vector3 pos, Quaternion rot, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            MiniatureCameraProxy.SafeDestroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            return go;
        }

        /// <summary>Attaches the per-camera Precise View toggle & slider HUD once the camera is placed.</summary>
        public void EnablePreciseControls(Transform uiParent, GameObject buttonPrefab, GameObject sliderPrefab,
                                          Material bodyTemplate, Material screenTemplate, TMP_FontAsset font)
        {
            if (PreciseView != null) return;
            PreciseView = CameraPreciseView.Create(uiParent, this, buttonPrefab, sliderPrefab,
                                                   bodyTemplate, screenTemplate, font);
            if (label != null && int.TryParse(label.text, out int num))
                PreciseView.SetCameraNumber(num);
        }

        public void SetNumber(int n)
        {
            if (label != null) label.text = n.ToString();
            if (PreciseView != null) PreciseView.SetCameraNumber(n);
        }

        /// <summary>Keep the preview running while held or while Precise View is open (otherwise only while grabbed).</summary>
        public void SetPreview(bool on) => previewForced = on;

        public void SetAxisGizmoVisible(bool visible)
        {
            if (axisGizmoGo != null) axisGizmoGo.SetActive(visible);
        }

        public void SetGrabbable(bool on) => Manipulator.enabled = on;

        public void SetInteractive(bool on)
        {
            interactive = on;
            SetGrabbable(on);
            if (!on && previewCam != null) previewCam.enabled = false;
            if (PreciseView != null) PreciseView.SetInteractive(on);
        }

        /// <summary>Hides or shows the 1:1 camera model and its Precise View button without disabling its preview camera.</summary>
        public void SetVisualsVisible(bool visible)
        {
            if (body != null) body.gameObject.SetActive(visible);
            if (bodyOutlineGo != null) bodyOutlineGo.SetActive(visible);
            if (lensGo != null) lensGo.SetActive(visible);
            if (lensOutlineGo != null) lensOutlineGo.SetActive(visible);
            if (screenGo != null) screenGo.SetActive(visible);
            if (coneGo != null) coneGo.SetActive(visible);
            if (labelRoot != null) labelRoot.gameObject.SetActive(visible);
            if (axisGizmoGo != null && !visible) axisGizmoGo.SetActive(false);
            if (PreciseView != null) PreciseView.SetVisible(visible);
        }

        /// <summary>Forces an immediate preview render and updates highlight/billboard (used in EditMode visual tests).</summary>
        public void RenderPreviewNow(Transform viewerOverride = null)
        {
            if (previewCam != null) previewCam.Render();
            UpdateVisualState(viewerOverride);
        }

        void LateUpdate()
        {
            // Keep bare-hand grabbing level (horizon flat), while preserving any roll set via the Precise View Roll slider.
            if (IsGrabbed)
                transform.rotation = Level(transform.rotation);

            UpdateVisualState(viewerOverride: null);
        }

        void UpdateVisualState(Transform viewerOverride)
        {
            bool active = previewForced || IsGrabbed || (PreciseView != null && PreciseView.IsExpanded);
            if (previewCam != null)
            {
                bool screenVisible = interactive && screenGo != null && screenGo.activeInHierarchy;
                if (!screenVisible)
                {
                    previewCam.enabled = false;
                }
                else if (active)
                {
                    // Full framerate live preview while held, grabbed, or Precise-expanded.
                    previewCam.enabled = true;
                    warmupFrames = 0;
                    lastRenderedPos = transform.position;
                    lastRenderedRot = transform.rotation;
                }
                else
                {
                    // Always show a real URP RenderGraph preview on the back screen of every placed
                    // camera even when NOT in Precise mode — staggered to 1 real URP frame every 6 frames
                    // (~12 Hz per camera) so Galaxy XR stays smooth at 72 Hz and 3DGS renders cleanly.
                    bool poseChanged = (transform.position - lastRenderedPos).sqrMagnitude > 1e-6f
                        || Quaternion.Angle(transform.rotation, lastRenderedRot) > 0.1f;
                    if (poseChanged) warmupFrames = Mathf.Max(warmupFrames, 2);

                    bool shouldRender = warmupFrames > 0 || (Time.frameCount % 6) == refreshPhase;
                    previewCam.enabled = shouldRender;
                    if (shouldRender)
                    {
                        if (warmupFrames > 0) warmupFrames--;
                        lastRenderedPos = transform.position;
                        lastRenderedRot = transform.rotation;
                    }
                }
            }
            if (bodyMat != null)
            {
                Color c = active ? Active : Idle;
                bodyMat.color = c;
                bodyMat.SetColor("_BaseColor", c);
            }
            if (coneMat != null)
            {
                Color c = active ? ConeActive : ConeIdle;
                coneMat.color = c;
                coneMat.SetColor("_BaseColor", c);
            }

            Transform head = viewerOverride != null ? viewerOverride : (Camera.main != null ? Camera.main.transform : null);
            if (head != null && labelRoot != null)
            {
                Vector3 toHead = Vector3.ProjectOnPlane(head.position - labelRoot.position, Vector3.up);
                if (toHead.sqrMagnitude > 1e-6f) labelRoot.rotation = Quaternion.LookRotation(-toHead, Vector3.up);
            }
        }

        /// <summary>Same viewing direction, roll removed (horizon level).</summary>
        public static Quaternion Level(Quaternion q)
        {
            Vector3 f = q * Vector3.forward;
            return Mathf.Abs(f.y) > 0.999f ? q : Quaternion.LookRotation(f, Vector3.up);
        }

        /// <summary>Signed roll angle (degrees) of <paramref name="q"/> relative to a level horizon.</summary>
        public static float RollDegrees(Quaternion q)
        {
            Vector3 f = q * Vector3.forward;
            if (Mathf.Abs(f.y) > 0.999f) return 0f;
            Vector3 levelUp = Level(q) * Vector3.up;
            Vector3 actualUp = q * Vector3.up;
            return Vector3.SignedAngle(levelUp, actualUp, f);
        }

        void OnDestroy()
        {
            if (PreciseView != null) MiniatureCameraProxy.SafeDestroy(PreciseView.gameObject);
            if (previewCam != null) previewCam.targetTexture = null;
            if (previewRT != null) previewRT.Release();
            MiniatureCameraProxy.SafeDestroy(bodyMat);
            MiniatureCameraProxy.SafeDestroy(outlineMat);
            MiniatureCameraProxy.SafeDestroy(screenMat);
            MiniatureCameraProxy.SafeDestroy(coneMat);
            MiniatureCameraProxy.SafeDestroy(badgeBgMat);
            foreach (var m in extraMaterials) MiniatureCameraProxy.SafeDestroy(m);
            extraMaterials.Clear();
        }
    }
}
