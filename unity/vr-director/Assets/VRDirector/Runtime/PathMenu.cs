using System.Linq;
using MixedReality.Toolkit;
using MixedReality.Toolkit.SpatialManipulation;
using MixedReality.Toolkit.UX;
using TMPro;
using UnityEngine;

namespace VRDirector
{
    /// <summary>
    /// Tabbed Spatial Dock on the left palm (turn the palm toward you; poke with your right
    /// index finger). Organizes controls into three clean tabs — Direct, Move, and World —
    /// styled with <see cref="VRMenuTheme"/> dark-slate rounded cards and semantic accents.
    /// </summary>
    public class PathMenu : MonoBehaviour
    {
        public CameraPathTool tool;
        public ShotRenderer shot;
        public VRLocomotion locomotion;
        public VRJumpTool jumpTool;
        public MiniatureModeTool miniatureTool;
        public HelpPanel help;
        public ShotsPanel shots;
        public WorldsPanel worlds;
        [Tooltip("Optional: only in scenes built with Build World State Scene.")]
        public WorldStatePanel worldState;
        public PressableButton newCamera, undo, clear, save, resetPosition, speed, generate, shotsButton, helpButton,
                               worldsButton, worldStateButton, jumpButton, fallButton, miniatureButton, roofCutButton;

        public enum Tab { Direct, Move, World }

        const float DockWidth = 0.332f;
        const float DockHeight = 0.200f;
        const float TopBarY = 0.068f;
        const float ButtonZ = -0.008f;

        Tab activeTab = Tab.Direct;
        GameObject directGroup, moveGroup, worldGroup;
        VRStyledButton tabDirectStyle, tabMoveStyle, tabWorldStyle;
        VRStyledButton newCamStyle, genStyle, undoStyle, speedStyle, saveStyle, shotsStyle, clearStyle;
        VRStyledButton teleportStyle, miniStyle, roofStyle, jumpStyle, fallStyle, resetStyle;
        VRStyledButton worldsStyle, worldStateStyle, helpStyle;
        PressableButton teleportButton;
        TextMeshPro statusChipText;

        float savedAt = -10f;
        float onGroundAt = -10f;
        float clearArmedAt = -10f;
        float resetArmedAt = -10f;
        int cachedShotCount;
        bool wasRendering;
        bool wasShotsOpen;

        void Awake()
        {
            // Left palm only, so the right hand stays free to press buttons and hold cameras.
            foreach (var s in GetComponentsInChildren<SolverHandler>(true))
                s.TrackedHandedness = Handedness.Left;

            BuildSpatialDock();

            newCamera.OnClicked.AddListener(() =>
            {
                if (shot != null) shot.DismissNotice();
                if (locomotion != null) locomotion.CancelTeleportAim();
                if (jumpTool != null) jumpTool.CancelAim();
                if (miniatureTool != null && miniatureTool.IsActive)
                {
                    if (miniatureTool.IsHolding) miniatureTool.CancelHeld();
                    else miniatureTool.NewCamera();
                }
                else
                {
                    if (tool.IsHolding) tool.CancelHeld(); else tool.NewCamera();
                }
            });
            undo.OnClicked.AddListener(() =>
            {
                if (miniatureTool != null && miniatureTool.IsHolding) miniatureTool.CancelHeld();
                else tool.Undo();
            });
            clear.OnClicked.AddListener(() =>
            {
                if (tool.Cameras.Count == 0 && !tool.IsHolding) return;
                if (Time.time - clearArmedAt > 3f)
                {
                    clearArmedAt = Time.time;
                    return;
                }
                clearArmedAt = -10f;
                if (miniatureTool != null) miniatureTool.CancelHeld();
                tool.Clear();
            });
            save.OnClicked.AddListener(() => { tool.Save(); savedAt = Time.time; });
            speed.OnClicked.AddListener(shot.CycleSpeed);
            generate.OnClicked.AddListener(() =>
            {
                if (locomotion != null) locomotion.CancelTeleportAim();
                if (jumpTool != null) jumpTool.StopMotion();
                if (miniatureTool != null && miniatureTool.IsActive) miniatureTool.Exit();
                CloseAll();
                shot.Generate();
            });
            shotsButton.OnClicked.AddListener(() =>
            {
                if (shot.IsWatching || shot.IsRiding) shot.Stop();
                else { CloseAll(except: shots); shots.Toggle(); }
            });
            if (helpButton != null && help != null)
                helpButton.OnClicked.AddListener(() => { CloseAll(except: help); help.Toggle(); });
            if (worldsButton != null && worlds != null)
                worldsButton.OnClicked.AddListener(() => { CloseAll(except: worlds); worlds.Toggle(); });
            if (worldStateButton != null && worldState != null)
                worldStateButton.OnClicked.AddListener(() => { CloseAll(except: worldState); worldState.Toggle(); });
            if (jumpButton != null && jumpTool != null)
            {
                jumpButton.OnClicked.AddListener(() =>
                {
                    if (miniatureTool != null && miniatureTool.IsActive) return;
                    if (locomotion != null) locomotion.CancelTeleportAim();
                    if (tool.IsHolding) tool.CancelHeld();
                    jumpTool.ToggleAim();
                });
            }
            if (fallButton != null && jumpTool != null)
            {
                fallButton.OnClicked.AddListener(() =>
                {
                    if (miniatureTool != null && miniatureTool.IsActive) return;
                    if (locomotion != null) locomotion.CancelTeleportAim();
                    if (tool.IsHolding) tool.CancelHeld();
                    if (!jumpTool.Fall() && !jumpTool.IsMoving) onGroundAt = Time.time;
                });
            }
            if (miniatureButton != null && miniatureTool != null)
            {
                miniatureButton.OnClicked.AddListener(() =>
                {
                    if (locomotion != null) locomotion.CancelTeleportAim();
                    CloseAll();
                    miniatureTool.Toggle();
                });
            }
            if (roofCutButton != null && miniatureTool != null)
            {
                roofCutButton.OnClicked.AddListener(() =>
                {
                    if (miniatureTool.IsActive) miniatureTool.ToggleCeilingCut();
                });
            }
            resetPosition.OnClicked.AddListener(() =>
            {
                if (miniatureTool != null && miniatureTool.IsActive)
                {
                    miniatureTool.ResetView(alignToUserHeading: true);
                    return;
                }
                if (Time.time - resetArmedAt > 3f)
                {
                    resetArmedAt = Time.time;
                    return;
                }
                resetArmedAt = -10f;
                if (jumpTool != null) jumpTool.StopMotion();
                locomotion.ResetToSpawn();
            });

            SelectTab(Tab.Direct);
        }

        void Start() => RefreshShotCount();

        void RefreshShotCount() => cachedShotCount = ShotLibrary.List().Count;

        void BuildSpatialDock()
        {
            var content = GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "MenuContent") ?? transform;
            var collection = GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "ButtonCollection") ?? content;
            content.localScale = Vector3.one * 0.88f;

            // Hide legacy MRTK hand-menu backplate, flat black quads, headers, and divider.
            foreach (var t in content.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == "UX.HandMenu.Backplate" || t.name == "Black Backing"
                    || t.name == "Header" || t.name == "Divider")
                {
                    t.gameObject.SetActive(false);
                }
            }

            int uiLayer = gameObject.layer;
            TMP_FontAsset font = tool != null ? tool.font : null;

            // Main rounded dark-slate spatial dock card.
            VRMenuTheme.CreateCard(content, "SpatialDockCard", new Vector3(0f, 0f, 0.012f),
                new Vector2(DockWidth, DockHeight),
                VRMenuTheme.PanelFill, VRMenuTheme.PanelBorder, radius: 0.016f, borderWidth: 0.0018f, layer: uiLayer);

            // Top tab rail card (left) + live camera status pill (right).
            VRMenuTheme.CreateCard(content, "TabRailCard", new Vector3(-0.036f, TopBarY, 0.004f),
                new Vector2(0.228f, 0.034f),
                VRMenuTheme.RailFill, VRMenuTheme.RailBorder, radius: 0.009f, borderWidth: 0.0012f, layer: uiLayer);

            var chipGo = VRMenuTheme.CreateCard(content, "StatusChip", new Vector3(0.118f, TopBarY, 0.004f),
                new Vector2(0.068f, 0.032f),
                VRMenuTheme.RailFill, VRMenuTheme.RailBorder, radius: 0.014f, borderWidth: 0.0012f, layer: uiLayer);
            statusChipText = new GameObject("StatusChipText").AddComponent<TextMeshPro>();
            statusChipText.transform.SetParent(content, false);
            statusChipText.transform.localPosition = new Vector3(0.118f, TopBarY, -0.002f);
            if (font != null) statusChipText.font = font;
            statusChipText.fontSize = 0.072f;
            statusChipText.fontStyle = FontStyles.Bold;
            statusChipText.color = VRMenuTheme.MutedText;
            statusChipText.alignment = TextAlignmentOptions.Center;
            statusChipText.rectTransform.sizeDelta = new Vector2(0.064f, 0.028f);
            statusChipText.gameObject.layer = uiLayer;
            _ = chipGo;

            // Create the 3 segmented top tabs (Direct | Move | World).
            GameObject btnTemplate = (tool != null && tool.preciseToggleButtonPrefab != null)
                ? tool.preciseToggleButtonPrefab
                : (helpButton != null ? helpButton.gameObject : newCamera.gameObject);

            tabDirectStyle = CreateTabButton(collection, btnTemplate, "Tab_Direct", "Direct",
                new Vector3(-0.110f, TopBarY, ButtonZ), font, uiLayer, () => SelectTab(Tab.Direct));
            tabMoveStyle = CreateTabButton(collection, btnTemplate, "Tab_Move", "Move",
                new Vector3(-0.036f, TopBarY, ButtonZ), font, uiLayer, () => SelectTab(Tab.Move));
            tabWorldStyle = CreateTabButton(collection, btnTemplate, "Tab_World", "World",
                new Vector3(0.038f, TopBarY, ButtonZ), font, uiLayer, () => SelectTab(Tab.World));

            // Create per-tab container groups.
            directGroup = CreateGroup(collection, "Group_Direct", uiLayer);
            moveGroup = CreateGroup(collection, "Group_Move", uiLayer);
            worldGroup = CreateGroup(collection, "Group_World", uiLayer);

            // --- Direct tab (default) ---
            newCamStyle = PlaceButton(newCamera, directGroup.transform, new Vector3(-0.078f, 0.017f, ButtonZ),
                new Vector2(0.148f, 0.046f), VRMenuTheme.ButtonStyle.PrimaryAmber, font, 0.095f);
            genStyle = PlaceButton(generate, directGroup.transform, new Vector3(0.078f, 0.017f, ButtonZ),
                new Vector2(0.148f, 0.046f), VRMenuTheme.ButtonStyle.PrimaryTeal, font, 0.095f);

            undoStyle = PlaceButton(undo, directGroup.transform, new Vector3(-0.103f, -0.031f, ButtonZ),
                new Vector2(0.096f, 0.034f), VRMenuTheme.ButtonStyle.Neutral, font, 0.085f);
            speedStyle = PlaceButton(speed, directGroup.transform, new Vector3(0f, -0.031f, ButtonZ),
                new Vector2(0.096f, 0.034f), VRMenuTheme.ButtonStyle.Neutral, font, 0.080f);
            saveStyle = PlaceButton(save, directGroup.transform, new Vector3(0.103f, -0.031f, ButtonZ),
                new Vector2(0.096f, 0.034f), VRMenuTheme.ButtonStyle.Neutral, font, 0.085f);

            shotsStyle = PlaceButton(shotsButton, directGroup.transform, new Vector3(-0.078f, -0.072f, ButtonZ),
                new Vector2(0.148f, 0.034f), VRMenuTheme.ButtonStyle.AccentBlue, font, 0.086f);
            clearStyle = PlaceButton(clear, directGroup.transform, new Vector3(0.078f, -0.072f, ButtonZ),
                new Vector2(0.148f, 0.034f), VRMenuTheme.ButtonStyle.Danger, font, 0.086f);

            // --- Move tab ---
            // Guarantee Jump & Fall exist and work in every scene (even legacy scenes not yet refreshed).
            if (jumpTool == null)
            {
                jumpTool = FindFirstObjectByType<VRJumpTool>(FindObjectsInactive.Include);
                if (jumpTool == null)
                {
                    var host = tool != null ? tool.gameObject : gameObject;
                    jumpTool = host.AddComponent<VRJumpTool>();
                    jumpTool.origin = tool != null ? tool.origin : FindFirstObjectByType<Unity.XR.CoreUtils.XROrigin>();
                    jumpTool.locomotion = locomotion;
                    jumpTool.font = font;
                }
                if (shot != null && shot.jumpTool == null) shot.jumpTool = jumpTool;
                if (miniatureTool != null && miniatureTool.jumpTool == null) miniatureTool.jumpTool = jumpTool;
            }
            if (jumpButton == null && btnTemplate != null)
            {
                var jGo = Instantiate(btnTemplate, moveGroup.transform);
                jGo.name = "Jump";
                SceneLayers.SetLayerRecursively(jGo, uiLayer);
                jumpButton = jGo.GetComponent<PressableButton>();
                jumpButton?.OnClicked.RemoveAllListeners();
            }
            if (fallButton == null && btnTemplate != null)
            {
                var fGo = Instantiate(btnTemplate, moveGroup.transform);
                fGo.name = "Fall";
                SceneLayers.SetLayerRecursively(fGo, uiLayer);
                fallButton = fGo.GetComponent<PressableButton>();
                fallButton?.OnClicked.RemoveAllListeners();
            }

            var tpGo = Instantiate(btnTemplate, moveGroup.transform);
            tpGo.name = "Teleport";
            tpGo.transform.localPosition = new Vector3(-0.078f, 0.018f, ButtonZ);
            tpGo.transform.localRotation = Quaternion.identity;
            tpGo.transform.localScale = Vector3.one;
            SceneLayers.SetLayerRecursively(tpGo, uiLayer);
            teleportButton = tpGo.GetComponent<PressableButton>();
            if (teleportButton != null)
            {
                teleportButton.OnClicked.RemoveAllListeners();
                teleportButton.OnClicked.AddListener(() =>
                {
                    if (miniatureTool != null && miniatureTool.IsActive) return;
                    if (jumpTool != null) jumpTool.CancelAim();
                    if (tool.IsHolding) tool.CancelHeld();
                    if (locomotion != null) locomotion.ToggleTeleportAim();
                });
            }
            teleportStyle = VRMenuTheme.StyleButton(teleportButton, new Vector2(0.148f, 0.042f),
                VRMenuTheme.ButtonStyle.PrimaryTeal, font, 0.088f);

            miniStyle = PlaceButton(miniatureButton, moveGroup.transform, new Vector3(0.078f, 0.018f, ButtonZ),
                new Vector2(0.148f, 0.042f), VRMenuTheme.ButtonStyle.Neutral, font, 0.092f);

            jumpStyle = PlaceButton(jumpButton, moveGroup.transform, new Vector3(-0.078f, -0.028f, ButtonZ),
                new Vector2(0.148f, 0.040f), VRMenuTheme.ButtonStyle.Neutral, font, 0.090f);
            fallStyle = PlaceButton(fallButton, moveGroup.transform, new Vector3(0.078f, -0.028f, ButtonZ),
                new Vector2(0.148f, 0.040f), VRMenuTheme.ButtonStyle.Neutral, font, 0.090f);

            resetStyle = PlaceButton(resetPosition, moveGroup.transform, new Vector3(-0.078f, -0.072f, ButtonZ),
                new Vector2(0.148f, 0.034f), VRMenuTheme.ButtonStyle.Neutral, font, 0.086f);
            roofStyle = PlaceButton(roofCutButton, moveGroup.transform, new Vector3(0.078f, -0.072f, ButtonZ),
                new Vector2(0.148f, 0.034f), VRMenuTheme.ButtonStyle.Neutral, font, 0.086f);

            // --- World tab ---
            bool hasWorldState = worldStateButton != null && worldState != null;
            if (hasWorldState)
            {
                worldsStyle = PlaceButton(worldsButton, worldGroup.transform, new Vector3(-0.078f, 0.020f, ButtonZ),
                    new Vector2(0.148f, 0.044f), VRMenuTheme.ButtonStyle.AccentBlue, font, 0.088f);
                worldStateStyle = PlaceButton(worldStateButton, worldGroup.transform, new Vector3(0.078f, 0.020f, ButtonZ),
                    new Vector2(0.148f, 0.044f), VRMenuTheme.ButtonStyle.PrimaryAmber, font, 0.088f);
            }
            else
            {
                worldsStyle = PlaceButton(worldsButton, worldGroup.transform, new Vector3(0f, 0.020f, ButtonZ),
                    new Vector2(0.304f, 0.044f), VRMenuTheme.ButtonStyle.AccentBlue, font, 0.092f);
            }

            // Representation switcher row (e.g. 3DGS | Point Cloud, or Poisson Tex | Point Cloud | Wide Cloud)
            var reps = WorldsPanel.RepresentationsForCurrentWorld();
            string activeScenePath = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
            if (reps.Count > 1)
            {
                int n = Mathf.Min(reps.Count, 3);
                float totalW = 0.304f;
                float gap = 0.008f;
                float repW = (totalW - gap * (n - 1)) / n;
                float startX = -totalW * 0.5f + repW * 0.5f;
                for (int i = 0; i < n; i++)
                {
                    var rep = reps[i];
                    bool isHere = rep.scenePath == activeScenePath;
                    var rGo = Instantiate(btnTemplate, worldGroup.transform);
                    rGo.name = $"Rep_{rep.label}";
                    rGo.transform.localPosition = new Vector3(startX + i * (repW + gap), -0.029f, ButtonZ);
                    rGo.transform.localRotation = Quaternion.identity;
                    rGo.transform.localScale = Vector3.one;
                    SceneLayers.SetLayerRecursively(rGo, uiLayer);
                    var rBtn = rGo.GetComponent<PressableButton>();
                    var rStyle = VRMenuTheme.StyleButton(rBtn, new Vector2(repW, 0.034f),
                        isHere ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.Neutral,
                        font, fontSize: n == 3 ? 0.076f : 0.084f);
                    if (rStyle != null)
                    {
                        rStyle.keepStyleWhenDisabled = isHere;
                        rStyle.SetLabel(isHere ? $"• {rep.label}" : rep.label);
                    }
                    if (rBtn != null)
                    {
                        rBtn.OnClicked.RemoveAllListeners();
                        rBtn.enabled = !isHere;
                        if (!isHere)
                        {
                            string targetPath = rep.scenePath;
                            string targetLbl = rep.label;
                            rBtn.OnClicked.AddListener(() =>
                            {
                                if (tool != null) tool.StashForSession();
                                if (worlds != null) worlds.LoadScenePath(targetPath, targetLbl);
                                else UnityEngine.SceneManagement.SceneManager.LoadSceneAsync(targetPath,
                                    UnityEngine.SceneManagement.LoadSceneMode.Single);
                            });
                        }
                    }
                }
            }

            helpStyle = PlaceButton(helpButton, worldGroup.transform, new Vector3(0f, -0.072f, ButtonZ),
                new Vector2(0.304f, 0.034f), VRMenuTheme.ButtonStyle.Neutral, font, 0.084f);
        }

        static GameObject CreateGroup(Transform parent, string name, int layer)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.layer = layer;
            return go;
        }

        static VRStyledButton CreateTabButton(Transform parent, GameObject template, string name, string label,
                                              Vector3 pos, TMP_FontAsset font, int layer, UnityEngine.Events.UnityAction onClick)
        {
            var go = Instantiate(template, parent);
            go.name = name;
            go.transform.localPosition = pos;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            SceneLayers.SetLayerRecursively(go, layer);
            var btn = go.GetComponent<PressableButton>();
            if (btn != null)
            {
                btn.OnClicked.RemoveAllListeners();
                btn.OnClicked.AddListener(onClick);
            }
            var styled = VRMenuTheme.StyleButton(btn, new Vector2(0.072f, 0.028f),
                VRMenuTheme.ButtonStyle.TabIdle, font, fontSize: 0.078f, radius: 0.007f);
            styled?.SetLabel(label);
            return styled;
        }

        static VRStyledButton PlaceButton(PressableButton btn, Transform group, Vector3 localPos, Vector2 size,
                                          VRMenuTheme.ButtonStyle style, TMP_FontAsset font, float fontSize)
        {
            if (btn == null) return null;
            btn.transform.SetParent(group, false);
            btn.transform.localPosition = localPos;
            btn.transform.localRotation = Quaternion.identity;
            btn.transform.localScale = Vector3.one;
            return VRMenuTheme.StyleButton(btn, size, style, font, fontSize);
        }

        public void SelectTab(Tab tab)
        {
            activeTab = tab;
            if (directGroup != null) directGroup.SetActive(tab == Tab.Direct);
            if (moveGroup != null) moveGroup.SetActive(tab == Tab.Move);
            if (worldGroup != null) worldGroup.SetActive(tab == Tab.World);

            tabDirectStyle?.SetStyle(tab == Tab.Direct ? VRMenuTheme.ButtonStyle.TabActive : VRMenuTheme.ButtonStyle.TabIdle);
            tabMoveStyle?.SetStyle(tab == Tab.Move ? VRMenuTheme.ButtonStyle.TabActive : VRMenuTheme.ButtonStyle.TabIdle);
            tabWorldStyle?.SetStyle(tab == Tab.World ? VRMenuTheme.ButtonStyle.TabActive : VRMenuTheme.ButtonStyle.TabIdle);
        }

        void Update()
        {
            bool miniOn = miniatureTool != null && miniatureTool.IsActive;
            bool holding = tool.IsHolding || (miniatureTool != null && miniatureTool.IsHolding);
            bool busy = shot != null && shot.IsBusy;
            bool watching = shot != null && shot.IsWatching;
            bool riding = shot != null && shot.IsRiding;
            bool shotsOpen = shots != null && shots.IsOpen;

            if ((wasRendering && !busy) || (wasShotsOpen && !shotsOpen))
                RefreshShotCount();
            wasRendering = busy;
            wasShotsOpen = shotsOpen;

            // Live status pill in the top-right corner.
            if (statusChipText != null)
            {
                int cams = tool.Cameras.Count;
                string chip = watching ? "Watch"
                            : riding ? "Ride"
                            : miniOn ? "Mini"
                            : cams == 1 ? "1 cam" : $"{cams} cams";
                if (statusChipText.text != chip) statusChipText.text = chip;
            }

            // Direct tab labels & styles.
            string speedShort = shot.speed == ShotRenderer.Speed.Medium ? "Med" : shot.speed.ToString();
            newCamStyle?.SetStyle(holding ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.PrimaryAmber);
            SetLabel(newCamera, holding
                ? "Cancel camera"
                : "+ New camera\n<size=66%>Pinch to place</size>");

            genStyle?.SetStyle(busy ? VRMenuTheme.ButtonStyle.Neutral : VRMenuTheme.ButtonStyle.PrimaryTeal);
            SetLabel(generate, busy
                ? "Rendering..."
                : $"Generate shot\n<size=66%>{shot.speed} · {shot.fps} fps</size>");

            bool justSaved = Time.time - savedAt < 2f;
            saveStyle?.SetStyle(justSaved ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.Neutral);
            SetLabel(save, justSaved ? "Saved" : "Save");

            SetLabel(speed, $"Speed: {speedShort}");

            bool clearArmed = Time.time - clearArmedAt < 3f;
            SetLabel(clear, clearArmed ? "Confirm clear" : "Clear all");

            bool stopAction = watching || riding;
            shotsStyle?.SetStyle(stopAction || shotsOpen ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.AccentBlue);
            SetLabel(shotsButton, watching ? "Stop video"
                                : riding ? "Stop ride"
                                : shotsOpen ? "Close shots"
                                : cachedShotCount > 0 ? $"Shots ({cachedShotCount})" : "Shots");

            // Move tab labels & styles.
            if (teleportButton != null && locomotion != null)
            {
                teleportButton.enabled = !miniOn;
                bool tpAim = locomotion.IsTeleportAiming;
                teleportStyle?.SetStyle(tpAim ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.PrimaryTeal);
                SetLabel(teleportButton, tpAim
                    ? "Cancel teleport"
                    : "Teleport\n<size=64%>Aim & pinch to blink</size>");
            }
            bool resetArmed = !miniOn && Time.time - resetArmedAt < 3f;
            resetStyle?.SetStyle(resetArmed ? VRMenuTheme.ButtonStyle.Danger : VRMenuTheme.ButtonStyle.Neutral);
            SetLabel(resetPosition, miniOn ? "Reset mini" : resetArmed ? "Confirm reset" : "Reset position");
            if (miniatureButton != null && miniatureTool != null)
            {
                miniStyle?.SetStyle(miniOn ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.Neutral);
                SetLabel(miniatureButton, miniOn ? "Exit mini" : "Miniature");
            }
            if (roofCutButton != null && miniatureTool != null)
            {
                roofCutButton.enabled = miniOn;
                roofStyle?.SetStyle(miniOn && miniatureTool.CeilingCutEnabled
                    ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.Neutral);
                SetLabel(roofCutButton, !miniOn ? "Roof cut"
                                      : miniatureTool.CeilingCutEnabled ? "Roof: Cut" : "Roof: Full");
            }
            if (jumpButton != null && jumpTool != null)
            {
                jumpButton.enabled = !miniOn;
                bool jumpActive = jumpTool.IsAiming || jumpTool.IsJumping;
                jumpStyle?.SetStyle(jumpActive ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.Neutral);
                SetLabel(jumpButton, jumpTool.IsAiming ? "Cancel jump" : jumpTool.IsJumping ? "Jumping..." : "Jump");
            }
            if (fallButton != null && jumpTool != null)
            {
                fallButton.enabled = !miniOn;
                bool fallActive = jumpTool.IsFalling;
                fallStyle?.SetStyle(fallActive ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.Neutral);
                SetLabel(fallButton, jumpTool.IsFalling ? "Falling..."
                                     : Time.time - onGroundAt < 1.5f ? "On ground" : "Fall");
            }

            // World tab labels & styles.
            if (worldsButton != null && worlds != null)
            {
                worldsStyle?.SetStyle(worlds.IsOpen ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.AccentBlue);
                SetLabel(worldsButton, worlds.IsOpen ? "Close worlds" : "Worlds\n<size=66%>Switch scene</size>");
            }
            if (worldStateButton != null && worldState != null)
            {
                worldStateStyle?.SetStyle(worldState.IsOpen ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.PrimaryAmber);
                SetLabel(worldStateButton, worldState.IsOpen ? "Close state" : "World state\n<size=66%>Lat/Lon · Gravity</size>");
            }
            if (helpButton != null && help != null)
            {
                helpStyle?.SetStyle(help.IsOpen ? VRMenuTheme.ButtonStyle.ActiveGreen : VRMenuTheme.ButtonStyle.Neutral);
                SetLabel(helpButton, help.IsOpen ? "Close guide" : "Controls guide");
            }
        }

        /// <summary>Closes every panel but <paramref name="except"/> (so a button toggles its own).</summary>
        void CloseAll(Component except = null)
        {
            if (shot != null) shot.DismissNotice();
            if (help != null && except != help) help.Close();
            if (shots != null && except != shots) shots.Close();
            if (worlds != null && except != worlds) worlds.Close();
            if (worldState != null && except != worldState) worldState.Close();
        }

        /// <summary>Sets the text of an MRTK text button (not its icon glyph).</summary>
        public static void SetLabel(Component button, string text)
        {
            if (button == null) return;
            var styled = button.GetComponent<VRStyledButton>();
            if (styled != null) { styled.SetLabel(text); return; }
            var label = button.GetComponentsInChildren<TMP_Text>(true)
                .FirstOrDefault(t => !t.gameObject.name.Contains("Icon"));
            if (label != null && label.text != text) label.text = text;
        }
    }
}
