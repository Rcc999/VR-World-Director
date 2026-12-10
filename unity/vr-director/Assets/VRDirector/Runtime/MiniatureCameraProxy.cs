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
        static readonly Color IdleColor = new(0.85f, 0.92f, 1f, 1f);
        static readonly Color ActiveColor = new(1f, 0.80f, 0.22f, 1f);
        static readonly Color ConeIdleColor = new(0.30f, 0.85f, 1f, 1f);
        static readonly Color ConeActiveColor = new(1f, 0.84f, 0.30f, 1f);

        const int ProxyRenderQueue = 2560; // Transparent early: after diorama backdrop (2510) & miniature geometry (2520)

        public ObjectManipulator Manipulator { get; private set; }
        public bool IsGrabbed => Manipulator != null && Manipulator.isSelected;

        Renderer bodyRenderer, lensRenderer, screenRenderer;
        Material bodyMat, screenMat, coneMat;
        LineRenderer cone;
        TextMeshPro label;
        BoxCollider grabCollider;
        GameObject visualsRoot;
        bool highlighted;

        public static MiniatureCameraProxy Create(Transform parent, Material bodyTemplate, Material lineTemplate,
                                                  Material screenTemplate, TMP_FontAsset font)
        {
            var go = new GameObject("Mini Camera Proxy");
            go.transform.SetParent(parent, false);
            var proxy = go.AddComponent<MiniatureCameraProxy>();
            proxy.Build(bodyTemplate, lineTemplate, screenTemplate, font);
            return proxy;
        }

        void Build(Material bodyTemplate, Material lineTemplate, Material screenTemplate, TMP_FontAsset font)
        {
            // Generous pinch collider on the root so bare-hand grabbing feels forgiving.
            grabCollider = gameObject.AddComponent<BoxCollider>();
            grabCollider.size = new Vector3(0.074f, 0.054f, 0.056f);
            grabCollider.center = new Vector3(0f, 0f, 0.005f);

            visualsRoot = new GameObject("Visuals");
            visualsRoot.transform.SetParent(transform, false);

            bodyMat = MakeOverlayOpaque(bodyTemplate, IdleColor, ProxyRenderQueue);
            screenMat = MakeOverlayOpaque(screenTemplate, Color.white, ProxyRenderQueue + 2);
            coneMat = MakeOverlayOpaque(lineTemplate, ConeIdleColor, ProxyRenderQueue + 1);

            var bodyGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            bodyGo.name = "Body";
            SafeDestroy(bodyGo.GetComponent<Collider>());
            bodyGo.transform.SetParent(visualsRoot.transform, false);
            bodyGo.transform.localScale = new Vector3(0.058f, 0.038f, 0.030f);
            bodyRenderer = bodyGo.GetComponent<Renderer>();
            bodyRenderer.sharedMaterial = bodyMat;
            bodyRenderer.shadowCastingMode = ShadowCastingMode.Off;
            bodyRenderer.receiveShadows = false;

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

            // Live 1:1 preview quad on the back of the camera body.
            var screen = GameObject.CreatePrimitive(PrimitiveType.Quad);
            screen.name = "Preview Screen";
            SafeDestroy(screen.GetComponent<Collider>());
            screen.transform.SetParent(visualsRoot.transform, false);
            screen.transform.localPosition = new Vector3(0f, 0f, -0.016f);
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
            cone.widthMultiplier = 0.0020f;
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

            // Number label above the camera.
            label = new GameObject("Number").AddComponent<TextMeshPro>();
            label.transform.SetParent(visualsRoot.transform, false);
            label.transform.localPosition = new Vector3(0f, 0.044f, 0f);
            label.font = font;
            label.fontSize = 0.34f;
            label.color = Color.white;
            label.alignment = TextAlignmentOptions.Center;
            label.rectTransform.sizeDelta = new Vector2(0.14f, 0.06f);

            // Pinch to move + rotate; never scale.
            Manipulator = gameObject.AddComponent<ObjectManipulator>();
            Manipulator.AllowedManipulations = TransformFlags.Move | TransformFlags.Rotate;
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
            if (head != null && label != null)
            {
                Vector3 toHead = Vector3.ProjectOnPlane(head.transform.position - label.transform.position, Vector3.up);
                if (toHead.sqrMagnitude > 1e-6f)
                    label.transform.rotation = Quaternion.LookRotation(-toHead, Vector3.up);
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
            SafeDestroy(screenMat);
            SafeDestroy(coneMat);
        }

        public static void SafeDestroy(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }
    }
}
