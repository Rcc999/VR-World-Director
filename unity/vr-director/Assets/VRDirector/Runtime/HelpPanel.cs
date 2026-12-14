using System.Collections;
using MixedReality.Toolkit.UX;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VRDirector
{
    /// <summary>
    /// Compact 4-Tile Gesture Quick-Card shown once per session on app entry (and reopenable
    /// anytime via World → Controls guide). Uses <see cref="VRMenuTheme"/> dark-slate rounded
    /// cards and semantic color pills for 1–2, Left 1–3, Right 1–3, and Left Palm Up.
    /// </summary>
    public class HelpPanel : MonoBehaviour
    {
        public XROrigin origin;
        public TMP_FontAsset font;
        public Material backgroundMaterial;
        public PressableButton closeButton;

        public const float Width = 0.56f, Height = 0.34f;

        static bool shownThisSession;

        public bool IsOpen => gameObject.activeSelf;

        VRStyledButton closeStyled;
        TextMeshPro worldChipText;

        void Awake()
        {
            if (origin == null) origin = FindFirstObjectByType<XROrigin>();
            int layer = SceneLayers.Overlay >= 0 ? SceneLayers.Overlay : gameObject.layer;

            // Main obsidian rounded card.
            VRMenuTheme.CreateCard(transform, "Background", Vector3.zero, new Vector2(Width, Height),
                VRMenuTheme.PanelFill, VRMenuTheme.PanelBorder, radius: 0.018f, borderWidth: 0.0020f, layer: layer);

            // Header: title (left) + live world/representation pill (right).
            var title = AddText(transform, "Title", new Vector3(-0.085f, 0.132f, -0.004f),
                "<b>VR World Director — Quick Controls</b>", 0.155f, Color.white,
                TextAlignmentOptions.Left, new Vector2(0.34f, 0.032f), layer);
            _ = title;

            VRMenuTheme.CreateCard(transform, "WorldChip", new Vector3(0.175f, 0.132f, -0.002f),
                new Vector2(0.165f, 0.028f), VRMenuTheme.Hex(0x162233), VRMenuTheme.Hex(0x304563),
                radius: 0.012f, borderWidth: 0.0012f, layer: layer);
            worldChipText = AddText(transform, "WorldChipText", new Vector3(0.175f, 0.132f, -0.005f),
                CurrentWorldBadge(), 0.095f, VRMenuTheme.Hex(0x93C5FD),
                TextAlignmentOptions.Center, new Vector2(0.156f, 0.024f), layer);
            worldChipText.fontStyle = FontStyles.Bold;

            // 2x2 Gesture Quick-Tiles.
            BuildTile(new Vector3(-0.133f, 0.054f, -0.002f),
                badge: "Right 1–2", badgeFill: VRMenuTheme.Hex(0xF97316), badgeText: VRMenuTheme.Hex(0x0B0F16),
                heading: "Cameras & UI",
                body: "Thumb + Index grabs, rotates & places cameras and drags sliders.", layer);

            BuildTile(new Vector3(0.133f, 0.054f, -0.002f),
                badge: "Left 1–2", badgeFill: VRMenuTheme.Hex(0x10B981), badgeText: VRMenuTheme.Hex(0x061510),
                heading: "Move Around",
                body: "Pinch & pull Left 1–2 (palm away) to glide smoothly across the ground.", layer);

            BuildTile(new Vector3(-0.133f, -0.048f, -0.002f),
                badge: "Move Tab", badgeFill: VRMenuTheme.Hex(0x3B82F6), badgeText: Color.white,
                heading: "Teleport & Jump",
                body: "Click Teleport or Jump in Move, aim with right hand, pinch 1–2 to go.", layer);

            BuildTile(new Vector3(0.133f, -0.048f, -0.002f),
                badge: "Left Palm Up", badgeFill: VRMenuTheme.Hex(0x26344A), badgeText: VRMenuTheme.Hex(0xE2E8F0),
                heading: "Spatial Menu",
                body: "Turn left palm toward you for Direct, Move & World tabs.", layer);

            // Footer note (left) + primary CTA button (right).
            AddText(transform, "FooterNote", new Vector3(-0.088f, -0.128f, -0.004f),
                "Right 1–2 never moves the world  ·  Reopen via World → Controls guide",
                0.095f, VRMenuTheme.MutedText, TextAlignmentOptions.Left, new Vector2(0.34f, 0.028f), layer);

            if (closeButton != null)
            {
                closeButton.transform.localPosition = new Vector3(0.168f, -0.128f, -0.012f);
                closeButton.transform.localRotation = Quaternion.identity;
                SceneLayers.SetLayerRecursively(closeButton.gameObject, layer);
                closeStyled = VRMenuTheme.StyleButton(closeButton, new Vector2(0.175f, 0.036f),
                    VRMenuTheme.ButtonStyle.PrimaryTeal, font, fontSize: 0.092f, radius: 0.009f);
                closeStyled?.SetLabel("Start Directing");
                closeButton.OnClicked.RemoveAllListeners();
                closeButton.OnClicked.AddListener(Close);
            }

            // Show once per session on first scene entry; stay closed on subsequent world switches.
            if (shownThisSession)
                gameObject.SetActive(false);
        }

        IEnumerator Start()
        {
            if (shownThisSession)
            {
                gameObject.SetActive(false);
                yield break;
            }
            yield return null; // wait one frame so head pose is tracked
            shownThisSession = true;
            Open(isInitialWelcome: true);
        }

        void BuildTile(Vector3 pos, string badge, Color badgeFill, Color badgeText,
                       string heading, string body, int layer)
        {
            const float tw = 0.252f, th = 0.090f;
            var tile = new GameObject($"Tile_{heading}").transform;
            tile.SetParent(transform, false);
            tile.localPosition = pos;

            VRMenuTheme.CreateCard(tile, "TileBg", Vector3.zero, new Vector2(tw, th),
                VRMenuTheme.RailFill, VRMenuTheme.RailBorder, radius: 0.011f, borderWidth: 0.0014f, layer: layer);

            float pillW = Mathf.Clamp(0.068f + badge.Length * 0.0055f, 0.078f, 0.118f);
            float pillX = -tw * 0.5f + 0.012f + pillW * 0.5f;
            VRMenuTheme.CreateCard(tile, "BadgeBg", new Vector3(pillX, 0.025f, -0.002f),
                new Vector2(pillW, 0.022f), badgeFill, badgeFill, radius: 0.006f, borderWidth: 0.0005f, layer: layer);
            var bTxt = AddText(tile, "BadgeText", new Vector3(pillX, 0.025f, -0.004f), badge,
                0.088f, badgeText, TextAlignmentOptions.Center, new Vector2(pillW - 0.006f, 0.020f), layer);
            bTxt.fontStyle = FontStyles.Bold;

            var hTxt = AddText(tile, "Heading", new Vector3(pillX + pillW * 0.5f + 0.056f, 0.025f, -0.004f),
                heading, 0.110f, Color.white, TextAlignmentOptions.Left, new Vector2(0.112f, 0.022f), layer);
            hTxt.fontStyle = FontStyles.Bold;

            AddText(tile, "Body", new Vector3(0f, -0.015f, -0.004f), body,
                0.095f, VRMenuTheme.MutedText, TextAlignmentOptions.TopLeft,
                new Vector2(tw - 0.024f, 0.046f), layer);
        }

        TextMeshPro AddText(Transform parent, string name, Vector3 pos, string text,
                            float size, Color color, TextAlignmentOptions align, Vector2 box, int layer)
        {
            var tmp = new GameObject(name).AddComponent<TextMeshPro>();
            tmp.transform.SetParent(parent, false);
            tmp.transform.localPosition = pos;
            if (font != null) tmp.font = font;
            tmp.fontSize = size;
            tmp.color = color;
            tmp.alignment = align;
            tmp.rectTransform.sizeDelta = box;
            tmp.text = text;
            tmp.gameObject.layer = layer;
            return tmp;
        }

        static string CurrentWorldBadge()
        {
            var active = SceneManager.GetActiveScene();
            string path = !string.IsNullOrEmpty(active.path) ? active.path : active.name;
            string world = WorldsPanel.WorldDisplayName(WorldsPanel.WorldIdOf(path));
            string rep = WorldsPanel.RepresentationLabel(path);
            return $"{world} · {rep}";
        }

        public void Open() => Open(isInitialWelcome: false);

        void Open(bool isInitialWelcome)
        {
            if (worldChipText != null) worldChipText.text = CurrentWorldBadge();
            if (closeStyled != null)
            {
                closeStyled.SetStyle(isInitialWelcome ? VRMenuTheme.ButtonStyle.PrimaryTeal : VRMenuTheme.ButtonStyle.Neutral);
                closeStyled.SetLabel(isInitialWelcome ? "Start Directing" : "Close");
            }
            if (origin != null && origin.Camera != null)
            {
                // Arm's reach (0.62 m), slightly below eye level, facing you.
                var head = origin.Camera.transform;
                Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
                transform.SetPositionAndRotation(head.position + fwd * 0.62f - 0.08f * Vector3.up,
                                                 Quaternion.LookRotation(fwd, Vector3.up));
            }
            gameObject.SetActive(true);
        }

        public void Close() => gameObject.SetActive(false);

        public void Toggle()
        {
            if (IsOpen) Close(); else Open();
        }
    }
}
