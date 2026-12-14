using System.Collections;
using System.Collections.Generic;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
#if UNITY_EDITOR
using UnityEngine.InputSystem;
#endif

namespace VRDirector
{
    /// <summary>
    /// Lets the user jump to elevated 3D viewpoints in mid-air (and fall back to the ground)
    /// using hands only:
    /// - Aim with the right hand; pull closer / extend your arm to control distance along the ray.
    /// - A symmetric translucent 3D reticle gizmo (no directional orientation axes) marks where
    ///   your feet will land while preserving your current facing orientation.
    /// - Pinch with the right hand to hide the gizmo and launch along a video-game parabolic
    ///   jump arc.
    /// - Fall drops you back to ground level (y = SpawnY) with gravity acceleration and a
    ///   soft video-game touchdown settle.
    /// </summary>
    public class VRJumpTool : MonoBehaviour
    {
        public XROrigin origin;
        public VRLocomotion locomotion;
        public Material gizmoMaterial, rayMaterial;
        public TMP_FontAsset font;

        [Header("Arm-extension depth mapping (m)")]
        [Tooltip("Hand distance from chest/shoulder that maps to minDistance.")]
        public float minReach = 0.22f;
        [Tooltip("Hand distance from chest/shoulder that maps to maxDistance.")]
        public float maxReach = 0.65f;
        [Tooltip("Closest jump target along the ray (m).")]
        public float minDistance = 0.8f;
        [Tooltip("Farthest jump target along the ray (m).")]
        public float maxDistance = 14.0f;
        [Tooltip("Curve exponent (>1 gives finer precision nearby and longer reach at full extension).")]
        public float distanceExponent = 2.0f;

        [Header("Gizmo")]
        [Tooltip("Half-length of each symmetric bar of the translucent 3D gizmo (m).")]
        public float gizmoRadius = 0.18f;

        [Header("Video-game jump & fall feel")]
        [Tooltip("Effective gravity (m/s^2) used to time the parabolic jump arc.")]
        public float jumpGravity = 14f;
        public float minJumpDuration = 0.45f;
        public float maxJumpDuration = 1.3f;
        [Tooltip("Gravity acceleration (m/s^2) during Fall.")]
        public float fallGravity = 12f;
        [Tooltip("Terminal fall speed cap (m/s) for VR comfort.")]
        public float maxFallSpeed = 14f;
        [Tooltip("Maximum subtle downward touchdown cushion on landing (m).")]
        public float landingDipMax = 0.06f;

        public bool IsAiming { get; private set; }
        public bool IsJumping { get; private set; }
        public bool IsFalling { get; private set; }
        public bool IsMoving => motion != null;
        public bool IsAboveGround => origin != null && origin.transform.position.y > CurrentGroundY + 0.05f;

        float CurrentGroundY
        {
            get
            {
                if (origin == null) return initialY;
                Vector3 p = origin.Camera != null ? origin.Camera.transform.position : origin.transform.position;
                return GroundYAt(p);
            }
        }

        float GroundYAt(Vector3 worldPos) => locomotion != null ? locomotion.SampleGroundY(worldPos.x, worldPos.z) : initialY;

        HandInput right;
        List<XRBaseInteractor> rightInteractors;
        GameObject gizmoRoot;
        Transform gizmoVisuals;
        TextMeshPro altitudeLabel;
        LineRenderer aimRay;
        Material runtimeGizmoMat, runtimeCenterMat, runtimeRayMat;

        Coroutine motion;
        float initialY;
        float aimStartedAt;
        float currentDist;
        Vector3 targetFeet;
        bool hasSnappedAim;
        bool flightBlockedLeft, flightBlockedRight;

        const float ConfirmGraceSeconds = 0.25f;

#if UNITY_EDITOR
        float editorYaw, editorPitch;
        float editorTargetDist = 4.0f;
        bool editorCameraInitialized;
        HelpPanel cachedHelpPanel;
#endif

        void Awake()
        {
            if (origin == null) origin = FindFirstObjectByType<XROrigin>();
            if (locomotion == null && origin != null) locomotion = origin.GetComponent<VRLocomotion>();
            if (font == null)
            {
                var camTool = FindFirstObjectByType<CameraPathTool>(FindObjectsInactive.Include);
                if (camTool != null) font = camTool.font;
            }
            initialY = origin != null ? origin.transform.position.y : 0f;

            right = new HandInput(Hand.Right);
            rightInteractors = origin != null
                ? HandInput.InteractorsOf(origin, Hand.Right)
                : new List<XRBaseInteractor>();

            BuildVisuals();
            SetVisualsActive(false);
        }

        void OnEnable()
        {
            right.Enable();
#if UNITY_EDITOR
            if (origin != null && origin.Camera != null)
            {
                var e = origin.Camera.transform.localEulerAngles;
                editorYaw = e.y;
                editorPitch = e.x > 180f ? e.x - 360f : e.x;
            }
#endif
        }

        void OnDisable()
        {
            CancelAim();
            StopMotion();
            right.Disable();
        }

        void OnDestroy()
        {
            if (runtimeGizmoMat != null) Destroy(runtimeGizmoMat);
            if (runtimeCenterMat != null) Destroy(runtimeCenterMat);
            if (runtimeRayMat != null) Destroy(runtimeRayMat);
        }

        /// <summary>Enters Jump aiming mode (right hand aims + arm extension sets depth; pinch confirms).</summary>
        public void BeginAim()
        {
            if (!enabled || IsMoving || IsAiming) return;
            IsAiming = true;
            aimStartedAt = Time.time;
            hasSnappedAim = false;
            currentDist = Mathf.Lerp(minDistance, maxDistance, 0.25f);
            if (locomotion != null) locomotion.blockedHands.Add(Hand.Right);
            SetVisualsActive(true);
            UpdateAim(snap: true);
        }

        /// <summary>Exits Jump aiming mode and hides the 3D gizmo.</summary>
        public void CancelAim()
        {
            if (!IsAiming) return;
            IsAiming = false;
            SetVisualsActive(false);
            if (locomotion != null && !flightBlockedRight) locomotion.blockedHands.Remove(Hand.Right);
        }

        /// <summary>Toggles Jump aiming mode on/off.</summary>
        public void ToggleAim()
        {
            if (IsAiming) CancelAim();
            else BeginAim();
        }

        /// <summary>
        /// Drops the user straight down to ground height (preserving horizontal position and orientation)
        /// with a video-game gravity fall. Returns false if already on the ground or busy.
        /// </summary>
        public bool Fall()
        {
            if (!enabled || IsMoving || !IsAboveGround) return false;
            CancelAim();
            motion = StartCoroutine(FallRoutine());
            return true;
        }

        /// <summary>Stops any active aiming or mid-air jump/fall animation cleanly.</summary>
        public void StopMotion()
        {
            CancelAim();
            if (motion != null)
            {
                StopCoroutine(motion);
                motion = null;
            }
            IsJumping = false;
            IsFalling = false;
            ReleaseFlightBlock();
        }

        /// <summary>Locks or unlocks Jump/Fall tools (e.g. while a shot renders or rides).</summary>
        public void SetInteractive(bool on)
        {
            if (!on) StopMotion();
            enabled = on;
        }

        void Update()
        {
            right.Update();
#if UNITY_EDITOR
            UpdateEditorPreview();
#endif
            if (!IsAiming) return;

            // Confirm BEFORE re-sampling aim on the pinch frame so OpenXR's pinch-twist
            // does not jerk targetFeet right as the user pinches to jump.
            if (hasSnappedAim
                && Time.time - aimStartedAt >= ConfirmGraceSeconds
                && right.PinchStarted
                && !HandInput.IsBusy(rightInteractors))
            {
                ConfirmJump();
                return;
            }

            UpdateAim(snap: !hasSnappedAim);
        }

        void UpdateAim(bool snap)
        {
            if (origin == null) return;
#if UNITY_EDITOR
            if (!right.IsTracked)
            {
                UpdateEditorAim(snap);
                return;
            }
#else
            if (!right.IsTracked && !snap) return;
#endif

            Transform space = HandInput.TrackingSpace(origin);
            Vector3 rayOrigin = space.TransformPoint(right.PinchPosition);
            Vector3 rayDir;
            if (origin.Camera != null)
            {
                // Shoulder-anchored pointing vector (immune to finger pinch twist jitter!),
                // blended with wrist aim so tilting your wrist up/down fine-tunes altitude.
                var head = origin.Camera.transform;
                Vector3 flatRight = Vector3.ProjectOnPlane(head.right, Vector3.up).normalized;
                if (flatRight.sqrMagnitude < 1e-4f) flatRight = Vector3.right;
                Vector3 shoulder = head.position + flatRight * 0.17f - Vector3.up * 0.22f;
                Vector3 shoulderDir = (rayOrigin - shoulder).normalized;
                Vector3 rawAim = ((space.rotation * right.AimRotation) * Vector3.forward).normalized;
                rayDir = rawAim.sqrMagnitude > 1e-4f
                    ? Vector3.Slerp(shoulderDir, rawAim, 0.35f).normalized
                    : shoulderDir;
            }
            else
            {
                rayDir = (space.rotation * right.AimRotation) * Vector3.forward;
                if (rayDir.sqrMagnitude < 1e-6f) rayDir = Vector3.forward;
                rayDir.Normalize();
            }

            // Arm extension (Option A): measure hand distance from approximate chest/shoulder anchor.
            Vector3 headLocal = origin.Camera != null
                ? space.InverseTransformPoint(origin.Camera.transform.position)
                : new Vector3(0f, 1.6f, 0f);
            Vector3 anchorLocal = headLocal - new Vector3(0f, 0.20f, 0f);
            float reach = Vector3.Distance(right.PinchPosition, anchorLocal);
            float t = Mathf.Clamp01(Mathf.InverseLerp(minReach, maxReach, reach));
            float desiredDist = Mathf.Lerp(minDistance, maxDistance, Mathf.Pow(t, distanceExponent));

            float k = snap ? 1f : 1f - Mathf.Exp(-14f * Time.deltaTime);
            currentDist = Mathf.Lerp(currentDist, desiredDist, k);

            Vector3 desiredTarget = rayOrigin + rayDir * currentDist;
            if (locomotion != null) desiredTarget = locomotion.ClampPointToPlayBounds(desiredTarget);
            float localGroundY = GroundYAt(desiredTarget);
            desiredTarget.y = Mathf.Max(localGroundY, desiredTarget.y); // feet stay at or above terrain
            targetFeet = snap ? desiredTarget : Vector3.Lerp(targetFeet, desiredTarget, k);
            hasSnappedAim = true;

            // World-aligned symmetric gizmo (no directional orientation implied).
            gizmoRoot.transform.SetPositionAndRotation(targetFeet, Quaternion.identity);
            float pulse = 1f + 0.04f * Mathf.Sin(Time.time * 4.5f);
            gizmoVisuals.localScale = Vector3.one * pulse;

            aimRay.SetPosition(0, rayOrigin);
            aimRay.SetPosition(1, targetFeet);

            if (altitudeLabel != null)
            {
                float alt = targetFeet.y - localGroundY;
                altitudeLabel.text = alt < 0.05f ? "Ground" : $"+{alt:F1} m";
                if (origin.Camera != null)
                {
                    Vector3 toHead = origin.Camera.transform.position - altitudeLabel.transform.position;
                    toHead.y = 0f;
                    if (toHead.sqrMagnitude > 1e-6f)
                        altitudeLabel.transform.rotation = Quaternion.LookRotation(-toHead, Vector3.up);
                }
            }
        }

        void ConfirmJump()
        {
            Vector3 destination = targetFeet;
            // Remove the 3D gizmo and ray immediately upon confirming jump.
            IsAiming = false;
            SetVisualsActive(false);
            if (locomotion != null) locomotion.blockedHands.Remove(Hand.Right);

            motion = StartCoroutine(JumpRoutine(destination));
        }

        /// <summary>
        /// Video-game parabolic jump arc from the user's current feet position to targetFeet,
        /// preserving the user's facing orientation.
        /// </summary>
        IEnumerator JumpRoutine(Vector3 destinationFeet)
        {
            IsJumping = true;
            AcquireFlightBlock();

            Vector3 startOrigin = origin.transform.position;
            Vector3 headPos = origin.Camera != null ? origin.Camera.transform.position : startOrigin;
            Vector3 startFeet = new Vector3(headPos.x, startOrigin.y, headPos.z);
            Vector3 delta = destinationFeet - startFeet;

            float dy = delta.y;
            float horizDist = new Vector2(delta.x, delta.z).magnitude;

            // Extra lift above the higher of start / destination so every jump has a snappy video-game arc.
            float arcExtra = Mathf.Clamp(0.45f + 0.10f * horizDist + 0.06f * Mathf.Max(0f, dy), 0.45f, 1.8f);
            float peakRelY = Mathf.Max(0f, dy) + arcExtra;

            float sUp = Mathf.Sqrt(Mathf.Max(peakRelY, 0.01f));
            float sDown = Mathf.Sqrt(Mathf.Max(peakRelY - dy, 0.01f));
            float naturalDuration = (sUp + sDown) * Mathf.Sqrt(2f / Mathf.Max(jumpGravity, 1f));
            float duration = Mathf.Clamp(naturalDuration, minJumpDuration, maxJumpDuration);
            float peakU = sUp / (sUp + sDown);

            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float u = Mathf.Clamp01(elapsed / duration);

                float relY;
                if (u <= peakU)
                {
                    float k = 1f - u / peakU;
                    relY = peakRelY - peakRelY * k * k;
                }
                else
                {
                    float k = (u - peakU) / Mathf.Max(1f - peakU, 1e-4f);
                    relY = peakRelY - (peakRelY - dy) * k * k;
                }

                origin.transform.position = startOrigin + new Vector3(delta.x * u, relY, delta.z * u);
                yield return null;
            }

            Vector3 landedOrigin = startOrigin + delta;
            origin.transform.position = landedOrigin;

            // Crisp, comfortable touchdown settle (subtle knee-bend cushion).
            float dip = Mathf.Clamp((peakRelY - dy) * 0.03f, 0.02f, landingDipMax);
            yield return TouchdownSettle(landedOrigin, dip, 0.14f);

            IsJumping = false;
            motion = null;
            ReleaseFlightBlock();
        }

        /// <summary>
        /// Video-game gravity fall straight down to ground height (preserving horizontal position
        /// and orientation), with a brief weightless release beat and soft touchdown bounce-settle.
        /// </summary>
        IEnumerator FallRoutine()
        {
            IsFalling = true;
            AcquireFlightBlock();

            Vector3 startOrigin = origin.transform.position;
            float targetY = CurrentGroundY;
            Vector3 groundOrigin = new Vector3(startOrigin.x, targetY, startOrigin.z);

            // Brief playful weightless beat before gravity pulls you down.
            const float hangDuration = 0.06f;
            float hangElapsed = 0f;
            while (hangElapsed < hangDuration)
            {
                hangElapsed += Time.deltaTime;
                float s = Mathf.Clamp01(hangElapsed / hangDuration);
                float lift = 0.015f * Mathf.Sin(Mathf.PI * s);
                origin.transform.position = startOrigin + Vector3.up * lift;
                yield return null;
            }

            float y = origin.transform.position.y;
            float speed = 0f;
            while (y > targetY)
            {
                float dt = Time.deltaTime;
                speed = Mathf.Min(speed + fallGravity * dt, maxFallSpeed);
                y -= speed * dt;
                if (y <= targetY)
                {
                    y = targetY;
                    origin.transform.position = groundOrigin;
                    break;
                }
                origin.transform.position = new Vector3(startOrigin.x, y, startOrigin.z);
                yield return null;
            }

            // Tactile video-game landing cushion scaled gently by impact speed.
            float impactDip = Mathf.Clamp(speed * 0.008f, 0.025f, landingDipMax * 1.3f);
            yield return TouchdownSettle(groundOrigin, impactDip, 0.18f);

            IsFalling = false;
            motion = null;
            ReleaseFlightBlock();
        }

        IEnumerator TouchdownSettle(Vector3 landedOrigin, float dipMeters, float duration)
        {
            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float s = Mathf.Clamp01(elapsed / duration);
                float offset = -dipMeters * Mathf.Sin(Mathf.PI * s) * (1f - s);
                origin.transform.position = landedOrigin + Vector3.up * offset;
                yield return null;
            }
            origin.transform.position = landedOrigin;
        }

        void AcquireFlightBlock()
        {
            if (locomotion == null) return;
            flightBlockedLeft = locomotion.blockedHands.Add(Hand.Left);
            flightBlockedRight = locomotion.blockedHands.Add(Hand.Right);
        }

        void ReleaseFlightBlock()
        {
            if (locomotion == null) return;
            if (flightBlockedLeft) { locomotion.blockedHands.Remove(Hand.Left); flightBlockedLeft = false; }
            if (flightBlockedRight) { locomotion.blockedHands.Remove(Hand.Right); flightBlockedRight = false; }
        }

        // --- visuals ----------------------------------------------------------

        void BuildVisuals()
        {
            // Symmetric translucent 3D reticle gizmo (uniform color, no directional orientation axes).
            runtimeGizmoMat = MakeTranslucentMaterial(gizmoMaterial, new Color(0.35f, 0.90f, 1f, 0.72f));
            runtimeCenterMat = MakeTranslucentMaterial(gizmoMaterial, new Color(0.80f, 0.97f, 1f, 0.90f));
            runtimeRayMat = MakeTranslucentMaterial(rayMaterial != null ? rayMaterial : gizmoMaterial,
                                                    new Color(0.45f, 0.92f, 1f, 0.65f));

            gizmoRoot = new GameObject("Jump Gizmo");
            gizmoRoot.transform.SetParent(transform, false);

            var visualsGo = new GameObject("Reticle");
            visualsGo.transform.SetParent(gizmoRoot.transform, false);
            gizmoVisuals = visualsGo.transform;

            float thickness = 0.012f;
            float halfLen = gizmoRadius;

            // Three equal, symmetric perpendicular bars centered at the feet point.
            AddBar(gizmoVisuals, "Bar X", Vector3.zero, Quaternion.Euler(0f, 0f, 90f), thickness, halfLen, runtimeGizmoMat);
            AddBar(gizmoVisuals, "Bar Y", Vector3.zero, Quaternion.identity, thickness, halfLen, runtimeGizmoMat);
            AddBar(gizmoVisuals, "Bar Z", Vector3.zero, Quaternion.Euler(90f, 0f, 0f), thickness, halfLen, runtimeGizmoMat);

            // Translucent center sphere pinpointing the exact feet arrival center.
            var center = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            center.name = "Feet Center";
            Destroy(center.GetComponent<Collider>());
            center.transform.SetParent(gizmoVisuals, false);
            center.transform.localScale = Vector3.one * 0.048f;
            var centerRenderer = center.GetComponent<Renderer>();
            centerRenderer.sharedMaterial = runtimeCenterMat;
            centerRenderer.shadowCastingMode = ShadowCastingMode.Off;
            centerRenderer.receiveShadows = false;

            // Subtle floating altitude indicator above the gizmo.
            if (font != null)
            {
                altitudeLabel = new GameObject("Altitude").AddComponent<TextMeshPro>();
                altitudeLabel.transform.SetParent(gizmoRoot.transform, false);
                altitudeLabel.transform.localPosition = new Vector3(0f, gizmoRadius + 0.07f, 0f);
                altitudeLabel.font = font;
                altitudeLabel.fontSize = 0.55f;
                altitudeLabel.color = new Color(0.85f, 0.97f, 1f, 0.9f);
                altitudeLabel.alignment = TextAlignmentOptions.Center;
                altitudeLabel.rectTransform.sizeDelta = new Vector2(0.5f, 0.12f);
            }

            // Translucent ray from right hand to the gizmo center.
            var rayGo = new GameObject("Jump Aim Ray");
            rayGo.transform.SetParent(transform, false);
            aimRay = rayGo.AddComponent<LineRenderer>();
            aimRay.useWorldSpace = true;
            aimRay.positionCount = 2;
            aimRay.startWidth = 0.006f;
            aimRay.endWidth = 0.003f;
            aimRay.sharedMaterial = runtimeRayMat;
            aimRay.shadowCastingMode = ShadowCastingMode.Off;
            aimRay.receiveShadows = false;

            int layer = SceneLayers.Overlay >= 0 ? SceneLayers.Overlay : 0;
            SceneLayers.SetLayerRecursively(gizmoRoot, layer);
            SceneLayers.SetLayerRecursively(rayGo, layer);
        }

        static void AddBar(Transform parent, string name, Vector3 pos, Quaternion rot,
                           float diameter, float halfLength, Material mat)
        {
            var bar = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            bar.name = name;
            Destroy(bar.GetComponent<Collider>());
            bar.transform.SetParent(parent, false);
            bar.transform.localPosition = pos;
            bar.transform.localRotation = rot;
            // Unity's primitive cylinder is 2 units tall, so localScale.y = halfLength gives total length 2 * halfLength.
            bar.transform.localScale = new Vector3(diameter, halfLength, diameter);
            var r = bar.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
        }

        static Material MakeTranslucentMaterial(Material template, Color color)
        {
            Material mat = template != null
                ? new Material(template)
                : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            ConfigureTranslucentUrp(mat, color);
            return mat;
        }

        /// <summary>Configures a URP Unlit material for clean alpha translucency on Editor and Vulkan.</summary>
        public static void ConfigureTranslucentUrp(Material mat, Color color)
        {
            mat.SetFloat("_Surface", 1f); // Transparent
            mat.SetFloat("_Blend", 0f);   // Alpha
            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            mat.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            mat.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            mat.SetFloat("_ZWrite", 0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.renderQueue = (int)RenderQueue.Transparent;
            mat.SetColor("_BaseColor", color);
            mat.color = color;
        }

        void SetVisualsActive(bool active)
        {
            if (gizmoRoot != null) gizmoRoot.SetActive(active);
            if (aimRay != null) aimRay.gameObject.SetActive(active);
        }

#if UNITY_EDITOR
        // --- Editor-only desktop preview controls (stripped from Android headset builds) ---

        void EnsureEditorCamera()
        {
            if (editorCameraInitialized || origin == null || origin.Camera == null) return;
            editorCameraInitialized = true;
            // Without a headset connected, lift the camera offset to natural standing eye height (~1.6 m).
            var camT = origin.Camera.transform;
            if (camT.position.y - origin.transform.position.y < 0.5f)
            {
                var offset = (origin.CameraFloorOffsetObject != null && origin.CameraFloorOffsetObject != origin.gameObject)
                    ? origin.CameraFloorOffsetObject.transform
                    : camT;
                var lp = offset.localPosition;
                if (lp.y < 0.5f) offset.localPosition = new Vector3(lp.x, 1.6f, lp.z);
            }
            var e = camT.localEulerAngles;
            editorYaw = e.y;
            editorPitch = e.x > 180f ? e.x - 360f : e.x;
        }

        void CloseHelpIfOpen()
        {
            if (cachedHelpPanel == null) cachedHelpPanel = FindFirstObjectByType<HelpPanel>(FindObjectsInactive.Include);
            if (cachedHelpPanel != null && cachedHelpPanel.IsOpen) cachedHelpPanel.Close();
        }

        void UpdateEditorPreview()
        {
            if (right.IsTracked || origin == null || origin.Camera == null) return;
            var kb = Keyboard.current;
            var mouse = Mouse.current;
            if (kb == null && mouse == null) return;

            EnsureEditorCamera();

            // H or Escape toggles/closes the startup Help panel so it doesn't block the view on desktop.
            if (kb != null && (kb.hKey.wasPressedThisFrame || kb.escapeKey.wasPressedThisFrame))
            {
                if (cachedHelpPanel == null) cachedHelpPanel = FindFirstObjectByType<HelpPanel>(FindObjectsInactive.Include);
                if (cachedHelpPanel != null)
                {
                    if (kb.escapeKey.wasPressedThisFrame) cachedHelpPanel.Close();
                    else cachedHelpPanel.Toggle();
                }
            }

            // Look around: hold Right Mouse (or Left Mouse while not aiming) and drag.
            bool draggingLook = mouse != null && (mouse.rightButton.isPressed || (!IsAiming && mouse.leftButton.isPressed));
            if (draggingLook)
            {
                Vector2 delta = mouse.delta.ReadValue();
                editorYaw += delta.x * 0.22f;
                editorPitch = Mathf.Clamp(editorPitch - delta.y * 0.22f, -85f, 85f);
                origin.Camera.transform.localRotation = Quaternion.Euler(editorPitch, editorYaw, 0f);
            }

            // Horizontal movement at current elevation: physical WASD (= ZQSD on AZERTY) or Arrow keys.
            if (kb != null && !IsMoving)
            {
                float fwdInput = (kb.wKey.isPressed || kb.upArrowKey.isPressed ? 1f : 0f)
                               - (kb.sKey.isPressed || kb.downArrowKey.isPressed ? 1f : 0f);
                float sideInput = (kb.dKey.isPressed || kb.rightArrowKey.isPressed ? 1f : 0f)
                                - (kb.aKey.isPressed || kb.leftArrowKey.isPressed ? 1f : 0f);
                if (fwdInput != 0f || sideInput != 0f)
                {
                    Vector3 fwd = Vector3.ProjectOnPlane(origin.Camera.transform.forward, Vector3.up).normalized;
                    Vector3 rightDir = Vector3.Cross(Vector3.up, fwd);
                    float speed = kb.leftShiftKey.isPressed ? 4.0f : 2.0f;
                    origin.transform.position += (fwd * fwdInput + rightDir * sideInput).normalized * (speed * Time.deltaTime);
                }
            }

            // J: toggle Jump aiming mode (same physical key on AZERTY & QWERTY).
            if (kb != null && kb.jKey.wasPressedThisFrame)
            {
                CloseHelpIfOpen();
                ToggleAim();
            }

            // F: trigger video-game Fall back to ground.
            if (kb != null && kb.fKey.wasPressedThisFrame)
            {
                CloseHelpIfOpen();
                Fall();
            }

            // R: reset to spawn.
            if (kb != null && kb.rKey.wasPressedThisFrame)
            {
                CloseHelpIfOpen();
                StopMotion();
                if (locomotion != null) locomotion.ResetToSpawn();
            }

            // While aiming on desktop: scroll wheel (or E / C) adjusts depth; Space or Left-Click jumps.
            if (IsAiming)
            {
                if (mouse != null)
                {
                    float scrollY = mouse.scroll.ReadValue().y;
                    if (Mathf.Abs(scrollY) > 0.01f)
                    {
                        float step = Mathf.Clamp(scrollY, -20f, 20f) * 0.15f;
                        editorTargetDist = Mathf.Clamp(editorTargetDist + step, minDistance, maxDistance);
                    }
                }
                if (kb != null)
                {
                    float keyStep = (kb.eKey.isPressed ? 1f : 0f) - (kb.cKey.isPressed ? 1f : 0f);
                    if (keyStep != 0f)
                        editorTargetDist = Mathf.Clamp(editorTargetDist + keyStep * 6f * Time.deltaTime, minDistance, maxDistance);
                }

                bool confirm = (kb != null && kb.spaceKey.wasPressedThisFrame)
                            || (mouse != null && mouse.leftButton.wasPressedThisFrame);
                if (confirm && Time.time - aimStartedAt >= 0.1f)
                    ConfirmJump();
            }
        }

        void UpdateEditorAim(bool snap)
        {
            var cam = origin.Camera;
            if (cam == null) return;

            var mouse = Mouse.current;
            Ray ray;
            if (mouse != null)
            {
                Vector2 mp = mouse.position.ReadValue();
                if (mp.x >= 0f && mp.y >= 0f && mp.x <= Screen.width && mp.y <= Screen.height)
                    ray = cam.ScreenPointToRay(mp);
                else
                    ray = new Ray(cam.transform.position, cam.transform.forward);
            }
            else
            {
                ray = new Ray(cam.transform.position, cam.transform.forward);
            }

            float k = snap ? 1f : 1f - Mathf.Exp(-16f * Time.deltaTime);
            currentDist = Mathf.Lerp(currentDist, editorTargetDist, k);

            Vector3 desiredTarget = ray.origin + ray.direction * currentDist;
            if (locomotion != null) desiredTarget = locomotion.ClampPointToPlayBounds(desiredTarget);
            float localGroundY = GroundYAt(desiredTarget);
            desiredTarget.y = Mathf.Max(localGroundY, desiredTarget.y);
            targetFeet = snap ? desiredTarget : Vector3.Lerp(targetFeet, desiredTarget, k);
            hasSnappedAim = true;

            gizmoRoot.transform.SetPositionAndRotation(targetFeet, Quaternion.identity);
            float pulse = 1f + 0.04f * Mathf.Sin(Time.time * 4.5f);
            gizmoVisuals.localScale = Vector3.one * pulse;

            // Start the visual ray from a virtual right-hand offset near the bottom-right of the view.
            Vector3 virtualHand = cam.transform.position
                                + cam.transform.right * 0.22f
                                - cam.transform.up * 0.22f
                                + cam.transform.forward * 0.30f;
            aimRay.SetPosition(0, virtualHand);
            aimRay.SetPosition(1, targetFeet);

            if (altitudeLabel != null)
            {
                float alt = targetFeet.y - localGroundY;
                altitudeLabel.text = alt < 0.05f ? "Ground" : $"+{alt:F1} m";
                Vector3 toHead = cam.transform.position - altitudeLabel.transform.position;
                toHead.y = 0f;
                if (toHead.sqrMagnitude > 1e-6f)
                    altitudeLabel.transform.rotation = Quaternion.LookRotation(-toHead, Vector3.up);
            }
        }

        void OnGUI()
        {
            if (right.IsTracked || origin == null) return;
            float alt = Mathf.Max(0f, origin.transform.position.y - CurrentGroundY);
            string state = IsAiming ? "JUMP AIM (Scroll or E/C: distance, Click/Space: jump, J: cancel)"
                         : IsJumping ? "JUMPING..."
                         : IsFalling ? "FALLING..."
                         : "Drag: look | ZQSD/Arrows: move | J: Jump | F: Fall | R: Reset | H: Help";
            GUI.Box(new Rect(12, 12, 620, 28), $"  Alt: +{alt:F1} m   |   {state}");
        }
#endif
    }
}
