using System.Linq;
using MixedReality.Toolkit;
using MixedReality.Toolkit.SpatialManipulation;
using MixedReality.Toolkit.UX;
using TMPro;
using UnityEngine;

namespace VRDirector
{
    /// <summary>
    /// The MRTK hand menu on the left palm (turn the palm toward you; poke the buttons
    /// with the right index finger): New camera / Cancel, Undo, Clear all, Save |
    /// Speed (Slow / Medium / Fast), Generate, Shots (browse, watch, ride, edit, rename,
    /// delete; "Stop" while one plays) | Jump, Fall, Worlds (scene picker), World state
    /// (world state scenes only), Reset position, Help.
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

        float savedAt = -10f;
        float onGroundAt = -10f;

        void Awake()
        {
            // Left palm only, so the right hand stays free to press buttons and hold cameras.
            foreach (var s in GetComponentsInChildren<SolverHandler>(true))
                s.TrackedHandedness = Handedness.Left;

            newCamera.OnClicked.AddListener(() =>
            {
                shot.DismissNotice();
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
                if (miniatureTool != null) miniatureTool.CancelHeld();
                tool.Clear();
            });
            save.OnClicked.AddListener(() => { tool.Save(); savedAt = Time.time; });
            speed.OnClicked.AddListener(shot.CycleSpeed);
            generate.OnClicked.AddListener(() =>
            {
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
                    if (tool.IsHolding) tool.CancelHeld();
                    jumpTool.ToggleAim();
                });
            }
            if (fallButton != null && jumpTool != null)
            {
                fallButton.OnClicked.AddListener(() =>
                {
                    if (miniatureTool != null && miniatureTool.IsActive) return;
                    if (tool.IsHolding) tool.CancelHeld();
                    if (!jumpTool.Fall() && !jumpTool.IsMoving) onGroundAt = Time.time;
                });
            }
            if (miniatureButton != null && miniatureTool != null)
            {
                miniatureButton.OnClicked.AddListener(() =>
                {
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
                if (jumpTool != null) jumpTool.StopMotion();
                locomotion.ResetToSpawn();
            });
        }

        void Update()
        {
            bool miniOn = miniatureTool != null && miniatureTool.IsActive;
            bool holding = tool.IsHolding || (miniatureTool != null && miniatureTool.IsHolding);
            SetLabel(newCamera, holding ? "Cancel camera" : "New camera");
            SetLabel(save, Time.time - savedAt < 2f ? "Saved" : "Save");
            SetLabel(speed, $"Speed: {shot.speed}");
            SetLabel(generate, shot.IsBusy ? "Rendering..." : "Generate");
            SetLabel(shotsButton, shot.IsWatching ? "Stop video" : shot.IsRiding ? "Stop ride"
                                  : shots.IsOpen ? "Close shots" : "Shots");
            SetLabel(helpButton, help.IsOpen ? "Close help" : "Help");
            SetLabel(resetPosition, miniOn ? "Reset mini" : "Reset position");
            if (worldsButton != null && worlds != null) SetLabel(worldsButton, worlds.IsOpen ? "Close worlds" : "Worlds");
            if (worldStateButton != null && worldState != null)
                SetLabel(worldStateButton, worldState.IsOpen ? "Close state" : "World state");
            if (jumpButton != null && jumpTool != null)
            {
                jumpButton.enabled = !miniOn;
                SetLabel(jumpButton, jumpTool.IsAiming ? "Cancel jump" : jumpTool.IsJumping ? "Jumping..." : "Jump");
            }
            if (fallButton != null && jumpTool != null)
            {
                fallButton.enabled = !miniOn;
                SetLabel(fallButton, jumpTool.IsFalling ? "Falling..."
                                     : Time.time - onGroundAt < 1.5f ? "On ground" : "Fall");
            }
            if (miniatureButton != null && miniatureTool != null)
                SetLabel(miniatureButton, miniOn ? "Exit mini" : "Miniature");
            if (roofCutButton != null && miniatureTool != null)
            {
                roofCutButton.enabled = miniOn;
                SetLabel(roofCutButton, !miniOn ? "Roof cut"
                                      : miniatureTool.CeilingCutEnabled ? "Roof: Cut" : "Roof: Full");
            }
        }

        /// <summary>Closes every panel but <paramref name="except"/> (so a button toggles its own).</summary>
        void CloseAll(Component except = null)
        {
            if (shot != null) shot.DismissNotice();
            if (except != help) help.Close();
            if (except != shots) shots.Close();
            if (worlds != null && except != worlds) worlds.Close();
            if (worldState != null && except != worldState) worldState.Close();
        }

        /// <summary>Sets the text of an MRTK text button (not its icon glyph).</summary>
        public static void SetLabel(Component button, string text)
        {
            var label = button.GetComponentsInChildren<TMP_Text>(true)
                .FirstOrDefault(t => !t.gameObject.name.Contains("Icon"));
            if (label != null && label.text != text) label.text = text;
        }
    }
}
