using MixedReality.Toolkit;
using MixedReality.Toolkit.SpatialManipulation;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRDirector
{
    /// <summary>
    /// Pinchable camera proxy inside the World-in-Miniature diorama box.
    /// Keeps a comfortable fixed physical size regardless of miniature zoom so you can
    /// always see, grab, and aim it cleanly with bare hands, while displaying the live
    /// 1:1 camera preview on its back screen.
    /// </summary>
    public class MiniatureCameraProxy : MonoBehaviour
    {
        // Vivid electric orange idle + neon gold active so cameras pop over both white walls and dark diorama space.
        static readonly Color IdleColor = new(1.00f, 0.42f, 0.06f, 1f);
        static readonly Color ActiveColor = new(1.00f, 0.88f, 0.14f, 1f);
        static readonly Color ConeIdleColor = new(0.08f, 0.72f, 1.00f, 1f);
        static readonly Color ConeActiveColor = new(1.00f, 0.86f, 0.22f, 1f);

        const int ProxyRenderQueue = 2560; // Transparent early: after diorama backdrop (2510) & miniature geometry (2520)

        public ObjectManipulator Manipulator { get; private set; }
        public bool IsGrabbed => Manipulator != null && Manipulator.isSelected;

        Renderer bodyRenderer, lensRenderer, screenRenderer;
        Material bodyMat, outlineMat, screenMat, coneMat, badgeBgMat;
        LineRenderer cone;
        Transform labelRoot;
        TextMeshPro label;
        BoxCollider grabCollider;
        GameObject visualsRoot;
        bool highlighted;

        public static MiniatureCameraProxy Create(Transform parent, Material bodyTemplate, Material lineTemplate,
                                                  Material screenTemplate, TMP_FontAsset font, Material outlineTemplate = null)
        {
            var go = new GameObject("Mini Camera Proxy");
            go.transform.SetParent(parent, false);
            var proxy = go.AddComponent<MiniatureCameraProxy>();
            proxy.Build(bodyTemplate, lineTemplate, screenTemplate, font, outlineTemplate);
            return proxy;
        }

        void Build(Material bodyTemplate, Material lineTemplate, Material screenTemplate, TMP_FontAsset font, Material outlineTemplate)
        {
            // Generous pinch collider on the root so bare-hand grabbing feels forgiving.
            grabCollider = gameObject.AddComponent<BoxCollider>();
            grabCollider.size = new Vector3(0.074f, 0.054f, 0.056f);
            grabCollider.center = new Vector3(0f, 0f, 0.005f);

            visualsRoot = new GameObject("Visuals");
            visualsRoot.transform.SetParent(transform, false);

            bodyMat = MakeOverlayOpaque(bodyTemplate, IdleColor, ProxyRenderQueue);
            outlineMat = MakeOutlineMaterial(outlineTemplate, ProxyRenderQueue - 1);
            screenMat = MakeOverlayOpaque(screenTemplate, Color.white, ProxyRenderQueue + 2);
            coneMat = MakeOverlayOpaque(lineTemplate, ConeIdleColor, ProxyRenderQueue + 1);
            badgeBgMat = MakeOverlayOpaque(bodyTemplate, new Color(0.03f, 0.04f, 0.06f, 1f), ProxyRenderQueue + 1);

            var bodyGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            bodyGo.name = "Body";
            SafeDestroy(bodyGo.GetComponent<Collider>());
            bodyGo.transform.SetParent(visualsRoot.transform, false);
            bodyGo.transform.localScale = new Vector3(0.058f, 0.038f, 0.030f);
            bodyRenderer = bodyGo.GetComponent<Renderer>();
            bodyRenderer.sharedMaterial = bodyMat;
            bodyRenderer.shadowCastingMode = ShadowCastingMode.Off;
            bodyRenderer.receiveShadows = false;

            // Crisp inverted-hull black contour outline around the body.
            AddOutlineShell(visualsRoot.transform, PrimitiveType.Cube, "Body Outline",
                            Vector3.zero, Quaternion.identity, new Vector3(0.065f, 0.045f, 0.037f), outlineMat);

            var lens = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            lens.name = "Lens";
            SafeDestroy(lens.GetComponent<Collider>());
            lens.transform.SetParent(visualsRoot.transform, false);
            lens.transform.localPosition = new Vector3(0f, 0f, 0.023f);
            lens.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            lens.transform.localScale = new Vector3(0.024f, 0.010f, 0.024f);
            lensRenderer = lens.GetComponent<Renderer>();
            lensRenderer.sharedMaterial = bodyMat;
            lensRenderer.shadowCastingMode = ShadowCastingMode.Off;
            lensRenderer.receiveShadows = false;

            AddOutlineShell(visualsRoot.transform, PrimitiveType.Cylinder, "Lens Outline",
                            new Vector3(0f, 0f, 0.023f), Quaternion.Euler(90f, 0f, 0f),
                            new Vector3(0.030f, 0.013f, 0.030f), outlineMat);

            // Live 1:1 preview quad on the back of the camera body.
            var screen = GameObject.CreatePrimitive(PrimitiveType.Quad);
            screen.name = "Preview Screen";
            SafeDestroy(screen.GetComponent<Collider>());
            screen.transform.SetParent(visualsRoot.transform, false);
            screen.transform.localPosition = new Vector3(0f, 0f, -0.0195f);
            screen.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            screen.transform.localScale = new Vector3(0.052f, 0.052f / PathCamera.Aspect, 1f);
            screenRenderer = screen.GetComponent<Renderer>();
            screenRenderer.sharedMaterial = screenMat;
            screenRenderer.shadowCastingMode = ShadowCastingMode.Off;
            screenRenderer.receiveShadows = false;

            // Crisp miniature view frustum cone (compact so neighboring cameras stay uncluttered).
            cone = new GameObject("View Cone").AddComponent<LineRenderer>();
            cone.transform.SetParent(visualsRoot.transform, false);
            cone.useWorldSpace = false;
            cone.widthMultiplier = 0.0022f;
            cone.sharedMaterial = coneMat;
            cone.shadowCastingMode = ShadowCastingMode.Off;
            cone.receiveShadows = false;
            float d = 0.115f;
            float h = d * Mathf.Tan(PathCamera.VerticalFov * 0.5f * Mathf.Deg2Rad);
            float w = h * PathCamera.Aspect;
            Vector3 apex = new(0f, 0f, 0.028f);
            Vector3 c1 = new(-w, h, d), c2 = new(w, h, d), c3 = new(w, -h, d), c4 = new(-w, -h, d);
            var pts = new[] { c1, c2, c3, c4, c1, apex, c2, c3, apex, c4 };
            for (int i = 0; i < pts.Length; i++)
                if (pts[i] != apex) pts[i] += apex;
            cone.positionCount = pts.Length;
            cone.SetPositions(pts);

            // High-contrast dark pill badge + bold white number above the camera.
            var badgeGo = new GameObject("Number Badge");
            badgeGo.transform.SetParent(visualsRoot.transform, false);
            badgeGo.transform.localPosition = new Vector3(0f, 0.048f, 0f);
            labelRoot = badgeGo.transform;

            var rim = GameObject.CreatePrimitive(PrimitiveType.Quad);
            rim.name = "Badge Rim";
            SafeDestroy(rim.GetComponent<Collider>());
            rim.transform.SetParent(labelRoot, false);
            rim.transform.localPosition = new Vector3(0f, 0f, 0.002f);
            rim.transform.localScale = new Vector3(0.042f, 0.036f, 1f);
            var rimR = rim.GetComponent<Renderer>();
            rimR.sharedMaterial = bodyMat;
            rimR.shadowCastingMode = ShadowCastingMode.Off;
            rimR.receiveShadows = false;

            var bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bg.name = "Badge Bg";
            SafeDestroy(bg.GetComponent<Collider>());
            bg.transform.SetParent(labelRoot, false);
            bg.transform.localPosition = new Vector3(0f, 0f, 0.001f);
            bg.transform.localScale = new Vector3(0.036f, 0.030f, 1f);
            var bgR = bg.GetComponent<Renderer>();
            bgR.sharedMaterial = badgeBgMat;
            bgR.shadowCastingMode = ShadowCastingMode.Off;
            bgR.receiveShadows = false;

            label = new GameObject("Number").AddComponent<TextMeshPro>();
            label.transform.SetParent(labelRoot, false);
            label.transform.localPosition = new Vector3(0f, 0f, -0.001f);
            label.font = font;
            label.fontSize = 0.28f;
            label.fontStyle = FontStyles.Bold;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.Center;
            label.rectTransform.sizeDelta = new Vector2(0.06f, 0.04f);

            // Pinch to move + rotate; never scale.
            Manipulator = gameObject.AddComponent<ObjectManipulator>();
            Manipulator.AllowedManipulations = TransformFlags.Move | TransformFlags.Rotate;
        }

        static void AddOutlineShell(Transform parent, PrimitiveType type, string name,
                                    Vector3 pos, Quaternion rot, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            SafeDestroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        public static Material MakeOutlineMaterial(Material template, int renderQueue)
        {
            Material mat;
            if (template != null)
            {
                mat = new Material(template);
            }
            else
            {
                Shader s = Shader.Find("VRDirector/CameraOutline");
                mat = new Material(s != null ? s : Shader.Find("Universal Render Pipeline/Unlit"));
                mat.SetFloat("_Cull", (float)CullMode.Front);
            }
            mat.SetColor("_BaseColor", Color.black);
            mat.color = Color.black;
            mat.renderQueue = renderQueue;
            return mat;
        }

        public void SetNumber(int n)
        {
            if (label != null) label.text = n.ToString();
        }

        public void SetHighlight(bool active)
        {
            highlighted = active;
            UpdateColors();
        }

        public void SetPreviewTexture(Texture tex)
        {
            if (screenMat != null)
            {
                screenMat.mainTexture = tex;
                screenMat.SetTexture("_BaseMap", tex);
            }
            if (screenRenderer != null)
                screenRenderer.enabled = tex != null;
        }

        public void SetGrabbable(bool on)
        {
            if (Manipulator != null) Manipulator.enabled = on;
            if (grabCollider != null) grabCollider.enabled = on;
        }

        public void SetVisible(bool visible, bool allowGrab)
        {
            if (visualsRoot != null && visualsRoot.activeSelf != visible)
                visualsRoot.SetActive(visible);
            bool canGrab = visible && allowGrab;
            if (grabCollider != null && grabCollider.enabled != canGrab)
                grabCollider.enabled = canGrab;
            if (Manipulator != null && Manipulator.enabled != canGrab)
                Manipulator.enabled = canGrab;
        }

        void LateUpdate()
        {
            transform.rotation = PathCamera.Level(transform.rotation);
            UpdateColors();

            var head = Camera.main;
            if (head != null && labelRoot != null)
            {
                Vector3 toHead = Vector3.ProjectOnPlane(head.transform.position - labelRoot.position, Vector3.up);
                if (toHead.sqrMagnitude > 1e-6f)
                    labelRoot.rotation = Quaternion.LookRotation(-toHead, Vector3.up);
            }
        }

        void UpdateColors()
        {
            bool active = highlighted || IsGrabbed;
            if (bodyMat != null)
            {
                Color c = active ? ActiveColor : IdleColor;
                bodyMat.color = c;
                bodyMat.SetColor("_BaseColor", c);
            }
            if (coneMat != null)
            {
                Color c = active ? ConeActiveColor : ConeIdleColor;
                coneMat.color = c;
                coneMat.SetColor("_BaseColor", c);
            }
        }

        public static Material MakeOverlayOpaque(Material template, Color color, int renderQueue)
        {
            var mat = template != null
                ? new Material(template)
                : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            mat.SetFloat("_Surface", 0f);
            mat.SetFloat("_ZWrite", 1f);
            mat.SetColor("_BaseColor", color);
            mat.color = color;
            mat.renderQueue = renderQueue;
            return mat;
        }

        void OnDestroy()
        {
            SafeDestroy(bodyMat);
            SafeDestroy(outlineMat);
            SafeDestroy(screenMat);
            SafeDestroy(coneMat);
            SafeDestroy(badgeBgMat);
        }

        public static void SafeDestroy(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }
    }
}
