using System.Collections.Generic;
using System.IO;
using MixedReality.Toolkit.UX;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VRDirector
{
    /// <summary>
    /// Scene picker: one button per world in the build (the 3DGS room, the Puffin
    /// scenes...), 12 per page in two columns, with Prev / Next when there are more.
    /// Pressing one loads that Unity scene; each scene keeps its own cameras (camera_path)
    /// and shots. The current world's button is greyed out and shown as "&gt; Name &lt;".
    /// </summary>
    public class WorldsPanel : MonoBehaviour
    {
        public XROrigin origin;
        public ShotRenderer shotRenderer;
        public TMP_FontAsset font;
        public Material backgroundMaterial;
        [Tooltip("World buttons, top to bottom; extra ones are hidden.")]
        public PressableButton[] worldButtons;
        public PressableButton close;

        public const float Width = 0.30f, Step = 0.036f, Top = 0.05f;
        const int Rows = 6;              // world buttons per column; two columns per page
        const float ColumnStep = 0.144f; // 128 mm buttons + 16 mm gap
        const float Scale = 1.4f;        // shown larger than built: easier to read and hit

        public bool IsOpen => gameObject.activeSelf;

        TextMeshPro title;
        bool loading;
        List<string> worlds;
        PressableButton prev, next;
        int page, pages;

        void Awake()
        {
            if (origin == null) origin = FindFirstObjectByType<XROrigin>();
            var bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bg.name = "Background";
            Destroy(bg.GetComponent<Collider>());
            bg.transform.SetParent(transform, false);
            bg.GetComponent<Renderer>().sharedMaterial = backgroundMaterial;

            title = new GameObject("Title").AddComponent<TextMeshPro>();
            title.transform.SetParent(transform, false);
            title.transform.localPosition = new Vector3(0, Top + 0.025f, -0.005f);
            title.font = font;
            title.fontSize = 0.35f;
            title.alignment = TextAlignmentOptions.Center;
            title.rectTransform.sizeDelta = new Vector2(Width + ColumnStep - 0.02f, 0.04f);

            worlds = Worlds();
            int perPage = Mathf.Min(worldButtons.Length, 2 * Rows);
            pages = Mathf.Max(1, Mathf.CeilToInt(worlds.Count / (float)perPage));
            for (int i = 0; i < worldButtons.Length; i++)
                worldButtons[i].transform.localPosition = new Vector3((i / Rows - 0.5f) * ColumnStep,
                    Top - (i % Rows) * Step, worldButtons[i].transform.localPosition.z);

            // Page buttons: copies of Close (made before Close gets its listener).
            float pageRow = Top - Rows * Step, closeRow = pageRow - (pages > 1 ? Step : 0);
            if (close != null && pages > 1)
            {
                prev = Instantiate(close, transform);
                next = Instantiate(close, transform);
                prev.name = "Prev"; next.name = "Next";
                PathMenu.SetLabel(prev, "< Prev");
                PathMenu.SetLabel(next, "Next >");
                prev.transform.localPosition = new Vector3(-0.5f * ColumnStep, pageRow, -0.012f);
                next.transform.localPosition = new Vector3(0.5f * ColumnStep, pageRow, -0.012f);
                prev.OnClicked.AddListener(() => ShowPage(page - 1));
                next.OnClicked.AddListener(() => ShowPage(page + 1));
            }
            if (close != null)
            {
                close.transform.localPosition = new Vector3(0, closeRow, -0.012f);
                close.OnClicked.AddListener(Close);
            }
            float height = Top + 0.05f - closeRow + Step * 0.5f + 0.02f;
            bg.transform.localScale = new Vector3(Width + ColumnStep, height, 1);
            bg.transform.localPosition = new Vector3(0, Top + 0.05f - height / 2, 0);

            // Open on the page that holds the current world.
            int here = worlds.IndexOf(SceneManager.GetActiveScene().path);
            ShowPage(here < 0 ? 0 : here / perPage);
            gameObject.SetActive(false);
        }

        void ShowPage(int p)
        {
            int perPage = Mathf.Min(worldButtons.Length, 2 * Rows);
            page = (p % pages + pages) % pages;
            string current = SceneManager.GetActiveScene().path;
            for (int i = 0; i < worldButtons.Length; i++)
            {
                var b = worldButtons[i];
                int w = page * perPage + i;
                bool used = i < perPage && w < worlds.Count;
                b.gameObject.SetActive(used);
                b.OnClicked.RemoveAllListeners();
                if (!used) continue;
                string path = worlds[w];
                bool here = path == current;
                PathMenu.SetLabel(b, here ? $"> {DisplayName(path)} <" : DisplayName(path));
                b.enabled = !here && !loading;
                b.OnClicked.AddListener(() => Load(path));
            }
            title.text = pages > 1 ? $"<b>Worlds</b>  {page + 1}/{pages}" : "<b>Worlds</b>";
        }

        /// <summary>Scenes enabled in the build, in build order.</summary>
        public static List<string> Worlds()
        {
            var list = new List<string>();
            for (int i = 0; i < SceneManager.sceneCountInBuildSettings; i++)
                list.Add(SceneUtility.GetScenePathByBuildIndex(i));
            return list;
        }

        /// <summary>Short button label: "SplatViewer" → "Room 3DGS", "Puffin-Indoor" → "Indoor".</summary>
        public static string DisplayName(string scenePath)
        {
            string name = Path.GetFileNameWithoutExtension(scenePath);
            if (name == "SplatViewer") return "Room 3DGS";
            if (name == "PointCloudViewer") return "Point cloud";
            return name.StartsWith("Puffin-") ? name.Substring(7) : name;
        }

        public void Open()
        {
            var head = origin.Camera.transform;
            Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            transform.SetPositionAndRotation(head.position + fwd * 0.65f - 0.15f * Vector3.up,
                                             Quaternion.LookRotation(fwd, Vector3.up));
            transform.localScale = Vector3.one * Scale;
            gameObject.SetActive(true);
        }

        public void Close() => gameObject.SetActive(false);

        public void Toggle()
        {
            if (IsOpen) Close(); else Open();
        }

        void Load(string path)
        {
            if (loading || (shotRenderer != null && shotRenderer.IsBusy)) return;
            loading = true;
            if (shotRenderer != null) shotRenderer.Stop();
            title.text = $"<b>Loading {DisplayName(path)}...</b>";
            foreach (var b in worldButtons) b.enabled = false;
            if (prev != null) { prev.enabled = false; next.enabled = false; }
            SceneManager.LoadSceneAsync(path, LoadSceneMode.Single);
        }
    }
}
