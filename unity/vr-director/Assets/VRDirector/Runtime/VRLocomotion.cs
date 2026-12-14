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
    /// Hands-only locomotion for Samsung Galaxy XR (seated &amp; standing):
    ///
    /// - Left 1–2 (Thumb + Index, palm away): Hold to aim a glowing parabolic Teleport Arc
    ///   onto the floor (clamped cleanly inside scene bounds); release to blink there.
    /// - Left 1–3 (Thumb + Middle tap): Seated −45° snap-turn left around your head.
    /// - Right 1–3 (Thumb + Middle): Quick tap = +45° snap-turn right; hold &amp; pull = smooth
    ///   short-range horizontal glide.
    /// - Right 1–2 (Thumb + Index): 100% exclusive to cameras, menus, and sliders.
    /// </summary>
    [RequireComponent(typeof(XROrigin))]
    public class VRLocomotion : MonoBehaviour
    {
        [Header("Parabolic Teleport (Left 1-2 Pinch)")]
        [Tooltip("Initial launch speed of the teleport parabola (m/s).")]
        public float teleportLaunchSpeed = 6.0f;
        [Tooltip("Downward gravity shaping the teleport arc (m/s^2).")]
        public float teleportGravity = 9.8f;
        [Tooltip("Maximum horizontal teleport distance (m).")]
        public float maxTeleportDistance = 16f;
        [Tooltip("Minimum horizontal distance so tiny downward aims don't blink in place (m).")]
        public float minTeleportDistance = 0.25f;
        [Tooltip("Hold duration (s) before Left 1-2 pinch arms teleport so quick mis-clicks never blink you.")]
        public float teleportHoldToArm = 0.15f;

        [Header("Big 3D World Pull (Left 1-2)")]
        [Tooltip("Degrees turned per controller stick snap-turn.")]
        public float snapTurnDegrees = 45f;
        [Tooltip("Horizontal meters moved per meter of Left 1-2 hand pull (comfortable room travel).")]
        public float leftDragGain = 2.1f;
        [Tooltip("Vertical meters moved per meter of Left 1-2 vertical pull (pull down to rise into the air).")]
        public float verticalDragGain = 1.3f;
        [Tooltip("Maximum height (m) above local ground when pulling vertically into the air.")]
        public float maxAltitudeAboveGround = 8.0f;
        [Tooltip("Hand motion (m) before a held Left 1-2 pinch starts dragging (ignores accidental taps).")]
        public float dragStartDistance = 0.035f;

        [Header("Scene Playable Bounds (XZ Delimitation)")]
        [Tooltip("Prevent teleporting or gliding outside the reconstructed scene into black void.")]
        public bool clampToPlayBounds;
        public Vector2 playBoundsMinXZ = new(-6f, -6f);
        public Vector2 playBoundsMaxXZ = new(6f, 6f);

        [Header("Sloped Terrain Following (optional baked ground heightmap)")]
        public bool useTerrainHeightmap;
        public Vector2 terrainMinXZ;
        public Vector2 terrainMaxXZ;
        public int terrainGridX;
        public int terrainGridZ;
        public float[] terrainHeights;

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
            public float pressedAt;
        }

        const int ArcSamples = 28;
        const float MenuConfirmGrace = 0.25f;
        const float SnapTurnCooldown = 0.25f;

        static readonly Color ValidColor = new(0.20f, 0.88f, 0.62f, 0.95f);
        static readonly Color InvalidColor = new(0.85f, 0.34f, 0.38f, 0.70f);

        XROrigin origin;
        Pose spawn;
        readonly HandState[] hands = { new(), new() };
        InputAction move, turn, reset;
        float lastSnapTurnAt = -10f;
        bool stickTurnReady = true;

        // Teleport state & visuals
        int teleportHand = -1;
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
            turn = new InputAction("Turn", InputActionType.Value, "<XRController>{RightHand}/{Primary2DAxis}");
            reset = new InputAction("Reset", InputActionType.Button);
            reset.AddBinding("<XRController>{RightHand}/{SecondaryButton}");
            reset.AddBinding("<XRController>{LeftHand}/{SecondaryButton}");

            BuildTeleportVisuals();
            SetTeleportVisualsActive(false);
        }

        void Start()
        {
            // Keep foveated rendering disabled: OpenXR SRP foveation causes coarse VRS pixel blocks
            // on point clouds and conflicts with GaussianSplatURPFeature's manual stereo composite pass.
        }

        void OnEnable()
        {
            foreach (var h in hands) h.input.Enable();
            move.Enable();
            turn.Enable();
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
            turn.Disable();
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

        // --- Parabolic Teleport (Move tab button — aim with right hand, pinch 1-2 to blink) ---

        void UpdateTeleport()
        {
            if (!menuTeleportAim) return;

            var right = hands[(int)Hand.Right];
            if (blockedHands.Contains(Hand.Right))
            {
                CancelTeleportAim();
                return;
            }

            // Confirm BEFORE re-sampling aim on the pinch frame so OpenXR's pinch-twist
            // does not jerk the landing ring right as the user pinches to teleport.
            bool confirm12 = hasSmoothedTarget
                          && Time.time - menuAimStartedAt >= MenuConfirmGrace
                          && right.input.PinchStarted
                          && !HandInput.IsBusy(right.interactors);
            if (confirm12)
            {
                if (teleportValid) ExecuteTeleport(smoothedTarget);
                CancelTeleportAim();
                return;
            }

            if (right.input.IsTracked)
                UpdateTeleportArc(right.input, Hand.Right);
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

        void UpdateTeleportArc(HandInput hand, Hand side = Hand.Right)
        {
            var space = HandInput.TrackingSpace(origin);
            Vector3 start = space.TransformPoint(hand.PinchPosition);
            Vector3 dir;
            if (origin != null && origin.Camera != null)
            {
                // Shoulder-anchored pointing vector (immune to finger pinch/release twist jitter!),
                // blended lightly with wrist aim so tilting your wrist up/down fine-tunes range.
                var head = origin.Camera.transform;
                Vector3 flatRight = Vector3.ProjectOnPlane(head.right, Vector3.up).normalized;
                if (flatRight.sqrMagnitude < 1e-4f) flatRight = Vector3.right;
                float sideSign = side == Hand.Left ? -1f : 1f;
                Vector3 shoulder = head.position + flatRight * (sideSign * 0.17f) - Vector3.up * 0.22f;
                Vector3 shoulderDir = (start - shoulder).normalized;
                Vector3 rawAim = ((space.rotation * hand.AimRotation) * Vector3.forward).normalized;
                dir = Vector3.Slerp(shoulderDir, rawAim, 0.30f).normalized;
            }
            else
            {
                dir = (space.rotation * hand.AimRotation) * Vector3.forward;
            }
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
                    if (hit.normal.y > 0.45f)
                    {
                        rawHit = hit.point;
                        arcPoints[i] = rawHit;
                        count = i + 1;
                        hitFound = true;
                        break;
                    }
                    // Hit a vertical wall: project landing smoothly down onto the floor right in front of the wall.
                    rawHit = new Vector3(hit.point.x, SampleGroundY(hit.point.x, hit.point.z), hit.point.z);
                    arcPoints[i] = rawHit;
                    count = i + 1;
                    hitFound = true;
                    break;
                }

                // Analytic intersection with the calibrated floor / sloped terrain heightmap.
                float prevFloorY = SampleGroundY(prev.x, prev.z);
                float nextFloorY = SampleGroundY(next.x, next.z);
                if (prev.y >= prevFloorY && next.y < nextFloorY)
                {
                    float denom = (prev.y - prevFloorY) - (next.y - nextFloorY);
                    float frac = Mathf.Clamp01((prev.y - prevFloorY) / Mathf.Max(denom, 1e-4f));
                    rawHit = Vector3.Lerp(prev, next, frac);
                    rawHit.y = SampleGroundY(rawHit.x, rawHit.z);
                    arcPoints[i] = rawHit;
                    count = i + 1;
                    hitFound = true;
                    break;
                }

                arcPoints[i] = next;
                count = i + 1;
                prev = next;
            }

            // Clamp smoothly to the playable scene bounds (so aiming past a room wall slides the
            // green landing ring neatly along the wall instead of turning red and failing!).
            if (hitFound && clampToPlayBounds)
            {
                rawHit = ClampPointToPlayBounds(rawHit);
                rawHit.y = SampleGroundY(rawHit.x, rawHit.z);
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
                // Refit smooth visual parabola cleanly from hand start to clamped smoothedTarget.
                Vector3 end = smoothedTarget;
                float peakLift = Mathf.Clamp(horizDist * 0.16f, 0.15f, 1.4f);
                count = ArcSamples;
                for (int i = 0; i < ArcSamples; i++)
                {
                    float u = i / (float)(ArcSamples - 1);
                    Vector3 p = Vector3.Lerp(start, end, u);
                    p.y += 4f * peakLift * u * (1f - u);
                    arcPoints[i] = p;
                }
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

        public bool IsInsidePlayBounds(Vector3 worldPos) =>
            !clampToPlayBounds || (worldPos.x >= playBoundsMinXZ.x && worldPos.x <= playBoundsMaxXZ.x
                                && worldPos.z >= playBoundsMinXZ.y && worldPos.z <= playBoundsMaxXZ.y);

        public Vector3 ClampPointToPlayBounds(Vector3 worldPos)
        {
            if (!clampToPlayBounds) return worldPos;
            worldPos.x = Mathf.Clamp(worldPos.x, playBoundsMinXZ.x, playBoundsMaxXZ.x);
            worldPos.z = Mathf.Clamp(worldPos.z, playBoundsMinXZ.y, playBoundsMaxXZ.y);
            return worldPos;
        }

        /// <summary>Returns the calibrated floor/hill elevation at world (x, z).</summary>
        public float SampleGroundY(float x, float z)
        {
            if (!useTerrainHeightmap || terrainHeights == null
                || terrainGridX < 2 || terrainGridZ < 2
                || terrainHeights.Length < terrainGridX * terrainGridZ)
                return SpawnY;

            float u = Mathf.Clamp01(Mathf.InverseLerp(terrainMinXZ.x, terrainMaxXZ.x, x)) * (terrainGridX - 1);
            float v = Mathf.Clamp01(Mathf.InverseLerp(terrainMinXZ.y, terrainMaxXZ.y, z)) * (terrainGridZ - 1);
            int x0 = Mathf.Clamp(Mathf.FloorToInt(u), 0, terrainGridX - 2);
            int z0 = Mathf.Clamp(Mathf.FloorToInt(v), 0, terrainGridZ - 2);
            float fx = u - x0;
            float fz = v - z0;

            float h00 = terrainHeights[z0 * terrainGridX + x0];
            float h10 = terrainHeights[z0 * terrainGridX + (x0 + 1)];
            float h01 = terrainHeights[(z0 + 1) * terrainGridX + x0];
            float h11 = terrainHeights[(z0 + 1) * terrainGridX + (x0 + 1)];
            return Mathf.Lerp(Mathf.Lerp(h00, h10, fx), Mathf.Lerp(h01, h11, fx), fz);
        }

        void FollowTerrainIfGrounded(float prevGroundY)
        {
            if (!useTerrainHeightmap) return;
            // Only hug terrain when walking near the ground (leave aerial Jump altitudes untouched).
            if (transform.position.y > prevGroundY + 0.35f) return;
            Vector3 headPos = origin.Camera != null ? origin.Camera.transform.position : transform.position;
            float targetY = SampleGroundY(headPos.x, headPos.z);
            Vector3 pos = transform.position;
            pos.y = Mathf.Lerp(pos.y, targetY, 1f - Mathf.Exp(-14f * Time.deltaTime));
            transform.position = pos;
        }

        void ClampRigToPlayBounds()
        {
            if (!clampToPlayBounds) return;
            Vector3 headPos = origin.Camera != null ? origin.Camera.transform.position : transform.position;
            Vector3 clampedHead = ClampPointToPlayBounds(headPos);
            Vector3 delta = clampedHead - headPos;
            delta.y = 0f;
            if (delta.sqrMagnitude > 1e-8f)
                transform.position += delta;
        }

        void ExecuteTeleport(Vector3 targetGround)
        {
            targetGround = ClampPointToPlayBounds(targetGround);
            targetGround.y = SampleGroundY(targetGround.x, targetGround.z);
            Vector3 headHoriz = origin.Camera != null
                ? Vector3.ProjectOnPlane(origin.Camera.transform.position - transform.position, Vector3.up)
                : Vector3.zero;
            transform.position = new Vector3(targetGround.x - headHoriz.x, targetGround.y, targetGround.z - headHoriz.z);
        }

        // --- Big World Pull (Left 1-2) ---

        public void SnapTurn(float degrees)
        {
            if (origin == null || Time.time - lastSnapTurnAt < SnapTurnCooldown) return;
            origin.RotateAroundCameraUsingOriginUp(degrees);
            lastSnapTurnAt = Time.time;
        }

        void UpdateRightHandSmoothDrag()
        {
            // Left 1-2 (Thumb + Index, palm away): hold & pull for fast world travel.
            UpdateHandDrag(Hand.Left, useMiddlePinch: false, gain: leftDragGain);
        }

        void UpdateHandDrag(Hand hand, bool useMiddlePinch, float gain)
        {
            var s = hands[(int)hand];
            if (IsTeleportAiming || blockedHands.Contains(hand))
            {
                s.dragMode = DragMode.None;
                return;
            }

            bool started = useMiddlePinch ? s.input.MiddlePinchStarted : s.input.PinchStarted;
            bool held = useMiddlePinch ? s.input.IsMiddlePinching : s.input.IsPinching;

            if (started && CanStartGesture(hand, s))
            {
                s.dragMode = DragMode.Undecided;
                s.startPos = s.lastPos = s.input.PinchPosition;
                s.pressedAt = Time.time;
            }
            else if (!held || !s.input.IsTracked)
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
                Vector3 headBefore = origin.Camera != null ? origin.Camera.transform.position : transform.position;
                float prevGroundY = SampleGroundY(headBefore.x, headBefore.z);
                Vector3 d = HandInput.TrackingSpace(origin).TransformVector(p - s.lastPos);
                transform.position -= Vector3.ProjectOnPlane(d, transform.up) * gain;
                ClampRigToPlayBounds();
                FollowTerrainIfGrounded(prevGroundY);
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
            {
                float prevGroundY = SampleGroundY(head.position.x, head.position.z);
                transform.position += (forward * stick.y + right * stick.x) * (stickSpeed * Time.deltaTime);
                ClampRigToPlayBounds();
                FollowTerrainIfGrounded(prevGroundY);
            }

            float tx = turn.ReadValue<Vector2>().x;
            if (stickTurnReady && Mathf.Abs(tx) > 0.7f)
            {
                SnapTurn(Mathf.Sign(tx) * snapTurnDegrees);
                stickTurnReady = false;
            }
            else if (Mathf.Abs(tx) < 0.3f) stickTurnReady = true;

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
