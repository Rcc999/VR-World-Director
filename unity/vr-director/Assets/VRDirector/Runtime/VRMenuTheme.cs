using System.Linq;
using MixedReality.Toolkit.UX;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRDirector
{
    /// <summary>
    /// Shared dark-slate spatial UI design system for VR Director's hand dock and floating
    /// panels. Replaces MRTK's default glowing blue frontplates/backplates with razor-sharp
    /// SDF rounded-rectangle cards (<c>VRDirector/MenuCard</c>) while preserving MRTK's poke
    /// colliders, audio, and physical press-depth travel.
    /// </summary>
    public static class VRMenuTheme
    {
        public enum ButtonStyle
        {
            Neutral,
            PrimaryAmber,
            PrimaryTeal,
            AccentBlue,
            ActiveGreen,
            Danger,
            TabIdle,
            TabActive,
            Disabled,
        }

        public readonly struct Palette
        {
            public readonly Color fill, hover, border, text;
            public Palette(Color fill, Color hover, Color border, Color text)
            {
                this.fill = fill;
                this.hover = hover;
                this.border = border;
                this.text = text;
            }
        }

        public static readonly Color PanelFill = Hex(0x0D121A);
        public static readonly Color PanelBorder = Hex(0x2B374B);
        public static readonly Color RailFill = Hex(0x141C28);
        public static readonly Color RailBorder = Hex(0x232F42);
        public static readonly Color NoticeBorder = Hex(0xF97316);
        public static readonly Color MutedText = Hex(0x9FB0C7);

        static readonly int FillColorId = Shader.PropertyToID("_FillColor");
        static readonly int BorderColorId = Shader.PropertyToID("_BorderColor");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int SizeId = Shader.PropertyToID("_Size");
        static readonly int RadiusId = Shader.PropertyToID("_Radius");
        static readonly int BorderId = Shader.PropertyToID("_Border");

        static Material sharedCardMaterial;

        public static Material CardMaterial
        {
            get
            {
                if (sharedCardMaterial != null) return sharedCardMaterial;
                var res = Resources.Load<Material>("VRMenuCard");
                if (res != null)
                {
                    sharedCardMaterial = res;
                    return sharedCardMaterial;
                }
                var shader = Shader.Find("VRDirector/MenuCard")
                          ?? Shader.Find("Universal Render Pipeline/Unlit");
                sharedCardMaterial = new Material(shader) { name = "VRMenuCard_Runtime" };
                return sharedCardMaterial;
            }
        }

        public static Palette GetPalette(ButtonStyle style) => style switch
        {
            ButtonStyle.PrimaryAmber => new(Hex(0xF97316), Hex(0xFB923C), Hex(0xFDBA74), Hex(0x0B0F16)),
            ButtonStyle.PrimaryTeal  => new(Hex(0x10B981), Hex(0x34D399), Hex(0x6EE7B7), Hex(0x061510)),
            ButtonStyle.AccentBlue   => new(Hex(0x18263B), Hex(0x223654), Hex(0x3B82F6), Hex(0xDBEAFE)),
            ButtonStyle.ActiveGreen  => new(Hex(0x16372C), Hex(0x1E4B3C), Hex(0x34D399), Hex(0xA7F3D0)),
            ButtonStyle.Danger       => new(Hex(0x26161B), Hex(0x381D25), Hex(0x7A2F3E), Hex(0xFCA5A5)),
            ButtonStyle.TabIdle      => new(Hex(0x141C28), Hex(0x1C2738), Hex(0x141C28), Hex(0x9FB0C7)),
            ButtonStyle.TabActive    => new(Hex(0x243248), Hex(0x2D3E59), Hex(0x4C6487), Color.white),
            ButtonStyle.Disabled     => new(Hex(0x11161F), Hex(0x11161F), Hex(0x1D2634), Hex(0x5E6E85)),
            _                        => new(Hex(0x161F2D), Hex(0x1F2C40), Hex(0x283549), Hex(0xEDF2F8)),
        };

        /// <summary>Creates a rounded-rect SDF card quad with zero collider.</summary>
        public static GameObject CreateCard(Transform parent, string name, Vector3 localPos, Vector2 size,
                                            Color fill, Color border, float radius = 0.012f, float borderWidth = 0.0016f,
                                            int layer = -1)
        {
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = name;
            DestroyCollider(quad);
            quad.transform.SetParent(parent, false);
            quad.transform.localPosition = localPos;
            quad.transform.localRotation = Quaternion.identity;
            quad.transform.localScale = new Vector3(size.x, size.y, 1f);
            if (layer >= 0) quad.layer = layer;
            else if (parent != null) quad.layer = parent.gameObject.layer;

            var r = quad.GetComponent<Renderer>();
            ApplyCardProps(r, size, fill, border, radius, borderWidth);
            return quad;
        }

        /// <summary>Applies rounded-rect SDF styling to an existing quad Renderer.</summary>
        public static void ApplyCardProps(Renderer r, Vector2 size, Color fill, Color border,
                                          float radius = 0.012f, float borderWidth = 0.0016f)
        {
            if (r == null) return;
            r.sharedMaterial = CardMaterial;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            var mpb = new MaterialPropertyBlock();
            r.GetPropertyBlock(mpb);
            mpb.SetColor(FillColorId, fill);
            mpb.SetColor(BorderColorId, border);
            mpb.SetColor(BaseColorId, fill);
            mpb.SetColor(ColorId, fill);
            mpb.SetVector(SizeId, new Vector4(size.x, size.y, 0f, 0f));
            mpb.SetFloat(RadiusId, radius);
            mpb.SetFloat(BorderId, borderWidth);
            r.SetPropertyBlock(mpb);
        }

        /// <summary>
        /// Replaces MRTK's default blue frontplate/backplate renderers on <paramref name="button"/>
        /// with a crisp rounded-rect card that follows <c>CompressableButtonVisuals</c> press travel.
        /// </summary>
        public static VRStyledButton StyleButton(PressableButton button, Vector2 size, ButtonStyle style,
                                                 TMP_FontAsset font = null, float fontSize = 0.095f,
                                                 float radius = 0.0075f)
        {
            if (button == null) return null;
            var styled = button.GetComponent<VRStyledButton>();
            if (styled == null) styled = button.gameObject.AddComponent<VRStyledButton>();
            styled.Configure(button, size, style, font, fontSize, radius);
            return styled;
        }

        public static Color Hex(int rgb, float a = 1f) =>
            new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, a);

        internal static void DestroyCollider(GameObject go)
        {
            var c = go.GetComponent<Collider>();
            if (c == null) return;
            if (Application.isPlaying) Object.Destroy(c);
            else Object.DestroyImmediate(c);
        }
    }

    /// <summary>
    /// Drives the custom dark-slate rounded card and hover/disabled feedback for an MRTK
    /// <see cref="PressableButton"/> without MRTK's blue plate renderers ever reappearing.
    /// </summary>
    public class VRStyledButton : MonoBehaviour
    {
        PressableButton button;
        Renderer plateRenderer;
        TMP_Text label;
        Vector2 size = new(0.128f, 0.032f);
        float radius = 0.0075f;
        VRMenuTheme.ButtonStyle baseStyle = VRMenuTheme.ButtonStyle.Neutral;
        public bool keepStyleWhenDisabled;
        bool lastHovered;
        bool lastEnabled = true;
        bool initialized;

        public void Configure(PressableButton btn, Vector2 cardSize, VRMenuTheme.ButtonStyle style,
                              TMP_FontAsset font, float fontSize, float cornerRadius)
        {
            button = btn;
            size = cardSize;
            baseStyle = style;
            radius = cornerRadius;

            transform.localScale = Vector3.one;
            var col = btn.GetComponent<BoxCollider>();
            if (col != null)
            {
                col.size = new Vector3(size.x, size.y, Mathf.Max(col.size.z, 0.030f));
                col.center = new Vector3(0f, 0f, col.center.z);
            }

            // Find the button's main text label first so we keep its renderer intact.
            label = btn.GetComponentsInChildren<TMP_Text>(true)
                .FirstOrDefault(t => !t.gameObject.name.Contains("Icon"));

            // Disable/remove MRTK FrontPlatePulse scripts that expect the stripped FrontPlate MeshRenderer
            // (prevents FrontPlatePulse.Start() NullReferenceExceptions on Android XR).
            foreach (var mb in btn.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb == null) continue;
                string tn = mb.GetType().Name;
                if (tn.Contains("FrontPlatePulse") || tn.Contains("PulseShader"))
                {
                    mb.enabled = false;
                    if (Application.isPlaying) Destroy(mb);
                }
            }

            // Strip every MRTK blue plate / highlight / legacy black backing renderer so
            // MRTK's Animator / StateVisualizer can never flash blue plates back on.
            var textRenderer = label != null ? label.GetComponent<Renderer>() : null;
            foreach (var r in btn.GetComponentsInChildren<Renderer>(true))
            {
                if (r == textRenderer || r.gameObject.name == "VRCardPlate") continue;
                r.enabled = false;
                if (Application.isPlaying)
                {
                    if (r is MeshRenderer || r is SpriteRenderer) Destroy(r);
                }
            }
            // Hide legacy "Black Backing" quads created by earlier builds.
            foreach (var t in btn.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == "Black Backing") t.gameObject.SetActive(false);
            }

            // Attach our crisp card plate to CompressableButtonVisuals so it physically
            // depresses along +Z when poked with a finger.
            Transform visuals = btn.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(t => t.name == "CompressableButtonVisuals") ?? btn.transform;
            Transform existingPlate = visuals.Find("VRCardPlate");
            GameObject plateGo;
            if (existingPlate != null)
            {
                plateGo = existingPlate.gameObject;
                plateGo.transform.localPosition = new Vector3(0f, 0f, -0.008f);
                plateGo.transform.localScale = new Vector3(size.x, size.y, 1f);
            }
            else
            {
                plateGo = VRMenuTheme.CreateCard(visuals, "VRCardPlate",
                    new Vector3(0f, 0f, -0.008f), size,
                    VRMenuTheme.PanelFill, VRMenuTheme.PanelBorder, radius, 0.0014f, btn.gameObject.layer);
            }
            plateRenderer = plateGo.GetComponent<Renderer>();

            if (label != null)
            {
                if (font != null) label.font = font;
                label.fontSize = fontSize;
                label.fontStyle = FontStyles.Bold;
                label.alignment = TextAlignmentOptions.Center;
                label.textWrappingMode = TextWrappingModes.Normal;
                label.overflowMode = TextOverflowModes.Truncate;
                var rt = label.rectTransform;
                rt.SetParent(visuals, false);
                rt.localPosition = new Vector3(0f, 0f, -0.0105f);
                rt.localRotation = Quaternion.identity;
                rt.localScale = Vector3.one;
                rt.sizeDelta = new Vector2(Mathf.Max(0.02f, size.x - 0.012f), Mathf.Max(0.016f, size.y - 0.004f));
                label.gameObject.layer = btn.gameObject.layer;
            }

            initialized = true;
            lastHovered = false;
            lastEnabled = btn.enabled;
            ApplyVisual(hovered: false);
        }

        public void SetStyle(VRMenuTheme.ButtonStyle style)
        {
            bool enabledNow = button == null || button.enabled;
            if (baseStyle == style && enabledNow == lastEnabled && initialized) return;
            baseStyle = style;
            lastEnabled = enabledNow;
            ApplyVisual(lastHovered);
        }

        public void SetLabel(string text)
        {
            if (label != null && label.text != text) label.text = text;
        }

        void Update()
        {
            if (!initialized || button == null) return;
            bool enabledNow = button.enabled;
            bool hoveredNow = enabledNow && button.isHovered;
            if (enabledNow != lastEnabled || hoveredNow != lastHovered)
            {
                lastEnabled = enabledNow;
                lastHovered = hoveredNow;
                ApplyVisual(hoveredNow);
            }
        }

        void ApplyVisual(bool hovered)
        {
            var effective = (button != null && !button.enabled && !keepStyleWhenDisabled)
                ? VRMenuTheme.ButtonStyle.Disabled
                : baseStyle;
            var pal = VRMenuTheme.GetPalette(effective);
            Color fill = hovered ? pal.hover : pal.fill;
            Color border = hovered ? Color.Lerp(pal.border, Color.white, 0.25f) : pal.border;
            VRMenuTheme.ApplyCardProps(plateRenderer, size, fill, border, radius, 0.0014f);
            if (label != null) label.color = pal.text;
        }
    }
}
