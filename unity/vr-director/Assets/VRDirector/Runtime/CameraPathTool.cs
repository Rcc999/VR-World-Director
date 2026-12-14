using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;

namespace VRDirector
{
    /// <summary>
    /// Camera keyframe editing (Step 2 of the project):
    /// - <see cref="NewCamera"/> puts a camera in your right hand, with a live preview
    ///   on its back; aim it and pinch (right hand) to place it where it is.
    /// - Placed cameras are numbered 1, 2, 3... in order and joined by a smooth path
    ///   (Catmull-Rom); pinch one to move or rotate it.
    /// - <see cref="Undo"/> removes the last camera, <see cref="Clear"/> all of them.
    /// - <see cref="Save"/> writes them to &lt;persistentDataPath&gt;/camera_path_&lt;scene&gt;.json;
    ///   they are loaded back when the app starts.
    /// </summary>
    public class CameraPathTool : MonoBehaviour
    {
        public XROrigin origin;
        public VRLocomotion locomotion;
        public Material bodyMaterial, lineMaterial, screenMaterial, outlineMaterial;
        public GameObject preciseToggleButtonPrefab, preciseSliderPrefab;
        public TMP_FontAsset font;
        public Vector2Int previewSize = new(384, 216);

        [Tooltip("Where the held camera sits relative to the right pinch point, along the pointing direction (m).")]
        public float holdDistance = 0.12f;

        [Tooltip("Load saved camera_path_<scene>.json on Start. Disabled in User Study scenes.")]
        public bool loadOnStart = true;

        public IReadOnlyList<PathCamera> Cameras => cameras;
        public PathCamera HeldCamera => held;
        public bool IsHolding => held != null;
        public event Action OnCamerasChanged;

        [Serializable] public class SavedCamera
        {
            public Vector3 position;
            public Quaternion rotation;
            public SavedCamera(Vector3 p, Quaternion r) { position = p; rotation = r; }
        }

        [Serializable] class SavedPath
        {
            public string coordinates = "Unity: meters, y up, left-handed, floor at y=0";
            public float verticalFovDeg = PathCamera.VerticalFov, aspect = PathCamera.Aspect;
            public SavedCamera[] cameras;
        }

        /// <summary>One file per world folder so cameras persist across 3DGS / Point Cloud / Poisson Tex switches.</summary>
        public static string SavePath => Path.Combine(Application.persistentDataPath,
            $"camera_path_{WorldsPanel.CurrentWorldId()}.json");
        /// <summary>Previous per-scene save file (fallback if no per-world file exists yet).</summary>
        static string SceneSavePath => Path.Combine(Application.persistentDataPath,
            $"camera_path_{UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}.json");
        /// <summary>Before worlds existed, the room's cameras were saved here.</summary>
        static string LegacySavePath => Path.Combine(Application.persistentDataPath, "camera_path.json");

        /// <summary>Session-only camera memory per world so switching 3DGS &lt;-&gt; Point Cloud preserves current cameras,
        /// while fresh app launches always start completely clean with zero stale cameras.</summary>
        static readonly Dictionary<string, SavedCamera[]> SessionWorldCameras = new();

        readonly List<PathCamera> cameras = new();
        PathCamera held;
        HandInput right;
        LineRenderer path;
        bool visualsVisible = true;
        const int SamplesPerSegment = 20;

        void Awake()
        {
            if (origin == null) origin = FindFirstObjectByType<XROrigin>();
            right = new HandInput(Hand.Right);
            path = new GameObject("Path").AddComponent<LineRenderer>();
            path.transform.SetParent(transform, false);
            path.useWorldSpace = true;
            path.widthMultiplier = 0.008f;
            path.sharedMaterial = lineMaterial;
            path.positionCount = 0;
        }

        void Start()
        {
            // Only restore cameras placed earlier in THIS app session for the same world
            // (e.g. switching Apartment 3DGS <-> Point Cloud); fresh app launches start clean.
            if (loadOnStart && SessionWorldCameras.TryGetValue(WorldsPanel.CurrentWorldId(), out var sessionCams)
                && sessionCams != null && sessionCams.Length > 0)
            {
                SetCameras(sessionCams);
            }
        }

        /// <summary>Keeps current cameras in memory for this session when switching representations of the same world.</summary>
        public void StashForSession()
        {
            string wid = WorldsPanel.CurrentWorldId();
            if (cameras.Count == 0) SessionWorldCameras.Remove(wid);
            else SessionWorldCameras[wid] = cameras.Select(c => new SavedCamera(c.transform.position, c.transform.rotation)).ToArray();
        }

        void OnEnable() => right?.Enable();
        void OnDisable() => right?.Disable();

        public void NewCamera()
        {
            if (held != null) return;
            held = PathCamera.Create(transform, bodyMaterial, lineMaterial, screenMaterial, font, previewSize, outlineMaterial);
            held.SetNumber(cameras.Count + 1);
            held.SetPreview(true);
            held.SetGrabbable(false);
            if (locomotion != null) locomotion.blockedHands.Add(Hand.Right);
            FollowHand(snap: true);
        }

        public void CancelHeld()
        {
            if (held == null) return;
            MiniatureCameraProxy.SafeDestroy(held.gameObject);
            held = null;
            if (locomotion != null) locomotion.blockedHands.Remove(Hand.Right);
        }

        public void Undo()
        {
            if (held != null) { CancelHeld(); return; }
            if (cameras.Count == 0) return;
            MiniatureCameraProxy.SafeDestroy(cameras[^1].gameObject);
            cameras.RemoveAt(cameras.Count - 1);
            OnCamerasChanged?.Invoke();
        }

        public void RemoveCameraAt(int index)
        {
            if (index < 0 || index >= cameras.Count) return;
            MiniatureCameraProxy.SafeDestroy(cameras[index].gameObject);
            cameras.RemoveAt(index);
            OnCamerasChanged?.Invoke();
        }

        public void Clear()
        {
            CancelHeld();
            foreach (var c in cameras) if (c != null) MiniatureCameraProxy.SafeDestroy(c.gameObject);
            cameras.Clear();
            SessionWorldCameras.Remove(WorldsPanel.CurrentWorldId());
            try { if (File.Exists(SavePath)) File.Delete(SavePath); } catch { }
            OnCamerasChanged?.Invoke();
        }

        public void RefreshPathNow() => DrawPath();

        /// <summary>Places a camera directly at a canonical 1:1 world pose (e.g. authored in Miniature Mode).</summary>
        public PathCamera AddCameraAt(Vector3 position, Quaternion rotation, bool grabbable = true)
        {
            var cam = PathCamera.Create(transform, bodyMaterial, lineMaterial, screenMaterial, font, previewSize, outlineMaterial);
            cam.transform.SetPositionAndRotation(position, PathCamera.Level(rotation));
            cam.SetNumber(cameras.Count + 1);
            cam.SetPreview(false);
            cam.SetGrabbable(grabbable && enabled);
            cam.EnablePreciseControls(transform, preciseToggleButtonPrefab, preciseSliderPrefab, bodyMaterial, screenMaterial, font);
            cam.SetVisualsVisible(visualsVisible);
            cameras.Add(cam);
            OnCamerasChanged?.Invoke();
            return cam;
        }

        /// <summary>Enables or disables grabbing on all placed 1:1 cameras without stopping path redraws.</summary>
        public void SetCamerasGrabbable(bool on)
        {
            foreach (var c in cameras)
                if (c != null) c.SetGrabbable(on && enabled);
        }

        /// <summary>
        /// Hides or shows 1:1 camera models and the 1:1 path line (e.g. while Miniature Mode is open
        /// so nearby 1:1 camera models never poke through the black diorama box).
        /// </summary>
        public void SetVisualsVisible(bool visible)
        {
            visualsVisible = visible;
            foreach (var c in cameras)
                if (c != null) c.SetVisualsVisible(visible);
            if (path != null) path.enabled = visible;
        }

        public void Save()
        {
            var data = new SavedPath
            {
                cameras = cameras.Select(c => new SavedCamera(c.transform.position, c.transform.rotation)).ToArray()
            };
            File.WriteAllText(SavePath, JsonUtility.ToJson(data, true));
            Debug.Log($"[VR Director] Saved {cameras.Count} cameras to {SavePath}");
        }

        void Load()
        {
            string file = SavePath;
            if (!File.Exists(file) && File.Exists(SceneSavePath))
                file = SceneSavePath;
            if (!File.Exists(file) && WorldsPanel.CurrentWorldId() == "Room")
                file = LegacySavePath;
            if (!File.Exists(file)) return;
            var data = JsonUtility.FromJson<SavedPath>(File.ReadAllText(file));
            SetCameras(data?.cameras);
            Debug.Log($"[VR Director] Loaded {cameras.Count} cameras from {file}");
        }

        /// <summary>Replaces the placed cameras (e.g. with a shot's keyframes, to edit it).</summary>
        public void SetCameras(IEnumerable<SavedCamera> keyframes)
        {
            CancelHeld();
            foreach (var c in cameras) if (c != null) MiniatureCameraProxy.SafeDestroy(c.gameObject);
            cameras.Clear();
            foreach (var c in keyframes ?? Array.Empty<SavedCamera>())
            {
                var cam = PathCamera.Create(transform, bodyMaterial, lineMaterial, screenMaterial, font, previewSize, outlineMaterial);
                cam.transform.SetPositionAndRotation(c.position, c.rotation);
                cam.SetNumber(cameras.Count + 1);
                cam.SetGrabbable(enabled);
                cam.EnablePreciseControls(transform, preciseToggleButtonPrefab, preciseSliderPrefab, bodyMaterial, screenMaterial, font);
                cam.SetVisualsVisible(visualsVisible);
                cameras.Add(cam);
            }
            OnCamerasChanged?.Invoke();
        }

        /// <summary>Lock or unlock all camera editing (while a shot renders).</summary>
        public void SetInteractive(bool on)
        {
            if (!on) CancelHeld();
            foreach (var c in cameras) if (c != null) c.SetInteractive(on);
            enabled = on;
        }

        void Update()
        {
            right?.Update();
            if (held != null)
            {
                FollowHand(snap: false);
                if (right != null && right.PinchStarted) Place();
            }
#if UNITY_EDITOR
            UpdateEditorPreciseShortcut();
#endif
            DrawPath();
        }

#if UNITY_EDITOR
        void UpdateEditorPreciseShortcut()
        {
            if ((right != null && right.IsTracked) || !visualsVisible || cameras.Count == 0) return;
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null || !kb.pKey.wasPressedThisFrame) return;
            if (CameraPreciseView.ActiveExpanded != null)
            {
                CameraPreciseView.ActiveExpanded.SetExpanded(false);
                return;
            }
            var head = origin != null && origin.Camera != null ? origin.Camera.transform : null;
            PathCamera best = cameras[^1];
            if (head != null)
            {
                float bestDist = float.MaxValue;
                foreach (var c in cameras)
                {
                    if (c == null || c.PreciseView == null) continue;
                    float d = Vector3.Distance(head.position, c.transform.position);
                    if (d < bestDist) { bestDist = d; best = c; }
                }
            }
            best?.PreciseView?.SetExpanded(true);
        }
#endif

        void Place()
        {
            held.SetPreview(false);
            held.SetGrabbable(true);
            held.EnablePreciseControls(transform, preciseToggleButtonPrefab, preciseSliderPrefab, bodyMaterial, screenMaterial, font);
            held.SetVisualsVisible(visualsVisible);
            cameras.Add(held);
            held = null;
            // The pinch that placed the camera already started blocked, so it will not
            // turn into a drag; free the hand for the next pinch.
            if (locomotion != null) locomotion.blockedHands.Remove(Hand.Right);
            OnCamerasChanged?.Invoke();
        }

        void FollowHand(bool snap)
        {
            if (!right.IsTracked && !snap) return;
            var space = HandInput.TrackingSpace(origin);
            Quaternion aim = space.rotation * right.AimRotation;
            Vector3 pos = space.TransformPoint(right.PinchPosition) + aim * Vector3.forward * holdDistance;
            Quaternion rot = PathCamera.Level(aim);
            var t = held.transform;
            float k = snap ? 1f : 1f - Mathf.Exp(-20f * Time.deltaTime); // light smoothing of hand jitter
            t.SetPositionAndRotation(Vector3.Lerp(t.position, pos, k), Quaternion.Slerp(t.rotation, rot, k));
        }

        // --- path -------------------------------------------------------------

        void DrawPath()
        {
            for (int i = 0; i < cameras.Count; i++) cameras[i].SetNumber(i + 1);
            var pts = cameras.Select(c => c.transform.position).ToList();
            if (held != null) pts.Add(held.transform.position); // preview where the next camera would go
            if (pts.Count < 2) { path.positionCount = 0; return; }
            int n = (pts.Count - 1) * SamplesPerSegment + 1;
            path.positionCount = n;
            for (int i = 0; i < n; i++)
                path.SetPosition(i, CatmullRom(pts, (float)i / SamplesPerSegment));
        }

        /// <summary>Uniform Catmull-Rom through the points, t in [0, count - 1].</summary>
        public static Vector3 CatmullRom(IReadOnlyList<Vector3> p, float t)
        {
            int last = p.Count - 1;
            int i = Mathf.Clamp(Mathf.FloorToInt(t), 0, last - 1);
            float u = t - i;
            Vector3 p0 = p[Mathf.Max(i - 1, 0)], p1 = p[i], p2 = p[i + 1], p3 = p[Mathf.Min(i + 2, last)];
            return 0.5f * (2 * p1 + (p2 - p0) * u + (2 * p0 - 5 * p1 + 4 * p2 - p3) * u * u
                           + (3 * p1 - p0 - 3 * p2 + p3) * u * u * u);
        }
    }
}
