using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MixedReality.Toolkit.UX;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VRDirector
{
    /// <summary>
    /// Folder-aware World &amp; Representation picker: groups build scenes under
    /// <c>Assets/Scenes/&lt;World&gt;/&lt;World&gt;_&lt;Rep&gt;.unity</c>.
    /// Tap any World (Room, Apartment, Bedroom, Ozama Fortress, Puffin Ruin) to see all
    /// its available representations (3DGS, Point Cloud, Poisson Tex, Wide Cloud) right
    /// below, then tap any representation to enter that exact scene.
    /// </summary>
    public class WorldsPanel : MonoBehaviour
    {
        public XROrigin origin;
        public ShotRenderer shotRenderer;
        public TMP_FontAsset font;
        public Material backgroundMaterial;
        [Tooltip("Prebuilt pool of MRTK buttons (reused for worlds + representation pills).")]
        public PressableButton[] worldButtons;
        public PressableButton close;

        public const float Width = 0.50f, Step = 0.040f, Top = 0.085f;
        const float WorldColStep = 0.228f;
        const int MaxRepButtons = 3;

        public bool IsOpen => gameObject.activeSelf;

        public readonly struct RepEntry
        {
            public readonly string label;
            public readonly string scenePath;
            public RepEntry(string label, string scenePath) { this.label = label; this.scenePath = scenePath; }
        }

        public readonly struct WorldGroup
        {
            public readonly string id;
            public readonly string displayName;
            public readonly string defaultScenePath;
            public readonly List<RepEntry> reps;
            public WorldGroup(string id, string displayName, string defaultScenePath, List<RepEntry> reps)
            {
                this.id = id;
                this.displayName = displayName;
                this.defaultScenePath = defaultScenePath;
                this.reps = reps;
            }
        }

        List<WorldGroup> groups = new();
        readonly List<PressableButton> worldBtns = new();
        readonly List<VRStyledButton> worldStyles = new();
        readonly List<PressableButton> repBtns = new();
        readonly List<VRStyledButton> repStyles = new();
        int selectedWorldIdx;
        string activeScenePath;
        string currentWorldId;

        TextMeshPro title, repHeader;
        bool loading;

        void Awake()
        {
            if (origin == null) origin = FindFirstObjectByType<XROrigin>();
            groups = GroupedWorlds();
            activeScenePath = SceneManager.GetActiveScene().path;
            currentWorldId = CurrentWorldId();
            selectedWorldIdx = Mathf.Max(0, groups.FindIndex(g => string.Equals(g.id, currentWorldId, StringComparison.OrdinalIgnoreCase)));

            int worldCount = Mathf.Min(groups.Count, Mathf.Max(0, worldButtons.Length - MaxRepButtons));
            int worldRows = Mathf.Max(1, Mathf.CeilToInt(worldCount / 2f));

            float repHeaderY = Top - worldRows * Step - 0.012f;
            float repRowY = repHeaderY - 0.032f;
            float closeY = repRowY - 0.048f;
            float panelTop = Top + 0.068f;
            float panelBottom = closeY - 0.034f;
            float height = panelTop - panelBottom;
            float centerY = (panelTop + panelBottom) * 0.5f;

            VRMenuTheme.CreateCard(transform, "Background",
                new Vector3(0f, centerY, 0f), new Vector2(Width, height),
                VRMenuTheme.PanelFill, VRMenuTheme.PanelBorder, radius: 0.018f, borderWidth: 0.0020f);

            title = CreateText("Title", new Vector3(0f, Top + 0.040f, -0.005f), "<b>Worlds</b>",
                               0.26f, Color.white, new Vector2(Width - 0.04f, 0.036f));

            // 2-column world grid
            Vector2 worldBtnSize = new(0.214f, 0.034f);
            for (int i = 0; i < worldCount; i++)
            {
                var b = worldButtons[i];
                b.gameObject.SetActive(true);
                int row = i / 2;
                int col = i % 2;
                bool isLastOdd = (i == worldCount - 1) && (worldCount % 2 == 1);
                float x = isLastOdd ? 0f : (col == 0 ? -WorldColStep * 0.5f : WorldColStep * 0.5f);
                b.transform.localPosition = new Vector3(x, Top - row * Step, -0.012f);

                var styled = VRMenuTheme.StyleButton(b, worldBtnSize, VRMenuTheme.ButtonStyle.Neutral, font, 0.088f);
                int capturedIdx = i;
                b.OnClicked.RemoveAllListeners();
                b.OnClicked.AddListener(() => SelectWorld(capturedIdx));
                worldBtns.Add(b);
                worldStyles.Add(styled);
            }

            // Representation section header + up to 3 representation pills from remaining button pool
            repHeader = CreateText("RepHeader", new Vector3(0f, repHeaderY, -0.005f), "REPRESENTATION",
                                   0.135f, VRMenuTheme.MutedText, new Vector2(Width - 0.04f, 0.024f));
            repHeader.fontStyle = FontStyles.Bold;

            for (int r = 0; r < MaxRepButtons; r++)
            {
                int poolIdx = worldCount + r;
                if (poolIdx >= worldButtons.Length) break;
                var b = worldButtons[poolIdx];
                b.transform.localPosition = new Vector3(0f, repRowY, -0.012f);
                var styled = VRMenuTheme.StyleButton(b, new Vector2(0.140f, 0.036f),
                    VRMenuTheme.ButtonStyle.AccentBlue, font, 0.084f);
                repBtns.Add(b);
                repStyles.Add(styled);
            }

            // Hide any extra unused pool buttons
            for (int i = worldCount + repBtns.Count; i < worldButtons.Length; i++)
                worldButtons[i].gameObject.SetActive(false);

            if (close != null)
            {
                close.transform.localPosition = new Vector3(0f, closeY, -0.012f);
                VRMenuTheme.StyleButton(close, new Vector2(0.150f, 0.032f),
                    VRMenuTheme.ButtonStyle.Neutral, font, 0.085f)?.SetLabel("Close");
                close.OnClicked.RemoveAllListeners();
                close.OnClicked.AddListener(Close);
            }

            RefreshSelection();
            gameObject.SetActive(false);
        }

        TextMeshPro CreateText(string name, Vector3 pos, string text, float size, Color color, Vector2 box)
        {
            var t = new GameObject(name).AddComponent<TextMeshPro>();
            t.transform.SetParent(transform, false);
            t.transform.localPosition = pos;
            t.font = font;
            t.fontSize = size;
            t.color = color;
            t.alignment = TextAlignmentOptions.Center;
            t.rectTransform.sizeDelta = box;
            t.text = text;
            return t;
        }

        void SelectWorld(int idx)
        {
            if (loading || idx < 0 || idx >= groups.Count) return;
            selectedWorldIdx = idx;
            // If this world only has 1 representation and isn't active, load it right away;
            // otherwise show its representation choices cleanly below.
            if (groups[idx].reps.Count == 1 && groups[idx].reps[0].scenePath != activeScenePath)
            {
                Load(groups[idx].reps[0].scenePath, groups[idx].displayName);
                return;
            }
            RefreshSelection();
        }

        void RefreshSelection()
        {
            if (groups.Count == 0) return;
            selectedWorldIdx = Mathf.Clamp(selectedWorldIdx, 0, groups.Count - 1);

            for (int i = 0; i < worldBtns.Count; i++)
            {
                var g = groups[i];
                bool isCurrent = string.Equals(g.id, currentWorldId, StringComparison.OrdinalIgnoreCase);
                bool isSelected = i == selectedWorldIdx;
                var style = isSelected
                    ? VRMenuTheme.ButtonStyle.PrimaryAmber
                    : isCurrent ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.Neutral;
                worldStyles[i]?.SetStyle(style);
                worldStyles[i]?.SetLabel(isCurrent ? $"• {g.displayName}" : g.displayName);
            }

            var sel = groups[selectedWorldIdx];
            if (repHeader != null)
                repHeader.text = $"{sel.displayName.ToUpperInvariant()}  —  CHOOSE REPRESENTATION";

            int n = Mathf.Min(sel.reps.Count, repBtns.Count);
            float totalW = Width - 0.056f;
            float gap = 0.012f;
            float btnW = n > 0 ? (totalW - gap * (n - 1)) / n : 0.14f;
            float startX = -totalW * 0.5f + btnW * 0.5f;

            for (int r = 0; r < repBtns.Count; r++)
            {
                var btn = repBtns[r];
                bool used = r < n;
                btn.gameObject.SetActive(used);
                if (!used) continue;

                var rep = sel.reps[r];
                bool here = rep.scenePath == activeScenePath;
                btn.transform.localPosition = new Vector3(startX + r * (btnW + gap), btn.transform.localPosition.y, -0.012f);
                var styled = VRMenuTheme.StyleButton(btn, new Vector2(btnW, 0.036f),
                    here ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.AccentBlue,
                    font, fontSize: n == 3 ? 0.080f : 0.088f);
                if (styled != null)
                {
                    styled.keepStyleWhenDisabled = here;
                    styled.SetLabel(here ? $"• {rep.label}" : rep.label);
                }
                btn.enabled = !here;
                btn.OnClicked.RemoveAllListeners();
                if (!here)
                {
                    string targetPath = rep.scenePath;
                    string targetLabel = $"{sel.displayName} ({rep.label})";
                    btn.OnClicked.AddListener(() => Load(targetPath, targetLabel));
                }
            }
        }

        /// <summary>All scenes enabled in the build, in build order.</summary>
        public static List<string> Worlds()
        {
            var list = new List<string>();
            for (int i = 0; i < SceneManager.sceneCountInBuildSettings; i++)
                list.Add(SceneUtility.GetScenePathByBuildIndex(i));
            return list;
        }

        /// <summary>Canonical World ID derived from the folder under Assets/Scenes/&lt;World&gt;/.</summary>
        public static string WorldIdOf(string scenePath)
        {
            if (string.IsNullOrEmpty(scenePath)) return "Room";
            string norm = scenePath.Replace('\\', '/');
            int idx = norm.IndexOf("Assets/Scenes/", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string rest = norm.Substring(idx + "Assets/Scenes/".Length);
                int slash = rest.IndexOf('/');
                if (slash > 0)
                {
                    string folder = rest.Substring(0, slash);
                    if (!string.Equals(folder, "Puffin", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(folder, "External", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(folder, "WorldStates", StringComparison.OrdinalIgnoreCase))
                        return folder;
                }
            }
            string file = Path.GetFileNameWithoutExtension(norm);
            int u = file.IndexOf('_');
            if (u > 0) return file.Substring(0, u);
            if (file == "SplatViewer" || file == "PointCloudViewer") return "Room";
            return file.StartsWith("Puffin-") ? file.Substring(7) : file;
        }

        public static string CurrentWorldId()
        {
            var active = SceneManager.GetActiveScene();
            return !string.IsNullOrEmpty(active.path) ? WorldIdOf(active.path) : WorldIdOf(active.name);
        }

        /// <summary>Human-friendly label for a world folder ID.</summary>
        public static string WorldDisplayName(string worldId) => worldId switch
        {
            "Room" => "Room",
            "Apartment" => "Apartment",
            "Bedroom" => "Bedroom",
            "OzamaFortress" => "Ozama Fortress",
            "PuffinRuin" => "Puffin Ruin",
            _ => SplitCamelCase(worldId),
        };

        /// <summary>Short representation label parsed from &lt;World&gt;_&lt;Rep&gt;.unity.</summary>
        public static string RepresentationLabel(string scenePath)
        {
            string file = Path.GetFileNameWithoutExtension(scenePath ?? "");
            int u = file.LastIndexOf('_');
            string suffix = u >= 0 && u + 1 < file.Length ? file.Substring(u + 1) : file;
            return suffix switch
            {
                "3DGS" => "3DGS",
                "PointCloud" => "Point Cloud",
                "PoissonTex" => "Poisson Tex",
                "WideCloud" => "Wide Cloud",
                "Mesh" => "Mesh",
                "SplatViewer" => "3DGS",
                "PointCloudViewer" => "Point Cloud",
                _ => SplitCamelCase(suffix),
            };
        }

        static int RepresentationPriority(string label) => label switch
        {
            "3DGS" => 0,
            "Poisson Tex" => 0,
            "Point Cloud" => 1,
            "Wide Cloud" => 2,
            _ => 3,
        };

        /// <summary>Groups build scenes by World folder with preferred default representation first.</summary>
        public static List<WorldGroup> GroupedWorlds()
        {
            var order = new List<string>();
            var map = new Dictionary<string, List<RepEntry>>(StringComparer.OrdinalIgnoreCase);

            foreach (string path in Worlds())
            {
                if (string.IsNullOrEmpty(path)) continue;
                string wid = WorldIdOf(path);
                if (!map.TryGetValue(wid, out var list))
                {
                    list = new List<RepEntry>();
                    map[wid] = list;
                    order.Add(wid);
                }
                list.Add(new RepEntry(RepresentationLabel(path), path));
            }

            var result = new List<WorldGroup>(order.Count);
            foreach (string wid in order)
            {
                var reps = map[wid].OrderBy(r => RepresentationPriority(r.label)).ToList();
                result.Add(new WorldGroup(wid, WorldDisplayName(wid), reps[0].scenePath, reps));
            }
            return result;
        }

        /// <summary>All representation scenes belonging to the currently active world.</summary>
        public static List<RepEntry> RepresentationsForCurrentWorld()
        {
            string wid = CurrentWorldId();
            var match = GroupedWorlds().FirstOrDefault(g => string.Equals(g.id, wid, StringComparison.OrdinalIgnoreCase));
            return match.reps ?? new List<RepEntry>();
        }

        /// <summary>Short button label (kept for backwards compatibility).</summary>
        public static string DisplayName(string scenePath) => WorldDisplayName(WorldIdOf(scenePath));

        public void Open()
        {
            var head = origin.Camera.transform;
            Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            transform.SetPositionAndRotation(head.position + fwd * 0.55f - 0.12f * Vector3.up,
                                             Quaternion.LookRotation(fwd, Vector3.up));
            RefreshSelection();
            gameObject.SetActive(true);
        }

        public void Close() => gameObject.SetActive(false);

        public void Toggle()
        {
            if (IsOpen) Close(); else Open();
        }

        public void LoadScenePath(string path, string label = null) => Load(path, label ?? DisplayName(path));

        void Load(string path, string displayName)
        {
            if (loading || string.IsNullOrEmpty(path) || (shotRenderer != null && shotRenderer.IsBusy)) return;
            if (path == SceneManager.GetActiveScene().path) { Close(); return; }
            loading = true;
            var camTool = FindFirstObjectByType<CameraPathTool>();
            if (camTool != null) camTool.StashForSession();
            if (shotRenderer != null) shotRenderer.Stop();
            if (title != null) title.text = $"<b>Loading {displayName}...</b>";
            foreach (var b in worldBtns) if (b != null) b.enabled = false;
            foreach (var b in repBtns) if (b != null) b.enabled = false;
            SceneManager.LoadSceneAsync(path, LoadSceneMode.Single);
        }

        static string SplitCamelCase(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length + 4);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (i > 0 && char.IsUpper(c) && char.IsLower(s[i - 1])) sb.Append(' ');
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
