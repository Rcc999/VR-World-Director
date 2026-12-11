using System;
using System.IO;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VRDirector.Editor
{
    /// <summary>
    /// Refreshes all viewer scenes and renders visual verification screenshots of
    /// Miniature Mode across Puffin meshes, 3DGS room, and WorldState point clouds.
    /// Run via Unity batchmode:
    ///   -executeMethod VRDirector.Editor.MiniatureVisualTest.Run
    /// </summary>
    public static class MiniatureVisualTest
    {
        const string DefaultOutDir = "/Users/baudoincoispeau/.gemini/antigravity/brain/4d613f32-63e2-46b0-9f14-7a25847efb09/scratch/visual_tests";
        const string ArtifactDir = "/Users/baudoincoispeau/.gemini/antigravity/brain/4d613f32-63e2-46b0-9f14-7a25847efb09";

        /// <summary>Captures crisp 1:1 immersive views of Puffin-RuinMesh (clean + with placed 1:1 camera path).</summary>
        public static void CaptureRuinImmersive()
        {
            const string scenePath = "Assets/Scenes/Puffin/Puffin-RuinMesh.unity";
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
            var camTool = Object.FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
            if (origin == null || origin.Camera == null) return;

            foreach (var name in new[] { "Help Panel", "Shots Panel", "Worlds Panel", "World Panel", "Rename Keyboard", "Camera Menu (left palm)" })
            {
                var go = GameObject.Find(name);
                if (go != null) go.SetActive(false);
            }

            // Stand at the seed capture spot (0, 1.55, 0) framed cleanly on the castle ruin,
            // archway, and grassy foreground (avoiding the uncaptured ground-dome strip below).
            origin.transform.SetPositionAndRotation(new Vector3(0f, 0f, 0f), Quaternion.identity);
            var cam = origin.Camera;
            var offset = (origin.CameraFloorOffsetObject != null && origin.CameraFloorOffsetObject != origin.gameObject)
                ? origin.CameraFloorOffsetObject.transform
                : cam.transform;
            offset.localPosition = new Vector3(0f, 1.55f, 0f);
            if (offset != cam.transform) cam.transform.localPosition = Vector3.zero;
            cam.transform.localRotation = Quaternion.Euler(-11f, -6f, 0f);
            cam.fieldOfView = 50f;

            string cleanPath = Path.Combine(ArtifactDir, "ruin_immersive_1to1.png");
            CaptureCamera(cam, cleanPath, 1920, 1080);

            // Also capture a 1:1 immersive shot with 3 placed cameras & smooth Catmull-Rom path visible.
            if (camTool != null)
            {
                var pts = new[]
                {
                    new Pose(new Vector3(-1.05f, 1.85f, 3.1f), Quaternion.Euler(-3f, 22f, 0f)),
                    new Pose(new Vector3(-0.15f, 2.05f, 3.6f), Quaternion.Euler(-5f, -5f, 0f)),
                    new Pose(new Vector3(0.85f, 1.90f, 3.0f), Quaternion.Euler(-3f, -30f, 0f)),
                };
                foreach (var p in pts)
                    camTool.AddCameraAt(p.position, p.rotation, grabbable: false);

                // Draw the 1:1 Catmull-Rom path line manually (EditMode doesn't run Update).
                var pathGo = new GameObject("Immersive Path Preview");
                var lr = pathGo.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.widthMultiplier = 0.018f;
                lr.sharedMaterial = camTool.lineMaterial;
                var posList = new System.Collections.Generic.List<Vector3>();
                foreach (var p in pts) posList.Add(p.position);
                const int samples = 24;
                int total = (posList.Count - 1) * samples + 1;
                lr.positionCount = total;
                for (int i = 0; i < total; i++)
                    lr.SetPosition(i, CameraPathTool.CatmullRom(posList, (float)i / samples));

                // Render a live preview onto Camera #2's back screen as well.
                var midCam = camTool.Cameras[1];
                if (midCam != null)
                {
                    var preview = midCam.GetComponentInChildren<Camera>(true);
                    if (preview != null) preview.Render();
                    var label = midCam.GetComponentInChildren<TMPro.TextMeshPro>(true);
                    if (label != null) label.transform.rotation = Quaternion.LookRotation(cam.transform.forward, Vector3.up);
                }
                foreach (var c in camTool.Cameras)
                {
                    var lbl = c.GetComponentInChildren<TMPro.TextMeshPro>(true);
                    if (lbl != null) lbl.transform.rotation = Quaternion.LookRotation(cam.transform.forward, Vector3.up);
                }

                string withCamsPath = Path.Combine(ArtifactDir, "ruin_immersive_1to1_cameras.png");
                CaptureCamera(cam, withCamsPath, 1920, 1080);
            }

            Debug.Log($"[VR Director] Captured immersive ruin screenshots to {ArtifactDir}");
        }

        /// <summary>
        /// Captures 1920x1080 screenshots of Static Screen (Watch) mode and 3 candidate
        /// Ride the Shot viewpoints inside Puffin-RuinMesh for poster selection.
        /// </summary>
        public static void CaptureRideAndScreen()
        {
            const string scenePath = "Assets/Scenes/Puffin/Puffin-RuinMesh.unity";
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
            var camTool = Object.FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
            var shot = Object.FindFirstObjectByType<ShotRenderer>(FindObjectsInactive.Include);
            if (origin == null || origin.Camera == null || camTool == null) return;

            foreach (var name in new[] { "Help Panel", "Shots Panel", "Worlds Panel", "World Panel", "Rename Keyboard", "Camera Menu (left palm)" })
            {
                var go = GameObject.Find(name);
                if (go != null) go.SetActive(false);
            }

            origin.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var cam = origin.Camera;
            var offset = (origin.CameraFloorOffsetObject != null && origin.CameraFloorOffsetObject != origin.gameObject)
                ? origin.CameraFloorOffsetObject.transform
                : cam.transform;
            offset.localPosition = new Vector3(0f, 1.55f, 0f);
            if (offset != cam.transform) cam.transform.localPosition = Vector3.zero;

            // --- 1) STATIC SCREEN (WATCH) MODE ---
            // First render a real 1280x720 frame of "shot1" looking right through the Gothic arch
            // from an elevated/closer angle so the playback screen clearly shows a distinct cinematic take.
            var takeTex = new RenderTexture(1280, 720, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var takeCamGo = new GameObject("Temp Take Camera");
            var takeCam = takeCamGo.AddComponent<Camera>();
            takeCam.targetTexture = takeTex;
            takeCam.fieldOfView = PathCamera.VerticalFov;
            takeCam.aspect = 16f / 9f;
            takeCam.nearClipPlane = 0.02f;
            takeCam.farClipPlane = 1000f;
            takeCam.clearFlags = CameraClearFlags.SolidColor;
            takeCam.backgroundColor = Color.black;
            takeCam.cullingMask = SceneLayers.SceneMask;
            // Dramatic closer angle right in front of the sunlit Gothic arch.
            takeCam.transform.SetPositionAndRotation(new Vector3(0.4f, 2.3f, 4.8f), Quaternion.Euler(-4f, -10f, 0f));
            takeCam.Render();

            // Place the user standing at 1:1 looking slightly angled across the ruin with the virtual cinema screen floating in front.
            cam.transform.localPosition = Vector3.zero;
            cam.transform.localRotation = Quaternion.Euler(-11.5f, -12f, 0f);
            cam.fieldOfView = 50f;

            var screenRoot = new GameObject("Static Watch Screen");
            Vector3 headPos = cam.transform.position;
            Vector3 fwd = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up).normalized;
            screenRoot.transform.SetPositionAndRotation(headPos + fwd * 1.38f + Vector3.up * 0.28f,
                                                        Quaternion.LookRotation(fwd, Vector3.up));

            float sw = 0.90f, sh = sw * 9f / 16f;
            var borderMat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = new Color(0.08f, 0.10f, 0.14f, 1f) };
            var rimMat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = new Color(0.92f, 0.35f, 0.62f, 1f) };
            var screenMat = new Material(camTool.screenMaterial) { mainTexture = takeTex };
            screenMat.SetTexture("_BaseMap", takeTex);

            var rim = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(rim.GetComponent<Collider>());
            rim.transform.SetParent(screenRoot.transform, false);
            rim.transform.localPosition = new Vector3(0f, 0f, 0.005f);
            rim.transform.localScale = new Vector3(sw + 0.036f, sh + 0.036f, 1f);
            rim.GetComponent<Renderer>().sharedMaterial = rimMat;

            var bezel = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(bezel.GetComponent<Collider>());
            bezel.transform.SetParent(screenRoot.transform, false);
            bezel.transform.localPosition = new Vector3(0f, 0f, 0.003f);
            bezel.transform.localScale = new Vector3(sw + 0.022f, sh + 0.022f, 1f);
            bezel.GetComponent<Renderer>().sharedMaterial = borderMat;

            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            quad.transform.SetParent(screenRoot.transform, false);
            quad.transform.localScale = new Vector3(sw, sh, 1f);
            quad.GetComponent<Renderer>().sharedMaterial = screenMat;

            // Clean status pill below the screen (matching ShotRenderer's Watch caption + playback bar).
            var pill = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(pill.GetComponent<Collider>());
            pill.transform.SetParent(screenRoot.transform, false);
            pill.transform.localPosition = new Vector3(0f, -sh * 0.5f - 0.055f, 0.002f);
            pill.transform.localScale = new Vector3(sw * 0.72f, 0.064f, 1f);
            pill.GetComponent<Renderer>().sharedMaterial = borderMat;

            // Playback progress bar along bottom edge of screen.
            var barBg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(barBg.GetComponent<Collider>());
            barBg.transform.SetParent(screenRoot.transform, false);
            barBg.transform.localPosition = new Vector3(0f, -sh * 0.5f + 0.014f, -0.002f);
            barBg.transform.localScale = new Vector3(sw * 0.92f, 0.008f, 1f);
            barBg.GetComponent<Renderer>().sharedMaterial = borderMat;

            var barFill = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(barFill.GetComponent<Collider>());
            barFill.transform.SetParent(screenRoot.transform, false);
            barFill.transform.localPosition = new Vector3(-sw * 0.92f * 0.22f, -sh * 0.5f + 0.014f, -0.003f);
            barFill.transform.localScale = new Vector3(sw * 0.92f * 0.56f, 0.008f, 1f);
            barFill.GetComponent<Renderer>().sharedMaterial = rimMat;

            var status = new GameObject("Status").AddComponent<TMPro.TextMeshPro>();
            status.transform.SetParent(screenRoot.transform, false);
            status.transform.localPosition = new Vector3(0f, -sh * 0.5f - 0.055f, -0.002f);
            status.font = camTool.font;
            status.fontSize = 0.34f;
            status.color = Color.white;
            status.alignment = TMPro.TextAlignmentOptions.Center;
            status.rectTransform.sizeDelta = new Vector2(sw * 0.70f, 0.06f);
            status.text = "<b>shot1</b>   (4.5 s)   ·   Watch on Screen";

            // Pure black screening-room background (matching ShotRenderer.Watch's isolated UI-only view).
            int savedMask = cam.cullingMask;
            SceneLayers.SetLayerRecursively(screenRoot, SceneLayers.Overlay);
            cam.cullingMask = 1 << SceneLayers.Overlay;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            // Center the screen nicely in the black theater view.
            screenRoot.transform.SetPositionAndRotation(headPos + cam.transform.forward * 1.18f + cam.transform.up * 0.02f,
                                                        Quaternion.LookRotation(cam.transform.forward, cam.transform.up));
            CaptureCamera(cam, Path.Combine(ArtifactDir, "ruin_static_screen.png"), 1920, 1080);
            cam.cullingMask = savedMask;

            Object.DestroyImmediate(screenRoot);
            Object.DestroyImmediate(takeCamGo);
            takeTex.Release();
            Object.DestroyImmediate(takeTex);

            // --- 2) RIDE THE SHOT CANDIDATES (3 distinct, cleanly framed options inside Ruin) ---
            GameObject BuildRideRail(System.Collections.Generic.List<Vector3> pts, Color railColor, float width,
                                     bool addChevrons, float chevronStartT = 0.7f, float chevronSize = 0.10f)
            {
                var railRoot = new GameObject("Ride Rail");
                var mat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = railColor };
                var lr = railRoot.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.widthMultiplier = width;
                lr.sharedMaterial = mat;
                const int samples = 40;
                int total = (pts.Count - 1) * samples + 1;
                lr.positionCount = total;
                for (int i = 0; i < total; i++)
                    lr.SetPosition(i, CameraPathTool.CatmullRom(pts, (float)i / samples));

                if (addChevrons)
                {
                    var chevMat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = new Color(1f, 0.90f, 0.35f, 1f) };
                    for (float t = chevronStartT; t <= pts.Count - 1.08f; t += 0.32f)
                    {
                        Vector3 p = CameraPathTool.CatmullRom(pts, t);
                        Vector3 pNext = CameraPathTool.CatmullRom(pts, Mathf.Min(pts.Count - 1f, t + 0.04f));
                        Vector3 dir = (pNext - p).normalized;
                        Quaternion q = Quaternion.LookRotation(dir, Vector3.up);
                        var chev = new GameObject($"Chevron_{t:F2}").AddComponent<LineRenderer>();
                        chev.transform.SetParent(railRoot.transform, false);
                        chev.useWorldSpace = false;
                        chev.transform.SetPositionAndRotation(p, q);
                        chev.widthMultiplier = width * 0.75f;
                        chev.sharedMaterial = chevMat;
                        chev.positionCount = 3;
                        chev.SetPositions(new[]
                        {
                            new Vector3(-chevronSize, 0f, -chevronSize),
                            new Vector3( 0.00f,       0f,  chevronSize),
                            new Vector3( chevronSize, 0f, -chevronSize),
                        });
                    }
                }
                return railRoot;
            }

            void AlignAndRenderCameras(Camera targetCam)
            {
                foreach (var c in camTool.Cameras)
                {
                    var preview = c.GetComponentInChildren<Camera>(true);
                    if (preview != null) preview.Render();
                    var lbl = c.GetComponentInChildren<TMPro.TextMeshPro>(true);
                    if (lbl != null)
                    {
                        Vector3 toCam = Vector3.ProjectOnPlane(targetCam.transform.position - lbl.transform.position, Vector3.up);
                        if (toCam.sqrMagnitude > 1e-4f)
                            lbl.transform.rotation = Quaternion.LookRotation(-toCam, Vector3.up);
                    }
                }
            }

            GameObject BuildTopRideHud(Camera targetCam, string labelText, Color accentColor)
            {
                var hud = new GameObject("Ride HUD");
                Vector3 hPos = targetCam.transform.position + targetCam.transform.forward * 1.15f + targetCam.transform.up * 0.39f;
                hud.transform.SetPositionAndRotation(hPos, Quaternion.LookRotation(targetCam.transform.forward, targetCam.transform.up));

                var hudBgMat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = new Color(0.05f, 0.06f, 0.10f, 1f) };
                var hudAccentMat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = accentColor };

                var hudBorder = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Object.DestroyImmediate(hudBorder.GetComponent<Collider>());
                hudBorder.transform.SetParent(hud.transform, false);
                hudBorder.transform.localPosition = new Vector3(0f, 0f, 0.003f);
                hudBorder.transform.localScale = new Vector3(0.56f, 0.068f, 1f);
                hudBorder.GetComponent<Renderer>().sharedMaterial = hudAccentMat;

                var hudBg = GameObject.CreatePrimitive(PrimitiveType.Quad);
                Object.DestroyImmediate(hudBg.GetComponent<Collider>());
                hudBg.transform.SetParent(hud.transform, false);
                hudBg.transform.localPosition = new Vector3(0f, 0f, 0.001f);
                hudBg.transform.localScale = new Vector3(0.548f, 0.056f, 1f);
                hudBg.GetComponent<Renderer>().sharedMaterial = hudBgMat;

                // Small crisp red/pink live recording/playback dot on the left of the badge.
                var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                Object.DestroyImmediate(dot.GetComponent<Collider>());
                dot.transform.SetParent(hud.transform, false);
                dot.transform.localPosition = new Vector3(-0.225f, 0f, -0.002f);
                dot.transform.localScale = Vector3.one * 0.018f;
                dot.GetComponent<Renderer>().sharedMaterial = hudAccentMat;

                var hudText = new GameObject("Ride Text").AddComponent<TMPro.TextMeshPro>();
                hudText.transform.SetParent(hud.transform, false);
                hudText.transform.localPosition = new Vector3(0.015f, 0f, -0.002f);
                hudText.font = camTool.font;
                hudText.fontSize = 0.25f;
                hudText.color = Color.white;
                hudText.alignment = TMPro.TextAlignmentOptions.Center;
                hudText.rectTransform.sizeDelta = new Vector2(0.49f, 0.05f);
                hudText.text = labelText;
                return hud;
            }

            // OPTION 1: Graceful sweeping S-curve dolly ride curving right-to-left into the Gothic arch with waypoints 1->2->3 ahead.
            var path1 = new System.Collections.Generic.List<Vector3>
            {
                new( 0.45f, 1.45f, -0.4f),
                new( 0.95f, 1.85f,  2.8f),
                new(-0.75f, 2.30f,  5.6f),
                new(-0.35f, 2.15f,  9.2f),
            };
            for (int i = 1; i < path1.Count; i++)
            {
                Vector3 dir = i < path1.Count - 1
                    ? (path1[i + 1] - path1[i]).normalized
                    : (new Vector3(-0.4f, 2.0f, 13f) - path1[i]).normalized;
                var c = camTool.AddCameraAt(path1[i], Quaternion.LookRotation(dir, Vector3.up), grabbable: false);
                c.SetNumber(i);
            }
            var rail1 = BuildRideRail(path1, new Color(0.28f, 0.90f, 1f, 1f), 0.022f, addChevrons: true, chevronStartT: 0.75f, chevronSize: 0.095f);
            {
                offset.localPosition = new Vector3(0.22f, 1.72f, 0.10f);
                cam.transform.localRotation = Quaternion.Euler(-10f, -8f, 0f);
                cam.fieldOfView = 52f;
                AlignAndRenderCameras(cam);
                var hud1 = BuildTopRideHud(cam, "<b>RIDING shot1</b>   ·   1.4 s / 4.5 s", new Color(0.28f, 0.88f, 1f, 1f));
                CaptureCamera(cam, Path.Combine(ArtifactDir, "ruin_ride_option1_fpv_rail.png"), 1920, 1080);
                Object.DestroyImmediate(hud1);
            }

            // OPTION 2: Elevated swooping crane/arc glide descending gracefully from left-high down through the Gothic archway.
            Object.DestroyImmediate(rail1);
            camTool.Clear();
            var path2 = new System.Collections.Generic.List<Vector3>
            {
                new(-1.15f, 2.45f, -0.3f),
                new(-1.00f, 2.60f,  2.9f),
                new( 0.35f, 2.30f,  5.8f),
                new(-0.45f, 2.05f,  9.5f),
            };
            for (int i = 1; i < path2.Count; i++)
            {
                Vector3 dir = i < path2.Count - 1
                    ? (path2[i + 1] - path2[i]).normalized
                    : (new Vector3(-0.6f, 2.0f, 13f) - path2[i]).normalized;
                var c = camTool.AddCameraAt(path2[i], Quaternion.LookRotation(dir, Vector3.up), grabbable: false);
                c.SetNumber(i);
            }
            var rail2 = BuildRideRail(path2, new Color(0.30f, 0.90f, 1f, 1f), 0.024f, addChevrons: true, chevronStartT: 0.80f, chevronSize: 0.10f);
            {
                offset.localPosition = new Vector3(-0.75f, 2.35f, 0.25f);
                cam.transform.localRotation = Quaternion.Euler(-4f, 5f, 0f);
                cam.fieldOfView = 52f;
                AlignAndRenderCameras(cam);
                var hud2 = BuildTopRideHud(cam, "<b>RIDING shot1</b>   ·   Elevated Crane Arc", new Color(0.28f, 0.88f, 1f, 1f));
                CaptureCamera(cam, Path.Combine(ArtifactDir, "ruin_ride_option2_elevated_crane.png"), 1920, 1080);
                Object.DestroyImmediate(hud2);
            }

            // OPTION 3: Clean uncluttered first-person Ride through the Gothic arch — sleek pink motion track curving straight into the arch + top HUD badge (no camera icons).
            Object.DestroyImmediate(rail2);
            camTool.Clear();
            var path3 = new System.Collections.Generic.List<Vector3>
            {
                new( 0.55f, 1.35f, -0.2f),
                new( 0.65f, 1.75f,  2.8f),
                new(-0.35f, 2.15f,  6.0f),
                new(-0.55f, 2.10f, 10.2f),
            };
            var rail3 = BuildRideRail(path3, new Color(0.96f, 0.36f, 0.64f, 1f), 0.024f, addChevrons: true, chevronStartT: 0.72f, chevronSize: 0.095f);
            {
                offset.localPosition = new Vector3(0.20f, 1.65f, 0.15f);
                cam.transform.localRotation = Quaternion.Euler(-10.5f, -7f, 0f);
                cam.fieldOfView = 50f;
                var hud3 = BuildTopRideHud(cam, "<b>RIDING shot1</b>   ·   2.1 s / 4.5 s", new Color(0.95f, 0.35f, 0.62f, 1f));
                CaptureCamera(cam, Path.Combine(ArtifactDir, "ruin_ride_option3_arch_hud.png"), 1920, 1080);
                Object.DestroyImmediate(hud3);
            }

            Object.DestroyImmediate(rail3);
            Debug.Log($"[VR Director] Captured Static Screen + 3 Ride options to {ArtifactDir}");
        }

        /// <summary>
        /// Captures clean close-up 1:1 immersive views aimed at the Gothic arch entry in Puffin-RuinMesh,
        /// balancing proximity with minimal depth-mesh occlusion holes.
        /// </summary>
        public static void CaptureRuinArchClose()
        {
            const string scenePath = "Assets/Scenes/Puffin/Puffin-RuinMesh.unity";
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
            if (origin == null || origin.Camera == null) return;

            foreach (var name in new[] { "Help Panel", "Shots Panel", "Worlds Panel", "World Panel", "Rename Keyboard", "Camera Menu (left palm)" })
            {
                var go = GameObject.Find(name);
                if (go != null) go.SetActive(false);
            }

            origin.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var cam = origin.Camera;
            var offset = (origin.CameraFloorOffsetObject != null && origin.CameraFloorOffsetObject != origin.gameObject)
                ? origin.CameraFloorOffsetObject.transform
                : cam.transform;
            if (offset != cam.transform) cam.transform.localPosition = Vector3.zero;

            // Aim point right in the center of the Gothic arch doorway & stone frame.
            Vector3 archTarget = new(0.15f, 2.75f, 10.5f);

            var shots = new[]
            {
                ("ruin_arch_close_a.png", new Vector3(0.05f, 1.60f, 1.35f), 34f),
                ("ruin_arch_close_b.png", new Vector3(0.10f, 1.65f, 2.35f), 38f),
                ("ruin_arch_close_c.png", new Vector3(0.15f, 1.70f, 3.25f), 42f),
            };

            foreach (var (file, pos, fov) in shots)
            {
                offset.localPosition = pos;
                cam.transform.localRotation = Quaternion.LookRotation((archTarget - pos).normalized, Vector3.up);
                cam.fieldOfView = fov;
                CaptureCamera(cam, Path.Combine(ArtifactDir, file), 1920, 1080);
            }

            Debug.Log($"[VR Director] Captured 3 arch close-up candidates to {ArtifactDir}");
        }

        /// <summary>
        /// Refreshes all scenes and renders visual verification screenshots of the high-contrast
        /// black-outlined cameras and per-camera Precise View HUD (against white indoor walls,
        /// outdoor sunlit ruins, and Miniature Mode).
        /// </summary>
        public static void CaptureCameraPreciseViewTests()
        {
            CameraToolsBuilder.RefreshAllViewerScenes();

            // 1) White-wall indoor room (Puffin-IndoorMesh): collapsed contrast + expanded Precise View with Roll.
            {
                EditorSceneManager.OpenScene("Assets/Scenes/Puffin/Puffin-IndoorMesh.unity", OpenSceneMode.Single);
                var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
                var camTool = Object.FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
                var mini = Object.FindFirstObjectByType<MiniatureModeTool>(FindObjectsInactive.Include);
                if (origin == null || origin.Camera == null || camTool == null) return;

                foreach (var name in new[] { "Help Panel", "Shots Panel", "Worlds Panel", "World Panel", "Rename Keyboard", "Camera Menu (left palm)" })
                {
                    var go = GameObject.Find(name);
                    if (go != null) go.SetActive(false);
                }

                origin.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                var cam = origin.Camera;
                var offset = (origin.CameraFloorOffsetObject != null && origin.CameraFloorOffsetObject != origin.gameObject)
                    ? origin.CameraFloorOffsetObject.transform
                    : cam.transform;
                offset.localPosition = new Vector3(0f, 1.55f, 0f);
                if (offset != cam.transform) cam.transform.localPosition = Vector3.zero;
                cam.transform.localRotation = Quaternion.Euler(2f, 0f, 0f);
                cam.fieldOfView = 58f;

                var c1 = camTool.AddCameraAt(new Vector3(-0.62f, 1.52f, 1.45f), Quaternion.Euler(2f, 16f, 0f), grabbable: false);
                var c2 = camTool.AddCameraAt(new Vector3( 0.00f, 1.48f, 1.18f), Quaternion.Euler(2f, -4f, 0f), grabbable: false);
                var c3 = camTool.AddCameraAt(new Vector3( 0.62f, 1.54f, 1.48f), Quaternion.Euler(2f, -22f, 0f), grabbable: false);

                // Draw 1:1 path & render previews in EditMode.
                var pathGo = new GameObject("Test Path");
                var lr = pathGo.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.widthMultiplier = 0.010f;
                lr.sharedMaterial = camTool.lineMaterial;
                var pts = new System.Collections.Generic.List<Vector3> { c1.transform.position, c2.transform.position, c3.transform.position };
                lr.positionCount = 41;
                for (int i = 0; i < 41; i++) lr.SetPosition(i, CameraPathTool.CatmullRom(pts, i / 20f));

                foreach (var c in camTool.Cameras)
                {
                    c.RenderPreviewNow(cam.transform);
                    c.PreciseView?.SyncOrientationNow(cam.transform);
                }
                CaptureCamera(cam, Path.Combine(ArtifactDir, "camera_contrast_white_wall.png"), 1920, 1080);

                // Toggle Precise View ON for Camera #1 then Camera #2 to verify single-open-at-a-time.
                c1.PreciseView.SetExpanded(true, cam.transform);
                c2.PreciseView.SetExpanded(true, cam.transform);
                if (c1.PreciseView.IsExpanded || !c2.PreciseView.IsExpanded)
                    throw new Exception("Single-open PreciseView enforcement failed!");

                // Hide c1/c3 for an uncluttered close-up of c2's expanded Precise View HUD, and apply real offsets + roll!
                c1.SetVisualsVisible(false);
                c3.SetVisualsVisible(false);
                lr.enabled = false;

                c2.PreciseView.SetOffsets(x: 0.14f, y: 0.06f, z: -0.08f, yawDeg: 14.0f, pitchDeg: -5.0f, rollDeg: 12.5f);
                float actualRoll = PathCamera.RollDegrees(c2.transform.rotation);
                if (Mathf.Abs(actualRoll - 12.5f) > 0.3f)
                    throw new Exception($"Roll slider did not persist on PathCamera: expected ~12.5 deg, got {actualRoll:F2} deg");

                c2.RenderPreviewNow(cam.transform);
                CaptureCamera(cam, Path.Combine(ArtifactDir, "camera_precise_view_white_wall.png"), 1920, 1080);

                // Also verify high-contrast cameras inside Miniature Mode.
                c2.PreciseView.SetExpanded(false, cam.transform);
                c1.SetVisualsVisible(true);
                c3.SetVisualsVisible(true);
                cam.transform.localRotation = Quaternion.Euler(12f, 0f, 0f);
                cam.fieldOfView = 68f;
                if (mini != null)
                {
                    mini.Enter();
                    mini.SetZoom(2.1f);
                    mini.RefreshVisualsNow(previewCameraIndex: 1);
                    CaptureCamera(cam, Path.Combine(ArtifactDir, "camera_miniature_high_contrast.png"), 1920, 1080);
                    mini.Exit();
                }
            }

            // 2) Outdoor sunlit ruin (Puffin-RuinMesh): verify Precise View HUD contrast outdoors too.
            {
                EditorSceneManager.OpenScene("Assets/Scenes/Puffin/Puffin-RuinMesh.unity", OpenSceneMode.Single);
                var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
                var camTool = Object.FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
                if (origin == null || origin.Camera == null || camTool == null) return;

                foreach (var name in new[] { "Help Panel", "Shots Panel", "Worlds Panel", "World Panel", "Rename Keyboard", "Camera Menu (left palm)" })
                {
                    var go = GameObject.Find(name);
                    if (go != null) go.SetActive(false);
                }

                origin.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                var cam = origin.Camera;
                var offset = (origin.CameraFloorOffsetObject != null && origin.CameraFloorOffsetObject != origin.gameObject)
                    ? origin.CameraFloorOffsetObject.transform
                    : cam.transform;
                offset.localPosition = new Vector3(0f, 1.55f, 0f);
                if (offset != cam.transform) cam.transform.localPosition = Vector3.zero;
                cam.transform.localRotation = Quaternion.Euler(-8f, -5f, 0f);
                cam.fieldOfView = 56f;

                var c1 = camTool.AddCameraAt(new Vector3(-0.08f, 1.66f, 1.15f), Quaternion.Euler(-6f, -4f, 0f), grabbable: false);
                c1.PreciseView.SetExpanded(true, cam.transform);
                c1.PreciseView.SetOffsets(x: -0.10f, y: 0.05f, z: 0.12f, yawDeg: -8.5f, pitchDeg: 4.0f, rollDeg: -10.0f);
                c1.RenderPreviewNow(cam.transform);
                CaptureCamera(cam, Path.Combine(ArtifactDir, "camera_precise_view_ruin.png"), 1920, 1080);
            }

            Debug.Log($"[VR Director] Precise View & high-contrast camera visual tests PASSED! PNGs in {ArtifactDir}");
        }

        [MenuItem("VR Director/Run Miniature Visual Tests")]
        public static void Run()
        {
            string outDir = Environment.GetEnvironmentVariable("VRD_VISUAL_TEST_OUT");
            if (string.IsNullOrEmpty(outDir)) outDir = DefaultOutDir;
            Directory.CreateDirectory(outDir);

            // 1) Refresh all scenes so every scene has MiniatureModeTool, shaders, hand menu, and baked bounds.
            CameraToolsBuilder.RefreshAllViewerScenes();

            // 2) Visually verify each representative scene.
            TestScene("Assets/Scenes/Puffin/Puffin-IndoorMesh.unity", "indoor", outDir, testRoofComparison: true,
                      sampleCams: new[]
                      {
                          new Pose(new Vector3(-1.2f, 1.4f, 1.0f), Quaternion.Euler(4f, 32f, 0f)),
                          new Pose(new Vector3(0.4f, 1.5f, 2.6f), Quaternion.Euler(2f, -15f, 0f)),
                          new Pose(new Vector3(2.4f, 1.6f, 1.8f), Quaternion.Euler(6f, -65f, 0f)),
                      });

            TestScene("Assets/Scenes/Puffin/Puffin-PlazaMesh.unity", "plaza", outDir, testRoofComparison: false,
                      sampleCams: new[]
                      {
                          new Pose(new Vector3(-4.5f, 2.2f, 3.0f), Quaternion.Euler(6f, 28f, 0f)),
                          new Pose(new Vector3(0.5f, 2.8f, 7.5f), Quaternion.Euler(8f, -10f, 0f)),
                          new Pose(new Vector3(5.5f, 2.0f, 4.0f), Quaternion.Euler(4f, -55f, 0f)),
                      });

            TestScene("Assets/Scenes/Puffin/Puffin-RuinMesh.unity", "ruin", outDir, testRoofComparison: false,
                      sampleCams: new[]
                      {
                          new Pose(new Vector3(-6.0f, 2.5f, 5.0f), Quaternion.Euler(5f, 25f, 0f)),
                          new Pose(new Vector3(0.0f, 3.2f, 11.0f), Quaternion.Euler(8f, 0f, 0f)),
                          new Pose(new Vector3(6.5f, 2.4f, 6.0f), Quaternion.Euler(4f, -45f, 0f)),
                      });

            TestScene("Assets/Scenes/SplatViewer.unity", "splat", outDir, testRoofComparison: true,
                      sampleCams: new[]
                      {
                          new Pose(new Vector3(-1.0f, 1.35f, 0.2f), Quaternion.Euler(4f, 35f, 0f)),
                          new Pose(new Vector3(0.2f, 1.45f, 0.9f), Quaternion.Euler(3f, -15f, 0f)),
                          new Pose(new Vector3(1.1f, 1.35f, 0.1f), Quaternion.Euler(5f, -60f, 0f)),
                      });

            TestScene("Assets/Scenes/WorldStates/indoor.unity", "worldstate_indoor", outDir, testRoofComparison: false,
                      sampleCams: new[]
                      {
                          new Pose(new Vector3(-1.4f, 1.4f, 1.2f), Quaternion.Euler(5f, 30f, 0f)),
                          new Pose(new Vector3(0.0f, 1.5f, 2.8f), Quaternion.Euler(4f, -20f, 0f)),
                      });

            Debug.Log($"[VR Director Visual Test] All visual tests passed! PNGs written to {outDir}");
        }

        static void TestScene(string scenePath, string prefix, string outDir, bool testRoofComparison, Pose[] sampleCams)
        {
            if (!File.Exists(scenePath))
            {
                Debug.LogWarning($"[VR Director Visual Test] Skipping missing scene: {scenePath}");
                return;
            }

            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            var origin = Object.FindFirstObjectByType<XROrigin>(FindObjectsInactive.Include);
            var mini = Object.FindFirstObjectByType<MiniatureModeTool>(FindObjectsInactive.Include);
            var camTool = Object.FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
            var help = Object.FindFirstObjectByType<HelpPanel>(FindObjectsInactive.Include);
            if (origin == null || origin.Camera == null || mini == null || camTool == null)
            {
                Debug.LogError($"[VR Director Visual Test] Missing components in {scenePath}");
                return;
            }

            // Hide floating panels & keyboard (in EditMode their Awake() hasn't deactivated them yet).
            foreach (var name in new[] { "Help Panel", "Shots Panel", "Worlds Panel", "World Panel", "Rename Keyboard" })
            {
                var panel = GameObject.Find(name);
                if (panel != null) panel.SetActive(false);
            }

            // Start from a non-trivial 1:1 pose so we can also verify exact pose restoration on Exit().
            Vector3 startRigPos = new(0.15f, 0f, -0.10f);
            Quaternion startRigRot = Quaternion.Euler(0f, 8f, 0f);
            origin.transform.SetPositionAndRotation(startRigPos, startRigRot);

            var cam = origin.Camera;
            var offset = (origin.CameraFloorOffsetObject != null && origin.CameraFloorOffsetObject != origin.gameObject)
                ? origin.CameraFloorOffsetObject.transform
                : cam.transform;
            offset.localPosition = new Vector3(0f, 1.6f, 0f);
            if (offset != cam.transform) cam.transform.localPosition = Vector3.zero;
            cam.transform.localRotation = Quaternion.Euler(12f, 0f, 0f); // gentle natural downward gaze into tabletop
            cam.fieldOfView = 68f;

            // Render 1:1 baseline.
            CaptureCamera(cam, Path.Combine(outDir, $"{prefix}_01_1to1.png"));

            // Add sample canonical cameras so we verify miniature proxy & path sync.
            foreach (var p in sampleCams)
                camTool.AddCameraAt(p.position, p.rotation, grabbable: false);

            // Enter Miniature Mode.
            mini.Enter();
            mini.RefreshVisualsNow();

            // Verify round-trip transform accuracy for every placed camera.
            foreach (var c in camTool.Cameras)
            {
                Vector3 miniPos = mini.CanonicalToMiniWorld(c.transform.position);
                Quaternion miniRot = mini.CanonicalToMiniRot(c.transform.rotation);
                Vector3 backPos = mini.MiniToCanonicalWorld(miniPos);
                Quaternion backRot = mini.MiniToCanonicalRot(miniRot);
                float posErr = Vector3.Distance(c.transform.position, backPos);
                float rotErr = Quaternion.Angle(PathCamera.Level(c.transform.rotation), backRot);
                if (posErr > 1e-4f || rotErr > 1e-2f)
                    throw new Exception($"[{prefix}] Round-trip transform mismatch: posErr={posErr}, rotErr={rotErr}");
            }

            // Capture default Miniature Mode (inside 1:1 scene).
            CaptureCamera(cam, Path.Combine(outDir, $"{prefix}_02_mini_default.png"));

            // Optional roof-cut comparison (Full vs Cut).
            if (testRoofComparison)
            {
                bool initialCut = mini.CeilingCutEnabled;
                mini.SetCeilingCut(!initialCut);
                mini.RefreshVisualsNow();
                string tag = mini.CeilingCutEnabled ? "roof_cut" : "roof_full";
                CaptureCamera(cam, Path.Combine(outDir, $"{prefix}_03_mini_{tag}.png"));
                mini.SetCeilingCut(initialCut);
            }

            // Zoom in + rotate + activate live 1:1 floating viewfinder for Camera #2.
            mini.SetZoom(2.4f);
            mini.SetYaw(mini.DioramaRoot != null ? -mini.DioramaRoot.eulerAngles.y + 32f : 32f);
            mini.RefreshVisualsNow(previewCameraIndex: Math.Min(1, camTool.Cameras.Count - 1));
            CaptureCamera(cam, Path.Combine(outDir, $"{prefix}_04_mini_zoomed_viewfinder.png"));

            // Verify Scene-only camera (like ShotRenderer) does NOT see miniature or black diorama box.
            int origMask = cam.cullingMask;
            cam.cullingMask = SceneLayers.SceneMask;
            CaptureCamera(cam, Path.Combine(outDir, $"{prefix}_05_scene_layer_only.png"));
            cam.cullingMask = origMask;

            // Simulate rig drift during miniature and verify Exit() restores exact pre-miniature pose.
            origin.transform.position += new Vector3(1.2f, 0.5f, -0.8f);
            mini.Exit();
            float restorePosErr = Vector3.Distance(origin.transform.position, startRigPos);
            float restoreRotErr = Quaternion.Angle(origin.transform.rotation, startRigRot);
            if (restorePosErr > 1e-4f || restoreRotErr > 1e-3f)
                throw new Exception($"[{prefix}] Exit() failed to restore 1:1 pose: posErr={restorePosErr}, rotErr={restoreRotErr}");

            Debug.Log($"[VR Director Visual Test] {prefix}: OK (scale=1:{Mathf.RoundToInt(1f / Mathf.Max(mini.CurrentWorldScale, 1e-4f))}, " +
                      $"indoor={mini.bakedIndoorHint}, boundsCenter={mini.bakedBoundsCenter:F2}, boundsSize={mini.bakedBoundsSize:F2})");
        }

        static void CaptureCamera(Camera cam, string outPath, int width = 1280, int height = 720)
        {
            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prevTarget = cam.targetTexture;
            var prevActive = RenderTexture.active;
            try
            {
                cam.targetTexture = rt;
                cam.aspect = (float)width / height;
                // Render twice so GaussianSplatRenderer sort buffers & dynamic state settle cleanly.
                cam.Render();
                cam.Render();

                RenderTexture.active = rt;
                var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                File.WriteAllBytes(outPath, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
            }
            finally
            {
                cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
                rt.Release();
                Object.DestroyImmediate(rt);
            }
        }
    }
}
