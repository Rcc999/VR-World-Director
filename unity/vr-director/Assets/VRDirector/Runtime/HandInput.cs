using System.Collections.Generic;
using System.Linq;
using MixedReality.Toolkit;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace VRDirector
{
    public enum Hand { Left, Right }

    /// <summary>
    /// One tracked hand combining the OpenXR Hand Interaction profile (1-2 index pinch,
    /// pinch point, aiming ray) with MRTK3's articulated 26-joint <c>HandsAggregator</c>
    /// for multi-finger chord pinches:
    /// - 1-2 (Thumb + Index): MRTK interaction (cameras, menus, sliders); left palm away + 1-2 hold/release = teleport.
    /// - 1-3 (Thumb + Middle): seated snap-turn (left tap) and right-hand glide or snap-turn.
    /// - 1-4 (Thumb + Ring): optional fine short-range drag.
    /// Winner-take-all separation + hysteresis guarantees 1-2 never false-triggers 1-3 or 1-4.
    /// </summary>
    public class HandInput
    {
        const float PressAt = 0.8f, ReleaseAt = 0.6f; // 1-2 hysteresis

        // Multi-finger fingertip distance thresholds (meters) with hysteresis.
        const float MiddlePressDist = 0.028f, MiddleReleaseDist = 0.042f;
        const float RingPressDist = 0.030f, RingReleaseDist = 0.044f;
        const float IndexExclusionMargin = 0.012f; // target finger must beat index by >= 12 mm
        const float MiddleExclusionMargin = 0.008f;
        const float OpenIndexMinDist = 0.036f; // guards against closed-fist false positives

        readonly Hand hand;
        readonly XRNode xrNode;
        readonly InputAction pinch, pinchPos, aimPos, aimRot, tracked;

        // 1-2 (Thumb + Index)
        public bool IsPinching { get; private set; }
        public bool PinchStarted { get; private set; }
        public bool PinchEnded { get; private set; }

        // 1-3 (Thumb + Middle)
        public bool IsMiddlePinching { get; private set; }
        public bool MiddlePinchStarted { get; private set; }
        public bool MiddlePinchEnded { get; private set; }

        // 1-4 (Thumb + Ring)
        public bool IsRingPinching { get; private set; }
        public bool RingPinchStarted { get; private set; }
        public bool RingPinchEnded { get; private set; }

        /// <summary>True when MRTK reports the palm facing away from the user (or unknown).</summary>
        public bool PalmFacingAway { get; private set; } = true;

        public bool IsTracked => tracked.ReadValue<float>() > 0.5f;
        public Vector3 PinchPosition => pinchPos.ReadValue<Vector3>();
        public Vector3 AimPosition => aimPos.ReadValue<Vector3>();
        public Quaternion AimRotation => aimRot.ReadValue<Quaternion>();

        public HandInput(Hand hand)
        {
            this.hand = hand;
            xrNode = hand == Hand.Left ? XRNode.LeftHand : XRNode.RightHand;
            string device = $"<HandInteraction>{{{hand}Hand}}";
            pinch = new InputAction($"{hand} Pinch", InputActionType.Value, $"{device}/pinchValue");
            pinchPos = new InputAction($"{hand} Pinch Position", InputActionType.Value, $"{device}/pinchPosition");
            aimPos = new InputAction($"{hand} Aim Position", InputActionType.Value, $"{device}/pointerPosition");
            aimRot = new InputAction($"{hand} Aim Rotation", InputActionType.Value, $"{device}/pointerRotation");
            tracked = new InputAction($"{hand} Tracked", InputActionType.Value, $"{device}/isTracked");
        }

        public void Enable() { foreach (var a in Actions) a.Enable(); }
        public void Disable() { foreach (var a in Actions) a.Disable(); }
        IEnumerable<InputAction> Actions => new[] { pinch, pinchPos, aimPos, aimRot, tracked };

        public void Update()
        {
            bool handTracked = IsTracked;
            float v = handTracked ? pinch.ReadValue<float>() : 0f;
            bool now12 = IsPinching ? v > ReleaseAt : v >= PressAt;
            PinchStarted = now12 && !IsPinching;
            PinchEnded = !now12 && IsPinching;
            IsPinching = now12;

            UpdateArticulatedChords(handTracked);
        }

        void UpdateArticulatedChords(bool handTracked)
        {
            bool now13 = false;
            bool now14 = false;
            bool palmAway = true;

            var agg = XRSubsystemHelpers.HandsAggregator;
            if (agg != null
                && agg.TryGetJoint(TrackedHandJoint.ThumbTip, xrNode, out HandJointPose thumbPose)
                && agg.TryGetJoint(TrackedHandJoint.IndexTip, xrNode, out HandJointPose indexPose)
                && agg.TryGetJoint(TrackedHandJoint.MiddleTip, xrNode, out HandJointPose middlePose)
                && agg.TryGetJoint(TrackedHandJoint.RingTip, xrNode, out HandJointPose ringPose))
            {
                if (agg.TryGetPalmFacingAway(xrNode, out bool away))
                    palmAway = away;

                Vector3 thumb = thumbPose.Position;
                Vector3 index = indexPose.Position;
                Vector3 middle = middlePose.Position;
                Vector3 ring = ringPose.Position;

                float d12 = Vector3.Distance(thumb, index);
                float d13 = Vector3.Distance(thumb, middle);
                float d14 = Vector3.Distance(thumb, ring);

                // 1-3 (Thumb + Middle): only when clearly separated from 1-2 index pinch.
                if (IsMiddlePinching)
                {
                    now13 = !IsPinching && d13 < MiddleReleaseDist && d13 < d12;
                }
                else
                {
                    now13 = !IsPinching && !IsRingPinching
                         && d13 <= MiddlePressDist
                         && d12 >= OpenIndexMinDist
                         && d13 + IndexExclusionMargin < d12
                         && d13 <= d14 + 0.004f;
                }

                // 1-4 (Thumb + Ring): only when clearly separated from both 1-2 and 1-3.
                if (IsRingPinching)
                {
                    now14 = !IsPinching && !now13 && d14 < RingReleaseDist && d14 < d12;
                }
                else
                {
                    now14 = !IsPinching && !now13
                         && d14 <= RingPressDist
                         && d12 >= OpenIndexMinDist
                         && d13 >= 0.032f
                         && d14 + IndexExclusionMargin < d12
                         && d14 + MiddleExclusionMargin < d13;
                }
            }
            else if (!handTracked)
            {
                palmAway = true;
            }

            PalmFacingAway = palmAway;

            MiddlePinchStarted = now13 && !IsMiddlePinching;
            MiddlePinchEnded = !now13 && IsMiddlePinching;
            IsMiddlePinching = now13;

            RingPinchStarted = now14 && !IsRingPinching;
            RingPinchEnded = !now14 && IsRingPinching;
            IsRingPinching = now14;
        }

        /// <summary>Tracking space -> world, through the rig's floor-offset object.</summary>
        public static Transform TrackingSpace(XROrigin origin) =>
            origin.CameraFloorOffsetObject != null ? origin.CameraFloorOffsetObject.transform : origin.transform;

        public static Vector3 ToWorld(XROrigin origin, Vector3 p) => TrackingSpace(origin).TransformPoint(p);

        /// <summary>
        /// True while this hand's MRTK interactors (ray, poke, grab) touch or point at
        /// something interactable, so a pinch there is meant for that object
        /// (button, camera) and not for moving around.
        /// </summary>
        public static bool IsBusy(IReadOnlyList<XRBaseInteractor> handInteractors) =>
            handInteractors.Any(i => i != null && i.isActiveAndEnabled
                                     && (i.hasSelection || i.interactablesHovered.Count > 0));

        /// <summary>The rig's interactors that belong to one hand.</summary>
        public static List<XRBaseInteractor> InteractorsOf(XROrigin origin, Hand hand)
        {
            var wanted = hand == Hand.Left ? InteractorHandedness.Left : InteractorHandedness.Right;
            string side = hand.ToString();
            return origin.GetComponentsInChildren<XRBaseInteractor>(true)
                .Where(i => i.handedness == wanted
                            || (i.handedness == InteractorHandedness.None && HasAncestorNamed(i.transform, side)))
                .ToList();
        }

        static bool HasAncestorNamed(Transform t, string part)
        {
            for (; t != null; t = t.parent)
                if (t.name.Contains(part)) return true;
            return false;
        }
    }
}
