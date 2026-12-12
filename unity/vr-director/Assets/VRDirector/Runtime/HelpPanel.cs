using MixedReality.Toolkit.UX;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;

namespace VRDirector
{
    /// <summary>
    /// A panel listing every gesture and menu button. Starts hidden; open it on demand
    /// from the menu and close it with its Close button.
    /// </summary>
    public class HelpPanel : MonoBehaviour
    {
        public XROrigin origin;
        public TMP_FontAsset font;
        public Material backgroundMaterial;
        public PressableButton closeButton;

        public const float Width = 0.78f, Height = 0.98f;

        const string Text =
            "<b>VR Director - controls</b>\n\n" +
            "<b>1–2 Pinch (Thumb + Index)</b>  grab, rotate, or place cameras & use UI\n" +
            "<b>Left 1–3 Pinch (Thumb + Middle)</b>  hold to aim Teleport arc, release to blink\n" +
            "<b>Right 1–3 Pinch (Thumb + Middle)</b>  hold & pull for smooth short-range glide\n" +
            "<b>Menu</b>  turn your LEFT palm toward you (Direct / Move / World tabs)\n\n" +
            "<b>+ New camera</b>  appears in your right hand; aim and 1–2 pinch to place\n" +
            "<b>Precise view</b>  tap Precise next to any camera for Fine/Normal/Coarse sliders & −/+ steppers\n" +
            "<b>Generate shot</b>  render a smooth shot along cameras 1 > 2 > 3...\n" +
            "<b>Shots</b>  Watch on screen, Ride along the path, Edit, Rename, or Delete\n" +
            "<b>Teleport / Jump / Fall</b>  blink on the floor, jump to high angles, or drop down\n" +
            "<b>Miniature & Roof cut</b>  tabletop diorama mode with ceiling cutaway\n" +
            "<b>Worlds & World state</b>  switch scenes and inspect Puffin physics (gravity, latitude, replays)";

        public bool IsOpen => gameObject.activeSelf;

        void Awake()
        {
            if (origin == null) origin = FindFirstObjectByType<XROrigin>();
            VRMenuTheme.CreateCard(transform, "Background", Vector3.zero, new Vector2(Width, Height),
                VRMenuTheme.PanelFill, VRMenuTheme.PanelBorder, radius: 0.020f, borderWidth: 0.0022f);

            var text = new GameObject("Text").AddComponent<TextMeshPro>();
            text.transform.SetParent(transform, false);
            text.transform.localPosition = new Vector3(0, -0.02f, -0.005f); // below the Close button
            text.font = font;
            text.fontSize = 0.22f;
            text.color = Color.white;
            text.alignment = TextAlignmentOptions.TopLeft;
            text.rectTransform.sizeDelta = new Vector2(Width - 0.06f, Height - 0.12f);
            text.text = Text;

            if (closeButton != null)
            {
                VRMenuTheme.StyleButton(closeButton, new Vector2(0.128f, 0.034f), VRMenuTheme.ButtonStyle.Neutral, font, 0.085f);
                closeButton.OnClicked.AddListener(Close);
            }
            gameObject.SetActive(false);
        }

        public void Open()
        {
            // Within arm's reach (0.6 m), a bit below the eyes, facing you.
            var head = origin.Camera.transform;
            Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            transform.SetPositionAndRotation(head.position + fwd * 0.6f - 0.1f * Vector3.up,
                                             Quaternion.LookRotation(fwd, Vector3.up));
            gameObject.SetActive(true);
        }

        public void Close() => gameObject.SetActive(false);

        public void Toggle()
        {
            if (IsOpen) Close(); else Open();
        }
    }
}
