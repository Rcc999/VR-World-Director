using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GaussianSplatting.Runtime;
using MixedReality.Toolkit.UX;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace VRDirector
{
    /// <summary>
    /// Step 3 with the 3DGS scene: renders the shot along the camera path.
    ///
    /// <see cref="Generate"/> flies a hidden camera through the placed cameras
    /// (Catmull-Rom positions, slerped rotations, constant Slow / Medium / Fast speed),
    /// renders frames into a texture ring and saves them as a new shot (JPEG frames +
    /// shot.json, see <see cref="ShotLibrary"/>). A floating screen shows the progress
    /// (a loading screen); then you are back in the scene with your cameras.
    /// A shot can be watched on a screen (<see cref="Watch"/>, its saved frames) or
    /// ridden (<see cref="Ride"/>: your head follows its path).
    /// server/shots/pull_shot.sh copies the latest shot to the Mac and makes an MP4.
    /// </summary>
    public class ShotRenderer : MonoBehaviour
    {
        public CameraPathTool tool;
        public XROrigin origin;
        public VRLocomotion locomotion;
        public VRJumpTool jumpTool;
        public MiniatureModeTool miniatureTool;
        [Tooltip("Hand menu root, hidden while a shot renders.")]
        public GameObject menu;
        public Material screenMaterial;
        public TMP_FontAsset font;

        [Tooltip("Shot resolution (16:9 to match the camera models' view cones).")]
        public Vector2Int resolution = new(1920, 1080);
        public int fps = 30;
        [Range(50, 100)]
        [Tooltip("JPEG quality for saved shot frames (95 is visually near-lossless while ~10x faster than PNG).")]
        public int jpgQuality = 95;
        [Tooltip("Seconds before a floating warning notice (e.g. 'Place at least 2 cameras first') auto-hides.")]
        public float noticeDuration = 4f;

        const int RtRingSize = 3;
        const int MaxInFlightWrites = 4;
        const long MaxRenderMsPerTick = 6;

        public enum Speed { Slow, Medium, Fast }

        [Tooltip("Slow / Medium / Fast = 0.25 / 0.5 / 1 m/s along the path (turns: 22 / 45 / 90 deg/s).")]
        public Speed speed = Speed.Medium;

        float MetersPerSecond => speed switch { Speed.Slow => 0.25f, Speed.Fast => 1f, _ => 0.5f };
        float DegreesPerSecond => MetersPerSecond * 90f; // a camera that only rotates still gets time

        public void CycleSpeed() => speed = (Speed)(((int)speed + 1) % 3);

        public bool IsBusy => rendering;
        public bool IsWatching => watch != null;
        public bool IsRiding => ride != null;

        Camera shotCam;
        RenderTexture rt;
        GameObject screen;
        Renderer screenRenderer;
        Texture2D playTex;
        TextMeshPro status;
        GameObject notice;
        TextMeshPro noticeText;
        bool rendering;
        List<Pose> frames;
        Coroutine ride, watch, noticeRoutine;

        void Awake()
        {
            if (resolution == new Vector2Int(1280, 720))
                resolution = new Vector2Int(1920, 1080);
            if (origin == null) origin = FindFirstObjectByType<XROrigin>();
            rt = new RenderTexture(resolution.x, resolution.y, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                { name = "Shot" };
            var camGo = new GameObject("Shot Camera");
            camGo.transform.SetParent(transform, false);
            shotCam = camGo.AddComponent<Camera>();
            shotCam.stereoTargetEye = StereoTargetEyeMask.None;
            shotCam.targetTexture = rt;
            shotCam.fieldOfView = PathCamera.VerticalFov;
            shotCam.aspect = (float)resolution.x / resolution.y;
            shotCam.nearClipPlane = 0.02f;
            shotCam.farClipPlane = 1000f; // Puffin worlds reach ~150 m (sky shell)
            shotCam.clearFlags = CameraClearFlags.SolidColor;
            shotCam.backgroundColor = Color.black;
            shotCam.cullingMask = SceneLayers.SceneMask; // the room only: no hands, menus, cameras
            shotCam.enabled = false;
            playTex = new Texture2D(resolution.x, resolution.y, TextureFormat.RGBA32, false) { name = "Shot Playback" };
            BuildScreen();
            BuildNotice();
            if (tool != null) tool.OnCamerasChanged += DismissNotice;
        }

        public void Generate()
        {
            if (rendering) return;
            DismissNotice();
            if (miniatureTool != null && miniatureTool.IsActive) miniatureTool.Exit();
            frames = SampleFrames(tool.Cameras.Select(c => new Pose(c.transform.position, c.transform.rotation)).ToList());
            if (frames == null)
            {
                Stop();
                ShowNotice("Place at least 2 cameras first");
                return;
            }
            Stop();
            StartCoroutine(Render());
        }

        /// <summary>Plays a shot's saved frames on a screen in front of you.</summary>
        public void Watch(ShotLibrary.Shot shot)
        {
            if (rendering || shot == null) return;
            DismissNotice();
            Stop();
            if (!shot.HasFrames) { ShowNotice($"{shot.data.name} has no frames"); return; }
            watch = StartCoroutine(WatchFrames(shot));
        }

        /// <summary>Rides a shot: your head follows its path.</summary>
        public void Ride(ShotLibrary.Shot shot)
        {
            if (rendering || shot == null || shot.FrameCount < 2) return;
            DismissNotice();
            if (miniatureTool != null && miniatureTool.IsActive) miniatureTool.Exit();
            Stop();
            ride = StartCoroutine(RidePath(shot.data));
        }

        /// <summary>Stops watching or riding and dismisses any warning notice.</summary>
        public void Stop()
        {
            DismissNotice();
            if (watch != null) { StopCoroutine(watch); watch = null; Isolate(false, 0, hideMenu: false); }
            if (ride != null) { StopCoroutine(ride); EndRide(); }
            if (!rendering && screen != null) screen.SetActive(false);
        }

        /// <summary>Hides the floating warning banner (e.g. "Place at least 2 cameras first").</summary>
        public void DismissNotice()
        {
            if (noticeRoutine != null) { StopCoroutine(noticeRoutine); noticeRoutine = null; }
            if (notice != null) notice.SetActive(false);
        }

        IEnumerator Render()
        {
            rendering = true;
            RenderTexture[] ring = null;
            int pendingReadbacks = 0;
            GaussianSplatRenderer[] splats = null;
            (int sortPasses, float quadExtent, float cullThresh, bool shLod, bool highPrecRt, int shOrder, bool adaptiveSort)[] savedSplats = null;
            try
            {
                Isolate(true, 0);
                var shot = ShotLibrary.Create(NewShotData());
                string dir = shot.dir;

                // While the headset is isolated to UI-only, shotCam has the full GPU to itself:
                // temporarily boost 3DGS quality for cinema-grade shots (restored cleanly in finally).
                splats = FindObjectsByType<GaussianSplatRenderer>(FindObjectsSortMode.None);
                savedSplats = splats.Select(s => (s.m_SortPasses, s.m_QuadExtent, s.m_ContributionCullThreshold,
                                                  s.m_SHLodEnabled, s.m_HighPrecisionRT, s.m_SHOrder, s.m_AdaptiveSort)).ToArray();
                foreach (var s in splats)
                {
                    s.m_SortPasses = Mathf.Max(s.m_SortPasses, 3); // 24-bit smooth depth sort
                    s.m_QuadExtent = 3.0f;                         // full 3-sigma Gaussian falloff
                    s.m_ContributionCullThreshold = 0.002f;        // zero detail popping in video
                    s.m_SHLodEnabled = false;                      // full SH shading at all distances
                    s.m_HighPrecisionRT = true;                    // FP16 accumulation (no banding)
                    s.m_SHOrder = 3;                               // full view-dependent SH reflections/color
                    s.m_AdaptiveSort = false;                      // sort cleanly on every single video frame
                }

                // Small RT ring so AsyncGPUReadback never races with the next shotCam.Render().
                ring = new RenderTexture[RtRingSize];
                ring[0] = rt;
                for (int r = 1; r < ring.Length; r++)
                {
                    ring[r] = new RenderTexture(resolution.x, resolution.y, 24,
                                                RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                        { name = $"Shot_{r}" };
                }
                var slotBusy = new bool[ring.Length];

                screenRenderer.material.mainTexture = rt;
                screen.SetActive(false); // reopen cleanly in front of where you are looking
                ShowScreen($"Rendering 0/{frames.Count}");
                yield return null; // let the isolated screen appear before rendering starts

                int total = frames.Count;
                int w = resolution.x, h = resolution.y;
                int quality = Mathf.Clamp(jpgQuality, 50, 100);
                int inFlightWrites = 0;
                int savedCount = 0;
                int failedCount = 0;
                int slot = 0;
                var frameWatch = new Stopwatch();

                for (int i = 0; i < total; )
                {
                    frameWatch.Restart();
                    while (i < total)
                    {
                        if (slotBusy[slot]
                            || Volatile.Read(ref pendingReadbacks) >= ring.Length
                            || Volatile.Read(ref inFlightWrites) >= MaxInFlightWrites)
                            break;

                        var frameRt = ring[slot];
                        int capturedSlot = slot;
                        string path = Path.Combine(dir, $"frame_{i:D4}.jpg");

                        shotCam.targetTexture = frameRt;
                        shotCam.transform.SetPositionAndRotation(frames[i].position, frames[i].rotation);
                        shotCam.Render();
                        screenRenderer.material.mainTexture = frameRt;

                        slotBusy[capturedSlot] = true;
                        Interlocked.Increment(ref pendingReadbacks);
                        bool requested = false;
                        try
                        {
                            AsyncGPUReadback.Request(frameRt, 0, TextureFormat.RGBA32, req =>
                            {
                                try
                                {
                                    if (!req.hasError)
                                    {
                                        byte[] raw = req.GetData<byte>().ToArray();
                                        Interlocked.Increment(ref inFlightWrites);
                                        Task.Run(() =>
                                        {
                                            try
                                            {
                                                byte[] encoded = ImageConversion.EncodeArrayToJPG(
                                                    raw, GraphicsFormat.R8G8B8A8_SRGB, (uint)w, (uint)h, 0, quality);
                                                File.WriteAllBytes(path, encoded);
                                                Interlocked.Increment(ref savedCount);
                                            }
                                            catch (Exception e)
                                            {
                                                Interlocked.Increment(ref failedCount);
                                                Debug.LogError($"[VR Director] Failed saving {path}: {e.Message}");
                                            }
                                            finally
                                            {
                                                Interlocked.Decrement(ref inFlightWrites);
                                            }
                                        });
                                    }
                                    else
                                    {
                                        Interlocked.Increment(ref failedCount);
                                        Debug.LogWarning($"[VR Director] GPU readback error for {path}");
                                    }
                                }
                                catch (Exception e)
                                {
                                    Interlocked.Increment(ref failedCount);
                                    Debug.LogError($"[VR Director] Readback callback failed for {path}: {e.Message}");
                                }
                                finally
                                {
                                    slotBusy[capturedSlot] = false;
                                    Interlocked.Decrement(ref pendingReadbacks);
                                }
                            });
                            requested = true;
                        }
                        finally
                        {
                            if (!requested)
                            {
                                slotBusy[capturedSlot] = false;
                                Interlocked.Decrement(ref pendingReadbacks);
                            }
                        }

                        i++;
                        slot = (slot + 1) % ring.Length;
                        SetStatus($"Rendering {i}/{total}");

                        // Keep VR head tracking smooth while letting fast scenes batch multiple frames per tick.
                        if (frameWatch.ElapsedMilliseconds >= MaxRenderMsPerTick)
                            break;
                    }
                    yield return null;
                }

                // Drain the small bounded tail of in-flight readbacks & JPEG writes.
                while (Volatile.Read(ref pendingReadbacks) > 0 || Volatile.Read(ref inFlightWrites) > 0)
                {
                    int done = Volatile.Read(ref savedCount) + Volatile.Read(ref failedCount);
                    SetStatus($"Saving {done}/{total}");
                    yield return null;
                }

                Debug.Log($"[VR Director] {shot.data.name} saved: {savedCount}/{total} frames in {dir}" +
                          (failedCount > 0 ? $" ({failedCount} failed)" : ""));
            }
            finally
            {
                if (Volatile.Read(ref pendingReadbacks) > 0)
                    AsyncGPUReadback.WaitAllRequests();
                if (shotCam != null)
                {
                    shotCam.enabled = false;
                    shotCam.targetTexture = rt;
                }
                if (screenRenderer != null && screenRenderer.material != null)
                    screenRenderer.material.mainTexture = rt;
                if (ring != null)
                {
                    for (int r = 1; r < ring.Length; r++)
                    {
                        if (ring[r] != null)
                        {
                            ring[r].Release();
                            Destroy(ring[r]);
                        }
                    }
                }
                if (splats != null && savedSplats != null)
                {
                    for (int s = 0; s < splats.Length; s++)
                    {
                        if (splats[s] == null) continue;
                        (splats[s].m_SortPasses, splats[s].m_QuadExtent, splats[s].m_ContributionCullThreshold,
                         splats[s].m_SHLodEnabled, splats[s].m_HighPrecisionRT,
                         splats[s].m_SHOrder, splats[s].m_AdaptiveSort) = savedSplats[s];
                    }
                }
                Isolate(false, 0);
                rendering = false;
                if (screen != null) screen.SetActive(false);
                // The dark room was only a loading screen: back to the start of the scene, with
                // your cameras. Watch or ride the result from the Shots panel.
                if (locomotion != null) locomotion.ResetToSpawn();
            }
        }

        int headsetMask;
        bool isolated;
        bool menuHidden;

        /// <summary>
        /// Isolates the headset view while rendering, watching, or riding:
        /// - Rendering: pure black void with only the progress screen (extraLayers = 0, hideMenu = true).
        /// - Watching: pure black screening-room void with the video screen and menu to stop (extraLayers = 0, hideMenu = false).
        /// - Riding: 1:1 room + menu to stop (extraLayers = Scene, hideMenu = false).
        /// </summary>
        void Isolate(bool on, int extraLayers, bool hideMenu = true)
        {
            var head = origin != null ? origin.Camera : null;
            if (on)
            {
                if (!isolated && head != null)
                    headsetMask = head.cullingMask;
                isolated = true;
                if (head != null && SceneLayers.Overlay >= 0)
                    head.cullingMask = (1 << SceneLayers.Overlay) | extraLayers;
                if (menu != null && hideMenu)
                {
                    menu.SetActive(false);
                    menuHidden = true;
                }
            }
            else
            {
                if (isolated && head != null)
                    head.cullingMask = headsetMask;
                isolated = false;
                if (menu != null && (hideMenu || menuHidden))
                {
                    menu.SetActive(true);
                    menuHidden = false;
                }
            }
            if (tool != null) tool.SetInteractive(!on);
            if (jumpTool != null) jumpTool.SetInteractive(!on);
            if (miniatureTool != null) miniatureTool.SetInteractive(!on);
            if (locomotion != null) locomotion.enabled = !on;
        }

        void OnDisable()
        {
            if (rendering || watch != null || ride != null || noticeRoutine != null || isolated)
            {
                StopAllCoroutines();
                watch = null;
                ride = null;
                noticeRoutine = null;
                rendering = false;
                if (shotCam != null) shotCam.enabled = false;
                if (isolated) Isolate(false, 0);
                if (screen != null) screen.SetActive(false);
                if (notice != null) notice.SetActive(false);
            }
        }

        void OnDestroy()
        {
            if (tool != null) tool.OnCamerasChanged -= DismissNotice;
            if (rt != null) { rt.Release(); Destroy(rt); rt = null; }
            if (playTex != null) { Destroy(playTex); playTex = null; }
        }

        /// <summary>
        /// Moves the XR rig so your head follows the shot's path (its frame poses) at the
        /// shot's fps: position exactly (height included), heading from the path's
        /// left/right turns added to your own. Pitch stays with your head, for comfort.
        /// Only the room and the menu are visible; at the end you are back at the start.
        /// </summary>
        IEnumerator RidePath(ShotLibrary.ShotData data)
        {
            var f = data.frames;
            float rate = data.fps > 0 ? data.fps : fps;
            Isolate(true, SceneLayers.SceneMask, hideMenu: false);

            origin.MatchOriginUpCameraForward(Vector3.up, Heading(f[0].rotation));
            origin.MoveCameraToWorldLocation(f[0].position);
            float lastYaw = Yaw(f[0].rotation), t0 = Time.time;
            while (true)
            {
                float x = (Time.time - t0) * rate;
                int i = Mathf.FloorToInt(x);
                if (i >= f.Length - 1) break;
                float u = x - i;
                float yaw = Yaw(Quaternion.Slerp(f[i].rotation, f[i + 1].rotation, u));
                origin.RotateAroundCameraUsingOriginUp(Mathf.DeltaAngle(lastYaw, yaw));
                lastYaw = yaw;
                origin.MoveCameraToWorldLocation(Vector3.Lerp(f[i].position, f[i + 1].position, u));
                yield return null;
            }
            EndRide();
        }

        /// <summary>
        /// Plays a saved shot's frames (.jpg or legacy .png) on the screen in a loop, at the shot's fps.
        /// Frames are read from disk in the background one ahead; if decoding falls
        /// behind, frames are skipped so the duration stays right.
        /// </summary>
        IEnumerator WatchFrames(ShotLibrary.Shot shot)
        {
            var files = ShotLibrary.FrameFiles(shot.dir);
            if (files.Length == 0)
            {
                watch = null;
                ShowNotice($"{shot.data.name} has no frames");
                yield break;
            }
            float rate = shot.data.fps > 0 ? shot.data.fps : fps;
            Isolate(true, 0, hideMenu: false);
            screenRenderer.material.mainTexture = playTex;
            screen.SetActive(false); // reopen in front of you
            ShowScreen($"{shot.data.name}  ({files.Length / rate:F1} s)");
            while (true)
            {
                float t0 = Time.time;
                int i = 0;
                var load = Task.Run(() => File.ReadAllBytes(files[0]));
                while (true)
                {
                    while (!load.IsCompleted) yield return null;
                    if (load.Status == TaskStatus.RanToCompletion) playTex.LoadImage(load.Result, false);
                    i = Mathf.Max(i + 1, Mathf.FloorToInt((Time.time - t0) * rate) + 1);
                    if (i >= files.Length) break;
                    string next = files[i];
                    load = Task.Run(() => File.ReadAllBytes(next));
                    while (Time.time - t0 < i / rate) yield return null;
                }
                yield return new WaitForSeconds(0.5f);
            }
        }

        void EndRide()
        {
            Isolate(false, SceneLayers.SceneMask, hideMenu: false);
            if (locomotion != null) locomotion.ResetToSpawn();
            ride = null;
        }

        static Vector3 Heading(Quaternion q) => Vector3.ProjectOnPlane(q * Vector3.forward, Vector3.up);

        static float Yaw(Quaternion q)
        {
            Vector3 h = Heading(q);
            return Mathf.Atan2(h.x, h.z) * Mathf.Rad2Deg;
        }

        // --- path sampling ----------------------------------------------------

        /// <summary>
        /// Frames along the path: per segment, duration = max(length / speed,
        /// turn / maxTurnSpeed, 0.5 s); positions by arc length on the Catmull-Rom
        /// curve, rotation slerped over the segment. Null if fewer than 2 cameras.
        /// </summary>
        List<Pose> SampleFrames(List<Pose> keys)
        {
            if (keys.Count < 2) return null;
            var pts = keys.Select(k => k.position).ToList();
            var result = new List<Pose>();
            const int dense = 64;
            for (int s = 0; s < keys.Count - 1; s++)
            {
                var cum = new float[dense + 1];
                Vector3 prev = pts[s];
                for (int j = 1; j <= dense; j++)
                {
                    Vector3 p = CameraPathTool.CatmullRom(pts, s + (float)j / dense);
                    cum[j] = cum[j - 1] + Vector3.Distance(prev, p);
                    prev = p;
                }
                float length = cum[dense];
                float turn = Quaternion.Angle(keys[s].rotation, keys[s + 1].rotation);
                float seconds = Mathf.Max(length / MetersPerSecond, turn / DegreesPerSecond, 0.5f);
                int n = Mathf.Max(1, Mathf.RoundToInt(seconds * fps));
                bool hasRoll = Mathf.Abs(PathCamera.RollDegrees(keys[s].rotation)) > 0.25f
                            || Mathf.Abs(PathCamera.RollDegrees(keys[s + 1].rotation)) > 0.25f;
                for (int k = 0; k < n; k++)
                {
                    float u = ArcLengthToU(cum, length * k / n);
                    Quaternion q = Quaternion.Slerp(keys[s].rotation, keys[s + 1].rotation, u);
                    result.Add(new Pose(CameraPathTool.CatmullRom(pts, s + u),
                                        hasRoll ? q : PathCamera.Level(q)));
                }
            }
            result.Add(keys[^1]);
            return result;
        }

        static float ArcLengthToU(float[] cum, float target)
        {
            int dense = cum.Length - 1;
            for (int j = 1; j <= dense; j++)
                if (cum[j] >= target)
                {
                    float a = cum[j - 1], b = cum[j];
                    return (j - 1 + (b > a ? (target - a) / (b - a) : 0)) / dense;
                }
            return 1f;
        }

        ShotLibrary.ShotData NewShotData() => new()
        {
            speed = speed.ToString(), fps = fps, width = resolution.x, height = resolution.y,
            verticalFovDeg = PathCamera.VerticalFov,
            keyframes = tool.Cameras.Select(c => new CameraPathTool.SavedCamera(c.transform.position, c.transform.rotation)).ToArray(),
            frames = frames.Select(f => new CameraPathTool.SavedCamera(f.position, f.rotation)).ToArray(),
        };

        // --- screen -----------------------------------------------------------

        void BuildScreen()
        {
            screen = GameObject.CreatePrimitive(PrimitiveType.Quad);
            screen.name = "Shot Screen";
            screen.transform.SetParent(transform, false);
            screen.transform.localScale = new Vector3(0.8f, 0.8f * resolution.y / resolution.x, 1);
            screenRenderer = screen.GetComponent<Renderer>();
            screenRenderer.material = new Material(screenMaterial) { mainTexture = rt };
            Destroy(screen.GetComponent<Collider>());
            if (SceneLayers.Overlay >= 0) screen.layer = SceneLayers.Overlay;

            status = new GameObject("Status").AddComponent<TextMeshPro>();
            status.transform.SetParent(screen.transform, false);
            status.transform.localPosition = new Vector3(0, -0.6f, 0);
            status.transform.localScale = new Vector3(1 / 0.8f, 1 / (0.8f * resolution.y / resolution.x), 1);
            status.font = font;
            status.fontSize = 0.4f;
            status.alignment = TextAlignmentOptions.Center;
            status.rectTransform.sizeDelta = new Vector2(0.8f, 0.12f);
            status.gameObject.layer = screen.layer;
            screen.SetActive(false);
        }

        void ShowScreen(string text = null)
        {
            if (!screen.activeSelf && origin != null && origin.Camera != null)
            {
                // 1.4 m in front of the head, level, facing you.
                var head = origin.Camera.transform;
                Vector3 fwd = FlatForward(head);
                screen.transform.SetPositionAndRotation(head.position + fwd * 1.4f, Quaternion.LookRotation(fwd, Vector3.up));
                screen.SetActive(true);
            }
            if (text != null) status.text = text;
        }

        void SetStatus(string text) => ShowScreen(text);

        // --- dismissible floating notice --------------------------------------

        void BuildNotice()
        {
            notice = new GameObject("Shot Notice");
            notice.transform.SetParent(transform, false);

            const float w = 0.44f, h = 0.145f;
            VRMenuTheme.CreateCard(notice.transform, "Background", new Vector3(0f, 0f, 0.005f),
                new Vector2(w, h), VRMenuTheme.PanelFill, VRMenuTheme.NoticeBorder,
                radius: 0.014f, borderWidth: 0.0022f);

            noticeText = new GameObject("Message").AddComponent<TextMeshPro>();
            noticeText.transform.SetParent(notice.transform, false);
            noticeText.transform.localPosition = new Vector3(0f, 0.028f, -0.002f);
            noticeText.font = font;
            noticeText.fontSize = 0.22f;
            noticeText.fontStyle = FontStyles.Bold;
            noticeText.color = Color.white;
            noticeText.alignment = TextAlignmentOptions.Center;
            noticeText.rectTransform.sizeDelta = new Vector2(w - 0.04f, 0.060f);

            var buttonPrefab = tool != null ? tool.preciseToggleButtonPrefab : null;
            if (buttonPrefab != null)
            {
                var btnGo = Instantiate(buttonPrefab, notice.transform);
                btnGo.name = "Close Notice Button";
                btnGo.transform.localPosition = new Vector3(0f, -0.036f, -0.004f);
                btnGo.transform.localRotation = Quaternion.identity;
                var btn = btnGo.GetComponent<PressableButton>();
                if (btn != null)
                {
                    VRMenuTheme.StyleButton(btn, new Vector2(0.130f, 0.034f),
                        VRMenuTheme.ButtonStyle.Neutral, font, fontSize: 0.088f)?.SetLabel("Close");
                    btn.OnClicked.AddListener(DismissNotice);
                }
            }

            if (SceneLayers.Overlay >= 0) SceneLayers.SetLayerRecursively(notice, SceneLayers.Overlay);
            notice.SetActive(false);
        }

        void ShowNotice(string text)
        {
            if (notice == null) return;
            DismissNotice();
            if (origin != null && origin.Camera != null)
            {
                // Arm's reach in front of you so the Close button is easy to poke directly.
                var head = origin.Camera.transform;
                Vector3 fwd = FlatForward(head);
                notice.transform.SetPositionAndRotation(
                    head.position + fwd * 0.62f - 0.08f * Vector3.up,
                    Quaternion.LookRotation(fwd, Vector3.up));
            }
            noticeText.text = text;
            notice.SetActive(true);
            if (noticeDuration > 0f)
                noticeRoutine = StartCoroutine(AutoDismissNotice(noticeDuration));
        }

        IEnumerator AutoDismissNotice(float seconds)
        {
            yield return new WaitForSeconds(seconds);
            noticeRoutine = null;
            if (notice != null) notice.SetActive(false);
        }

        static Vector3 FlatForward(Transform head)
        {
            Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(head.up, Vector3.up).normalized;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            return fwd;
        }
    }
}
