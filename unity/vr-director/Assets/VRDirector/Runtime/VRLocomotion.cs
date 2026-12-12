using System.Collections.Generic;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace VRDirector
{
    /// <summary>
    /// Hands-only locomotion for Samsung Galaxy XR using Split 1–3 multi-finger chord
    /// separation via MRTK3's articulated <c>HandsAggregator</c>, so 1–2 (Thumb + Index)
    /// is 100% reserved for cameras &amp; UI and never accidentally drags the scene:
    ///
    /// - Left 1–3 (Thumb + Middle): Hold to aim a glowing parabolic Teleport Arc onto the floor;
    ///   release to blink there (ignored when left palm faces you for the menu; also available
    ///   via the Move tab's Teleport button).
    /// - Right 1–3 (Thumb + Middle): Hold and pull for smooth short-range horizontal drag.
    /// - Artificial two-hand turning is removed — turn naturally in wireless VR.
    ///
    /// Optional controllers, if present: left stick walks, B / Y resets to spawn.
    /// </summary>
    [RequireComponent(typeof(XROrigin))]
    public class VRLocomotion : MonoBehaviour
    {
        [Header("Parabolic Teleport (Left 1-3 Middle Pinch)")]
        [Tooltip("Initial launch speed of the teleport parabola (m/s).")]
        public float teleportLaunchSpeed = 7.8f;
        [Tooltip("Downward gravity shaping the teleport arc (m/s^2).")]
        public float teleportGravity = 9.8f;
        [Tooltip("Maximum horizontal teleport distance (m).")]
        public float maxTeleportDistance = 16f;
        [Tooltip("Minimum horizontal distance so tiny downward aims don't blink in place (m).")]
        public float minTeleportDistance = 0.45f;

        [Header("Fine Smooth Drag (Right 1-3 Middle Pinch)")]
        [Tooltip("World meters moved per meter of hand motion while Right 1-3 dragging.")]
        public float dragGain = 1.35f;
        [Tooltip("Hand motion (m) that turns a fresh Right 1-3 pinch into a drag.")]
        public float dragStartDistance = 0.025f;

        [Header("Controllers (optional)")]
        public float stickSpeed = 1.2f;

        /// <summary>Hands another tool is using (e.g. holding a camera); they do not move the rig.</summary>
        public readonly HashSet<Hand> blockedHands = new();

        /// <summary>Ground height (world y) of the XR rig at scene start.</summary>
        public float SpawnY => spawn.position.y;

        /// <summary>True while aiming a teleport via either 1-3 pinch or the Move tab button.</summary>
        public bool IsTeleportAiming => teleportHand >= 0 || menuTeleportAim;

        enum DragMode { None, Undecided, Drag }

        class HandState
        {
            public HandInput input;
            public List<XRBaseInteractor> interactors;
            public DragMode dragMode;
            public Vector3 startPos, lastPos; // tracking space
        }

        const int ArcSamples = 28;
        const float MenuConfirmGrace = 0.25f;

        static readonly Color ValidColor = new(0.20f, 0.88f, 0.62f, 0.95f);
        static readonly Color InvalidColor = new(0.85f, 0.34f, 0.38f, 0.70f);

        XROrigin origin;
        Pose spawn;
        readonly HandState[] hands = { new(), new() };
        InputAction move, reset;

        // Teleport state & visuals
        int teleportHand = -1; // 0 = Left, 1 = Right, -1 = none (gesture-driven)
        bool menuTeleportAim;
        float menuAimStartedAt;
        bool teleportValid;
        bool hasSmoothedTarget;
        Vector3 smoothedTarget;
        readonly Vector3[] arcPoints = new Vector3[ArcSamples];

        GameObject teleportRoot;
        LineRenderer arcLine;
        Transform reticleRoot;
        Renderer ringRenderer, innerRenderer;
        TextMeshPro distanceLabel;
        Material arcMat, ringMat, innerMat;
        Mesh ringMesh, discMesh;

        void Awake()
        {
            origin = GetComponent<XROrigin>();
            spawn = new Pose(transform.position, transform.rotation);
            for (int h = 0; h < 2; h++)
            {
                hands[h].input = new HandInput((Hand)h);
                hands[h].interactors = HandInput.InteractorsOf(origin, (Hand)h);
            }

            move = new InputAction("Move", InputActionType.Value, "<XRController>{LeftHand}/{Primary2DAxis}");
            reset = new InputAction("Reset", InputActionType.Button);
            reset.AddBinding("<XRController>{RightHand}/{SecondaryButton}");
            reset.AddBinding("<XRController>{LeftHand}/{SecondaryButton}");

            BuildTeleportVisuals();
            SetTeleportVisualsActive(false);
        }

        void Start()
        {
#if UNITY_6000_0_OR_NEWER && !UNITY_EDITOR
            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (var d in displays)
            {
                if (!d.running) continue;
                d.foveatedRenderingFlags = XRDisplaySubsystem.FoveatedRenderingFlags.GazeAllowed;
                d.foveatedRenderingLevel = 0.7f;
            }
#endif
        }

        void OnEnable()
        {
            foreach (var h in hands) h.input.Enable();
            move.Enable();
            reset.Enable();
        }

        void OnDisable()
        {
            CancelTeleportAim();
            foreach (var h in hands)
            {
                h.dragMode = DragMode.None;
                h.input.Disable();
            }
            move.Disable();
            reset.Disable();
        }

        void OnDestroy()
        {
            if (arcMat != null) Destroy(arcMat);
            if (ringMat != null) Destroy(ringMat);
            if (innerMat != null) Destroy(innerMat);
            if (ringMesh != null) Destroy(ringMesh);
            if (discMesh != null) Destroy(discMesh);
            if (teleportRoot != null) Destroy(teleportRoot);
        }

        public void ResetToSpawn()
        {
            CancelTeleportAim();
            transform.SetPositionAndRotation(spawn.position, spawn.rotation);
        }

        /// <summary>Toggles right-hand menu-driven Teleport aiming mode (Move tab fallback).</summary>
        public void ToggleTeleportAim()
        {
            if (menuTeleportAim) CancelTeleportAim();
            else BeginMenuTeleportAim();
        }

        public void BeginMenuTeleportAim()
        {
            if (!enabled) return;
            teleportHand = -1;
            menuTeleportAim = true;
            menuAimStartedAt = Time.time;
            hasSmoothedTarget = false;
            teleportValid = false;
            SetTeleportVisualsActive(true);
        }

        public void CancelTeleportAim()
        {
            teleportHand = -1;
            menuTeleportAim = false;
            teleportValid = false;
            hasSmoothedTarget = false;
            SetTeleportVisualsActive(false);
        }

        void Update()
        {
            for (int h = 0; h < 2; h++)
                hands[h].input.Update();

            UpdateTeleport();
            UpdateRightHandSmoothDrag();
            Controllers();
        }

        // --- Parabolic Teleport (Left 1-3 Middle Pinch + Move tab fallback) ---

        void UpdateTeleport()
        {
            // 1. Menu-button Teleport mode (aim with right hand, confirm with 1-2 pinch or 1-3 release).
            if (menuTeleportAim)
            {
                var right = hands[(int)Hand.Right];
                if (blockedHands.Contains(Hand.Right))
                {
                    CancelTeleportAim();
                    return;
                }
                UpdateTeleportArc(right.input);
                bool confirm12 = Time.time - menuAimStartedAt >= MenuConfirmGrace
                              && right.input.PinchStarted
                              && !HandInput.IsBusy(right.interactors);
                if (confirm12 || right.input.MiddlePinchEnded)
                {
                    if (teleportValid) ExecuteTeleport(smoothedTarget);
                    CancelTeleportAim();
                }
                return;
            }

            // 2. Gesture-driven Left 1-3 (Thumb + Middle) hold -> aim -> release to blink.
            int leftIdx = (int)Hand.Left;
            if (teleportHand < 0)
            {
                if (CanStartGesture(Hand.Left, hands[leftIdx]) && hands[leftIdx].input.MiddlePinchStarted)
                {
                    teleportHand = leftIdx;
                    hasSmoothedTarget = false;
                    teleportValid = false;
                    hands[leftIdx].dragMode = DragMode.None;
                    SetTeleportVisualsActive(true);
                }
            }

            if (teleportHand >= 0)
            {
                var state = hands[teleportHand];
                if (blockedHands.Contains((Hand)teleportHand) || !state.input.IsTracked)
                {
                    CancelTeleportAim();
                    return;
                }

                UpdateTeleportArc(state.input);

                if (!state.input.IsMiddlePinching)
                {
                    if (teleportValid) ExecuteTeleport(smoothedTarget);
                    CancelTeleportAim();
                }
            }
        }

        bool CanStartGesture(Hand hand, HandState state)
        {
            if (blockedHands.Contains(hand)) return false;
            if (!state.input.IsTracked) return false;
            if (HandInput.IsBusy(state.interactors)) return false;
            // Don't start left-hand locomotion while holding the left palm toward your face for the menu.
            if (hand == Hand.Left && !state.input.PalmFacingAway) return false;
            return true;
        }

        void UpdateTeleportArc(HandInput hand)
        {
            var space = HandInput.TrackingSpace(origin);
            Vector3 start = space.TransformPoint(hand.AimPosition);
            Vector3 dir = (space.rotation * hand.AimRotation) * Vector3.forward;
            UpdateTeleportArcFromRay(start, dir);
        }

        /// <summary>Updates the parabolic arc and ground landing ring from a world-space ray (also used by visual tests).</summary>
        public void UpdateTeleportArcFromRay(Vector3 start, Vector3 dir)
        {
            if (teleportRoot != null && !teleportRoot.activeSelf) SetTeleportVisualsActive(true);
            if (dir.sqrMagnitude < 1e-4f) dir = Vector3.forward;
            dir.Normalize();

            // Gently elevate slightly downward hand rays and cap upward aim so the arc feels natural.
            Vector3 vel = dir * teleportLaunchSpeed;
            float floorY = SpawnY;
            float dt = 0.085f;

            Vector3 prev = start;
            arcPoints[0] = start;
            int count = 1;
            bool hitFound = false;
            Vector3 rawHit = start;

            for (int i = 1; i < ArcSamples; i++)
            {
                float t = i * dt;
                Vector3 next = start + vel * t + 0.5f * Vector3.down * teleportGravity * (t * t);
                Vector3 seg = next - prev;
                float segLen = seg.magnitude;

                if (segLen > 1e-4f && Physics.Raycast(prev, seg / segLen, out RaycastHit hit, segLen, SceneLayers.SceneMask))
                {
                    if (hit.normal.y > 0.65f)
                    {
                        rawHit = hit.point;
                        arcPoints[i] = rawHit;
                        count = i + 1;
                        hitFound = true;
                        break;
                    }
                    // Hit a wall/obstacle: stop the arc cleanly as invalid.
                    arcPoints[i] = hit.point;
                    count = i + 1;
                    break;
                }

                // Analytic intersection with the calibrated floor plane (works for 3DGS & point clouds).
                if (prev.y >= floorY && next.y < floorY)
                {
                    float frac = (prev.y - floorY) / Mathf.Max(prev.y - next.y, 1e-4f);
                    rawHit = Vector3.Lerp(prev, next, frac);
                    rawHit.y = floorY;
                    arcPoints[i] = rawHit;
                    count = i + 1;
                    hitFound = true;
                    break;
                }

                arcPoints[i] = next;
                count = i + 1;
                prev = next;
            }

            Vector3 headPos = origin.Camera != null ? origin.Camera.transform.position : transform.position;
            float horizDist = hitFound
                ? Vector3.Distance(new Vector3(headPos.x, 0f, headPos.z), new Vector3(rawHit.x, 0f, rawHit.z))
                : 0f;

            teleportValid = hitFound && horizDist >= minTeleportDistance && horizDist <= maxTeleportDistance;

            if (teleportValid)
            {
                float k = hasSmoothedTarget ? 1f - Mathf.Exp(-18f * Time.deltaTime) : 1f;
                smoothedTarget = Vector3.Lerp(smoothedTarget, rawHit, k);
                hasSmoothedTarget = true;
                arcPoints[count - 1] = smoothedTarget;
            }

            // Update line & ground landing ring visuals.
            if (arcLine != null)
            {
                arcLine.positionCount = count;
                for (int i = 0; i < count; i++) arcLine.SetPosition(i, arcPoints[i]);
                Color c = teleportValid ? ValidColor : InvalidColor;
                if (arcMat != null) { arcMat.color = c; arcMat.SetColor("_BaseColor", c); }
            }

            if (reticleRoot != null)
            {
                reticleRoot.gameObject.SetActive(teleportValid);
                if (teleportValid)
                {
                    reticleRoot.position = smoothedTarget + Vector3.up * 0.012f;
                    if (distanceLabel != null && origin.Camera != null)
                    {
                        distanceLabel.text = $"{horizDist:F1} m";
                        Vector3 toHead = Vector3.ProjectOnPlane(origin.Camera.transform.position - reticleRoot.position, Vector3.up);
                        if (toHead.sqrMagnitude > 1e-4f)
                            distanceLabel.transform.rotation = Quaternion.LookRotation(-toHead.normalized, Vector3.up);
                    }
                }
            }
        }

        void ExecuteTeleport(Vector3 targetGround)
        {
            Vector3 headHoriz = origin.Camera != null
                ? Vector3.ProjectOnPlane(origin.Camera.transform.position - transform.position, Vector3.up)
                : Vector3.zero;
            transform.position = new Vector3(targetGround.x - headHoriz.x, targetGround.y, targetGround.z - headHoriz.z);
        }

        // --- Smooth Short-Range Drag (Right 1-3 Middle Pinch) -----------------

        void UpdateRightHandSmoothDrag()
        {
            var s = hands[(int)Hand.Right];
            if (IsTeleportAiming || blockedHands.Contains(Hand.Right))
            {
                s.dragMode = DragMode.None;
                return;
            }

            if (s.input.MiddlePinchStarted && CanStartGesture(Hand.Right, s))
            {
                s.dragMode = DragMode.Undecided;
                s.startPos = s.lastPos = s.input.PinchPosition;
            }
            else if (!s.input.IsMiddlePinching)
            {
                s.dragMode = DragMode.None;
                return;
            }

            Vector3 p = s.input.PinchPosition;
            if (s.dragMode == DragMode.Undecided && Vector3.Distance(p, s.startPos) > dragStartDistance)
            {
                s.dragMode = DragMode.Drag;
                s.lastPos = s.startPos;
            }
            if (s.dragMode == DragMode.Drag)
            {
                Vector3 d = HandInput.TrackingSpace(origin).TransformVector(p - s.lastPos);
                transform.position -= Vector3.ProjectOnPlane(d, transform.up) * dragGain;
                s.lastPos = p;
            }
        }

        // --- Optional XR Controllers ------------------------------------------

        void Controllers()
        {
            var head = origin.Camera != null ? origin.Camera.transform : transform;
            Vector3 forward = Vector3.ProjectOnPlane(head.forward, transform.up).normalized;
            Vector3 right = Vector3.Cross(transform.up, forward);
            Vector2 stick = move.ReadValue<Vector2>();
            if (stick.sqrMagnitude > 0.01f)
                transform.position += (forward * stick.y + right * stick.x) * (stickSpeed * Time.deltaTime);

            if (reset.WasPressedThisFrame()) ResetToSpawn();
        }

        // --- Procedural Teleport Arc & Ground Ring Visuals --------------------

        void BuildTeleportVisuals()
        {
            var unlit = Shader.Find("Universal Render Pipeline/Unlit");
            arcMat = new Material(unlit);
            VRJumpTool.ConfigureTranslucentUrp(arcMat, ValidColor);

            ringMat = new Material(unlit);
            VRJumpTool.ConfigureTranslucentUrp(ringMat, ValidColor);

            innerMat = new Material(unlit);
            VRJumpTool.ConfigureTranslucentUrp(innerMat, new Color(0.20f, 0.88f, 0.62f, 0.34f));

            teleportRoot = new GameObject("Teleport Visuals");
            teleportRoot.transform.SetParent(transform.parent, false);

            var arcGo = new GameObject("Teleport Arc");
            arcGo.transform.SetParent(teleportRoot.transform, false);
            arcLine = arcGo.AddComponent<LineRenderer>();
            arcLine.useWorldSpace = true;
            arcLine.startWidth = 0.011f;
            arcLine.endWidth = 0.006f;
            arcLine.numCapVertices = 4;
            arcLine.shadowCastingMode = ShadowCastingMode.Off;
            arcLine.receiveShadows = false;
            arcLine.sharedMaterial = arcMat;
            arcLine.positionCount = 0;

            reticleRoot = new GameObject("Teleport Ring").transform;
            reticleRoot.SetParent(teleportRoot.transform, false);

            ringMesh = CreateRingMesh(innerRadius: 0.19f, outerRadius: 0.27f, segments: 40);
            var outerGo = new GameObject("Outer Ring");
            outerGo.transform.SetParent(reticleRoot, false);
            outerGo.AddComponent<MeshFilter>().sharedMesh = ringMesh;
            ringRenderer = outerGo.AddComponent<MeshRenderer>();
            ringRenderer.sharedMaterial = ringMat;
            ringRenderer.shadowCastingMode = ShadowCastingMode.Off;
            ringRenderer.receiveShadows = false;

            discMesh = CreateRingMesh(innerRadius: 0f, outerRadius: 0.19f, segments: 32);
            var innerGo = new GameObject("Inner Disc");
            innerGo.transform.SetParent(reticleRoot, false);
            innerGo.AddComponent<MeshFilter>().sharedMesh = discMesh;
            innerRenderer = innerGo.AddComponent<MeshRenderer>();
            innerRenderer.sharedMaterial = innerMat;
            innerRenderer.shadowCastingMode = ShadowCastingMode.Off;
            innerRenderer.receiveShadows = false;

            distanceLabel = new GameObject("Distance Label").AddComponent<TextMeshPro>();
            distanceLabel.transform.SetParent(reticleRoot, false);
            distanceLabel.transform.localPosition = new Vector3(0f, 0.22f, 0f);
            var camTool = FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
            if (camTool != null && camTool.font != null) distanceLabel.font = camTool.font;
            distanceLabel.fontSize = 0.85f;
            distanceLabel.fontStyle = FontStyles.Bold;
            distanceLabel.color = new Color(0.75f, 1f, 0.90f, 1f);
            distanceLabel.alignment = TextAlignmentOptions.Center;
            distanceLabel.rectTransform.sizeDelta = new Vector2(0.55f, 0.14f);

            // Keep on UI / Default layer so teleport visuals never show in shot renders or previews.
            int layer = SceneLayers.Overlay >= 0 ? SceneLayers.Overlay : 0;
            SceneLayers.SetLayerRecursively(teleportRoot, layer);
        }

        void SetTeleportVisualsActive(bool active)
        {
            if (teleportRoot != null) teleportRoot.SetActive(active);
            if (!active && arcLine != null) arcLine.positionCount = 0;
        }

        static Mesh CreateRingMesh(float innerRadius, float outerRadius, int segments)
        {
            var mesh = new Mesh { name = innerRadius > 0 ? "TeleportRing" : "TeleportDisc" };
            var verts = new Vector3[segments * 2];
            var tris = new int[segments * 6];
            for (int i = 0; i < segments; i++)
            {
                float a = (i / (float)segments) * Mathf.PI * 2f;
                float c = Mathf.Cos(a), s = Mathf.Sin(a);
                verts[i * 2] = new Vector3(c * innerRadius, 0f, s * innerRadius);
                verts[i * 2 + 1] = new Vector3(c * outerRadius, 0f, s * outerRadius);

                int next = (i + 1) % segments;
                int t = i * 6;
                tris[t] = i * 2;
                tris[t + 1] = next * 2 + 1;
                tris[t + 2] = i * 2 + 1;
                tris[t + 3] = i * 2;
                tris[t + 4] = next * 2;
                tris[t + 5] = next * 2 + 1;
            }
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
