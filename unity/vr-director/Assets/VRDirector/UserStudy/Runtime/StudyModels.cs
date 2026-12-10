using System;
using UnityEngine;

namespace VRDirector.UserStudy
{
    public enum StudyCondition
    {
        VR,
        Desktop
    }

    public enum StudyTaskKind
    {
        Task1_SingleFraming,
        Task2_GuidedPath
    }

    /// <summary>
    /// Ground-truth target path file matching <see cref="CameraPathTool"/>'s SavedPath JSON schema
    /// so ground truths can be authored directly in VR/Desktop and evaluated with user_study/evaluate.py.
    /// </summary>
    [Serializable]
    public class TargetPathFile
    {
        public string coordinates = "Unity: meters, y up, left-handed, floor at y=0";
        public string sceneName;
        public string description;
        public float verticalFovDeg = PathCamera.VerticalFov;
        public float aspect = PathCamera.Aspect;
        public CameraPathTool.SavedCamera[] cameras;
    }

    /// <summary>Live or final 5-DoF error between a placed/held camera and one ground-truth target.</summary>
    [Serializable]
    public class TargetEvaluation
    {
        public int targetIndex;          // 1-based
        public bool hasSubmission;
        public bool isMatched;
        public float posErrCm;
        public float angleErrDeg;
        public float yawErrDeg;
        public float pitchErrDeg;
    }

    /// <summary>
    /// Exported trial log written on SubmitTrial(). Includes top-level `cameras` array so
    /// user_study/evaluate.py can read this file directly without conversion.
    /// </summary>
    [Serializable]
    public class StudyTrialLog
    {
        public string coordinates = "Unity: meters, y up, left-handed, floor at y=0";
        public string participantId;
        public string condition;
        public string sceneKey;
        public string task;
        public string startedUtc;
        public string submittedUtc;
        public float durationSeconds;
        public float positionToleranceCm;
        public float angleToleranceDeg;
        public bool allTargetsMatched;
        public int matchedCount;
        public int targetCount;
        public int cameraPlacements;
        public int cameraEdits;
        public int undoCount;
        public int enterCameraCount;
        public float locomotionDistanceM;
        public float meanPosErrCm;
        public float meanAngleErrDeg;
        public float maxPosErrCm;
        public float maxAngleErrDeg;
        public float verticalFovDeg = PathCamera.VerticalFov;
        public float aspect = PathCamera.Aspect;
        public TargetEvaluation[] perTarget;
        public CameraPathTool.SavedCamera[] cameras;
    }

    /// <summary>5-DoF camera pose error math (Unity left-handed Y-up; matches user_study/evaluate.py).</summary>
    public static class StudyPoseMath
    {
        public static TargetEvaluation EvaluatePose(
            int oneBasedIndex,
            Vector3 predPos, Quaternion predRot,
            Vector3 targetPos, Quaternion targetRot,
            float posTolCm, float angleTolDeg)
        {
            float posCm = Vector3.Distance(predPos, targetPos) * 100f;

            Vector3 pf = (predRot * Vector3.forward).normalized;
            Vector3 tf = (targetRot * Vector3.forward).normalized;
            float dot = Mathf.Clamp(Vector3.Dot(pf, tf), -1f, 1f);
            float angleDeg = Mathf.Acos(dot) * Mathf.Rad2Deg;

            float pyaw = Mathf.Atan2(pf.x, pf.z) * Mathf.Rad2Deg;
            float tyaw = Mathf.Atan2(tf.x, tf.z) * Mathf.Rad2Deg;
            float yawErr = Mathf.Abs(Mathf.DeltaAngle(pyaw, tyaw));

            float ppitch = Mathf.Asin(Mathf.Clamp(pf.y, -1f, 1f)) * Mathf.Rad2Deg;
            float tpitch = Mathf.Asin(Mathf.Clamp(tf.y, -1f, 1f)) * Mathf.Rad2Deg;
            float pitchErr = Mathf.Abs(ppitch - tpitch);

            return new TargetEvaluation
            {
                targetIndex = oneBasedIndex,
                hasSubmission = true,
                posErrCm = posCm,
                angleErrDeg = angleDeg,
                yawErrDeg = yawErr,
                pitchErrDeg = pitchErr,
                isMatched = posCm <= posTolCm && angleDeg <= angleTolDeg
            };
        }
    }
}
