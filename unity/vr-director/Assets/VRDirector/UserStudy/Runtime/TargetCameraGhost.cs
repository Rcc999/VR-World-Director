using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRDirector.UserStudy
{
    /// <summary>
    /// Visual representation of one ground-truth target camera in Task 2:
    /// - Translucent red camera body, lens, base cradle, number label and 3D frustum struts
    ///   (zero colliders so it never intercepts VR pinches or Desktop clicks).
    /// - Crisp 3D alignment rectangle + center crosshair placed ahead of the lens at the exact
    ///   camera frustum proportions (84% inner frame) so when the user looks through the camera
    ///   viewfinder (VR back screen or Desktop Enter-Camera POV), fitting the rectangle inside
    ///   the viewfinder brackets visually constrains all 5 DoF (X, Y, Z, yaw, pitch).
    /// - Turns translucent emerald green when within tolerance.
    /// </summary>
    public class TargetCameraGhost : MonoBehaviour
    {
        /// <summary>Distance ahead of PathCamera's preview camera (+0.06 m local Z) where the alignment rectangle sits.</summary>
        public const float AlignmentDepth = 0.40f;

        /// <summary>Fraction of the 60 deg / 16:9 viewport occupied by the alignment rectangle at exact pose match.</summary>
        public const float AlignmentFillRatio = 0.84f;

        static readonly Color UnmatchedBody = new(1.00f, 0.16f, 0.18f, 0.34f);
        static readonly Color MatchedBody = new(0.10f, 0.90f, 0.42f, 0.40f);
        static readonly Color UnmatchedFrame = new(1.00f, 0.20f, 0.22f, 0.95f);
        static readonly Color MatchedFrame = new(0.14f, 0.96f, 0.46f, 0.98f);
        static readonly Color UnmatchedStrut = new(1.00f, 0.22f, 0.22f, 0.45f);
        static readonly Color MatchedStrut = new(0.14f, 0.92f, 0.44f, 0.50f);
        static readonly Color ActiveRingColor = new(1.00f, 0.72f, 0.20f, 0.75f);

        public int TargetIndex { get; private set; } // 1-based
        public bool IsMatched { get; private set; }
        public Vector3 TargetPosition => transform.position;
        public Quaternion TargetRotation => transform.rotation;

        Material bodyMat;
        Material strutMat;
        Material frameMat;
        Material activeRingMat;
        GameObject activeRingGo;
        GameObject alignmentRoot;
        TextMeshPro label;
        bool highlighted;

        public static TargetCameraGhost Create(Transform parent, int oneBasedIndex, Vector3 pos, Quaternion rot, TMP_FontAsset font)
        {
            var go = new GameObject($"Target Ghost {oneBasedIndex}");
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(pos, PathCamera.Level(rot));
            var ghost = go.AddComponent<TargetCameraGhost>();
            ghost.Build(oneBasedIndex, font);
            return ghost;
        }

        void Build(int oneBasedIndex, TMP_FontAsset font)
        {
            TargetIndex = oneBasedIndex;
            var unlit = Shader.Find("Universal Render Pipeline/Unlit");

            bodyMat = new Material(unlit);
            VRJumpTool.ConfigureTranslucentUrp(bodyMat, UnmatchedBody);
            bodyMat.SetFloat("_Cull", 0f);

            strutMat = new Material(unlit);
            VRJumpTool.ConfigureTranslucentUrp(strutMat, UnmatchedStrut);
            strutMat.SetFloat("_Cull", 0f);

            frameMat = new Material(unlit);
            VRJumpTool.ConfigureTranslucentUrp(frameMat, UnmatchedFrame);
            frameMat.SetFloat("_Cull", 0f);
            frameMat.renderQueue = (int)RenderQueue.Transparent + 10;

            activeRingMat = new Material(unlit);
            VRJumpTool.ConfigureTranslucentUrp(activeRingMat, ActiveRingColor);
            activeRingMat.SetFloat("_Cull", 0f);

            // Slightly larger than PathCamera (0.10 x 0.065 x 0.05) so it cleanly frames the placed camera without Z-fighting.
            AddNoColliderPrimitive(PrimitiveType.Cube, "Ghost Body", transform,
                Vector3.zero, Quaternion.identity, new Vector3(0.112f, 0.075f, 0.060f), bodyMat);

            AddNoColliderPrimitive(PrimitiveType.Cylinder, "Ghost Lens", transform,
                new Vector3(0f, 0f, 0.044f), Quaternion.Euler(90f, 0f, 0f), new Vector3(0.046f, 0.018f, 0.046f), bodyMat);

            // Visual base plate underneath the camera so matching position/base is unmistakable in 3D.
            AddNoColliderPrimitive(PrimitiveType.Cube, "Ghost Base", transform,
                new Vector3(0f, -0.044f, 0f), Quaternion.identity, new Vector3(0.135f, 0.008f, 0.085f), frameMat);

            // Subtle active indicator ring under the base (shown for the next/selected target).
            activeRingGo = new GameObject("Active Ring");
            activeRingGo.transform.SetParent(transform, false);
            activeRingGo.transform.localPosition = new Vector3(0f, -0.052f, 0f);
            BuildRectFrame(activeRingGo.transform, 0.165f, 0.115f, 0.008f, activeRingMat, horizontal: true);
            activeRingGo.SetActive(false);

            // Alignment rectangle placed at PathCamera previewCam localZ (0.06) + AlignmentDepth.
            float rectZ = 0.06f + AlignmentDepth;
            float fullHalfH = AlignmentDepth * Mathf.Tan(PathCamera.VerticalFov * 0.5f * Mathf.Deg2Rad);
            float halfH = fullHalfH * AlignmentFillRatio;
            float halfW = halfH * PathCamera.Aspect;

            alignmentRoot = new GameObject("Alignment Rectangle");
            alignmentRoot.transform.SetParent(transform, false);
            alignmentRoot.transform.localPosition = new Vector3(0f, 0f, rectZ);
            BuildRectFrame(alignmentRoot.transform, halfW * 2f, halfH * 2f, 0.009f, frameMat, horizontal: false);

            // Corner ticks + tiny center crosshair inside the alignment rectangle.
            float cross = 0.032f;
            AddNoColliderPrimitive(PrimitiveType.Cube, "Cross H", alignmentRoot.transform,
                Vector3.zero, Quaternion.identity, new Vector3(cross, 0.006f, 0.006f), frameMat);
            AddNoColliderPrimitive(PrimitiveType.Cube, "Cross V", alignmentRoot.transform,
                Vector3.zero, Quaternion.identity, new Vector3(0.006f, cross, 0.006f), frameMat);

            // 3D frustum struts connecting lens apex to the 4 corners of the alignment rectangle (Default layer only).
            Vector3 apex = new(0f, 0f, 0.055f);
            Vector3[] corners =
            {
                new(-halfW,  halfH, rectZ),
                new( halfW,  halfH, rectZ),
                new( halfW, -halfH, rectZ),
                new(-halfW, -halfH, rectZ)
            };
            var strutsRoot = new GameObject("Frustum Struts");
            strutsRoot.transform.SetParent(transform, false);
            for (int i = 0; i < 4; i++)
                AddStrut(strutsRoot.transform, $"Strut {i}", apex, corners[i], 0.004f, strutMat);

            // Crisp billboarded number label cleanly above PathCamera's own white number (y = 0.07).
            var labelGo = new GameObject("Target Number");
            labelGo.transform.SetParent(transform, false);
            labelGo.transform.localPosition = new Vector3(0f, 0.155f, 0f);
            label = labelGo.AddComponent<TextMeshPro>();
            if (font != null) label.font = font;
            label.fontSize = 0.48f;
            label.fontStyle = FontStyles.Bold;
            label.alignment = TextAlignmentOptions.Center;
            label.rectTransform.sizeDelta = new Vector2(0.32f, 0.08f);
            label.text = oneBasedIndex.ToString();
            label.color = UnmatchedFrame;

            SetViewfinderVisible(true);
            SetMatched(false);
        }

        /// <summary>
        /// Places the alignment rectangle on StudyOverlay (visible inside PathCamera viewfinder & Desktop camera POV)
        /// or Default (visible in 3D world only, avoiding background clutter while aligning another camera).
        /// </summary>
        public void SetViewfinderVisible(bool visibleInViewfinder)
        {
            if (alignmentRoot == null) return;
            int layer = visibleInViewfinder && SceneLayers.StudyOverlay >= 0 ? SceneLayers.StudyOverlay : 0;
            SceneLayers.SetLayerRecursively(alignmentRoot, layer);
        }

        public void SetMatched(bool matched)
        {
            IsMatched = matched;
            Color bodyCol = matched ? MatchedBody : UnmatchedBody;
            Color frameCol = matched ? MatchedFrame : UnmatchedFrame;
            Color strutCol = matched ? MatchedStrut : UnmatchedStrut;

            SetMatColor(bodyMat, bodyCol);
            SetMatColor(frameMat, frameCol);
            SetMatColor(strutMat, strutCol);

            if (label != null)
            {
                label.color = frameCol;
                label.text = matched ? $"{TargetIndex} OK" : TargetIndex.ToString();
            }
        }

        public void SetHighlighted(bool active)
        {
            highlighted = active;
            if (activeRingGo != null) activeRingGo.SetActive(active && !IsMatched);
        }

        public void FaceCamera(Transform camTransform)
        {
            if (label == null || camTransform == null) return;
            Vector3 toHead = Vector3.ProjectOnPlane(camTransform.position - label.transform.position, Vector3.up);
            if (toHead.sqrMagnitude > 1e-6f)
                label.transform.rotation = Quaternion.LookRotation(-toHead, Vector3.up);
        }

        void LateUpdate()
        {
            if (Camera.main != null) FaceCamera(Camera.main.transform);
            if (highlighted && activeRingGo != null && activeRingGo.activeSelf)
            {
                float s = 1f + 0.06f * Mathf.Sin(Time.time * 5f);
                activeRingGo.transform.localScale = new Vector3(s, 1f, s);
            }
        }

        /// <summary>
        /// Attaches subtle 84% white corner brackets onto a PathCamera's back preview screen so VR users
        /// know the exact size to match the red alignment rectangle against.
        /// </summary>
        public static void EnsureViewfinderBrackets(PathCamera cam, bool visible)
        {
            if (cam == null || cam.PreviewScreen == null) return;
            const string GuideName = "Study Alignment Brackets";
            Transform existing = cam.PreviewScreen.Find(GuideName);
            if (!visible)
            {
                if (existing != null) existing.gameObject.SetActive(false);
                return;
            }
            if (existing != null)
            {
                existing.gameObject.SetActive(true);
                return;
            }

            var root = new GameObject(GuideName);
            root.transform.SetParent(cam.PreviewScreen, false);
            // PreviewScreen is a 1x1 local quad facing local -Z (rotated 180 deg Y on camera back).
            root.transform.localPosition = new Vector3(0f, 0f, -0.002f);

            var mat = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            VRJumpTool.ConfigureTranslucentUrp(mat, new Color(1f, 1f, 1f, 0.90f));
            mat.SetFloat("_Cull", 0f);
            mat.renderQueue = (int)RenderQueue.Transparent + 20;

            float hx = 0.5f * AlignmentFillRatio;
            float hy = 0.5f * AlignmentFillRatio;
            float armX = 0.10f;
            float armY = armX * PathCamera.Aspect;
            float tX = 0.014f;
            float tY = tX * PathCamera.Aspect;

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    AddFlatQuad(root.transform, $"CornerH_{sx}_{sy}",
                        new Vector3(sx * (hx - armX * 0.5f), sy * hy, 0f), new Vector3(armX, tY, 1f), mat);
                    AddFlatQuad(root.transform, $"CornerV_{sx}_{sy}",
                        new Vector3(sx * hx, sy * (hy - armY * 0.5f), 0f), new Vector3(tX, armY, 1f), mat);
                }
            }
            // Tiny center dot.
            AddFlatQuad(root.transform, "CenterDot", Vector3.zero, new Vector3(0.018f, 0.018f * PathCamera.Aspect, 1f), mat);
        }

        static void AddFlatQuad(Transform parent, string name, Vector3 localPos, Vector3 localScale, Material mat)
        {
            var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
            q.name = name;
            MiniatureCameraProxy.SafeDestroy(q.GetComponent<Collider>());
            q.transform.SetParent(parent, false);
            q.transform.localPosition = localPos;
            q.transform.localScale = localScale;
            var r = q.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        static void BuildRectFrame(Transform parent, float width, float height, float thickness, Material mat, bool horizontal)
        {
            float hw = width * 0.5f;
            float hh = height * 0.5f;
            if (!horizontal)
            {
                AddNoColliderPrimitive(PrimitiveType.Cube, "Top", parent,
                    new Vector3(0f, hh, 0f), Quaternion.identity, new Vector3(width + thickness, thickness, thickness), mat);
                AddNoColliderPrimitive(PrimitiveType.Cube, "Bottom", parent,
                    new Vector3(0f, -hh, 0f), Quaternion.identity, new Vector3(width + thickness, thickness, thickness), mat);
                AddNoColliderPrimitive(PrimitiveType.Cube, "Left", parent,
                    new Vector3(-hw, 0f, 0f), Quaternion.identity, new Vector3(thickness, height, thickness), mat);
                AddNoColliderPrimitive(PrimitiveType.Cube, "Right", parent,
                    new Vector3(hw, 0f, 0f), Quaternion.identity, new Vector3(thickness, height, thickness), mat);
            }
            else
            {
                AddNoColliderPrimitive(PrimitiveType.Cube, "Front", parent,
                    new Vector3(0f, 0f, hh), Quaternion.identity, new Vector3(width + thickness, thickness, thickness), mat);
                AddNoColliderPrimitive(PrimitiveType.Cube, "Back", parent,
                    new Vector3(0f, 0f, -hh), Quaternion.identity, new Vector3(width + thickness, thickness, thickness), mat);
                AddNoColliderPrimitive(PrimitiveType.Cube, "Left", parent,
                    new Vector3(-hw, 0f, 0f), Quaternion.identity, new Vector3(thickness, thickness, height), mat);
                AddNoColliderPrimitive(PrimitiveType.Cube, "Right", parent,
                    new Vector3(hw, 0f, 0f), Quaternion.identity, new Vector3(thickness, thickness, height), mat);
            }
        }

        static void AddStrut(Transform parent, string name, Vector3 a, Vector3 b, float thickness, Material mat)
        {
            Vector3 diff = b - a;
            float len = diff.magnitude;
            if (len < 1e-5f) return;
            AddNoColliderPrimitive(PrimitiveType.Cube, name, parent,
                (a + b) * 0.5f, Quaternion.LookRotation(diff.normalized, Vector3.up),
                new Vector3(thickness, thickness, len), mat);
        }

        static GameObject AddNoColliderPrimitive(
            PrimitiveType type, string name, Transform parent,
            Vector3 localPos, Quaternion localRot, Vector3 localScale, Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            MiniatureCameraProxy.SafeDestroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot;
            go.transform.localScale = localScale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            return go;
        }

        static void SetMatColor(Material mat, Color color)
        {
            if (mat == null) return;
            mat.SetColor("_BaseColor", color);
            mat.color = color;
        }

        void OnDestroy()
        {
            MiniatureCameraProxy.SafeDestroy(bodyMat);
            MiniatureCameraProxy.SafeDestroy(strutMat);
            MiniatureCameraProxy.SafeDestroy(frameMat);
            MiniatureCameraProxy.SafeDestroy(activeRingMat);
        }
    }
}
