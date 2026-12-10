using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRDirector.UserStudy
{
    /// <summary>
    /// Shared controller for the VR vs. Desktop user study.
    /// Runs identically in VR study scenes and Desktop study scenes:
    /// - Task 1 (Single-Camera Framing): hides 3D target ghosts, shows a ground-truth reference
    ///   image, logs time & exact 5-DoF error of the participant's single placed camera.
    /// - Task 2 (Guided Multi-Camera Path Fitting): displays all pre-authored target cameras and
    ///   spline in translucent red, displays each target's alignment rectangle inside viewfinders,
    ///   turns each target green once within (positionToleranceCm, angleToleranceDeg), and exports
    ///   a structured StudyTrialLog JSON compatible with user_study/evaluate.py.
    /// </summary>
    public class StudyManager : MonoBehaviour
    {
        [Header("Study Configuration")]
        public StudyCondition condition = StudyCondition.VR;
        public string sceneKey = "ruin";
        public string participantId = "P01";
        public StudyTaskKind activeTask = StudyTaskKind.Task2_GuidedPath;

        [Header("Ground-Truth Targets")]
        public TextAsset task1TargetJson;
        public Texture2D task1ReferenceImage;
        public TextAsset task2TargetJson;

        [Header("Task 2 Green Lock-In Tolerance")]
        [Tooltip("Maximum Euclidean distance (cm) for a target camera to turn green.")]
        public float positionToleranceCm = 5.0f;
        [Tooltip("Maximum 3D view-direction error (deg) for a target camera to turn green.")]
        public float angleToleranceDeg = 3.0f;

        [Header("References")]
        public CameraPathTool cameraTool;
        public Transform trackedUserTransform;
        public TMP_FontAsset font;

        public IReadOnlyList<TargetCameraGhost> Ghosts => ghosts;
        public IReadOnlyList<TargetEvaluation> Evaluations => evaluations;
        public TargetPathFile ActiveTargetPath => activeTask == StudyTaskKind.Task1_SingleFraming ? task1Data : task2Data;
        public int TargetCount => ActiveTargetPath?.cameras?.Length ?? 0;
        public int MatchedCount => evaluations.Count(e => e.isMatched);
        public bool AllTargetsMatched => TargetCount > 0 && MatchedCount == TargetCount;
        public bool TrialRunning { get; private set; }
        public float ElapsedSeconds => TrialRunning ? Time.time - trialStartTime : frozenElapsedSeconds;
        public string LastSubmittedPath { get; private set; }
        public StudyTrialLog LastSubmittedLog { get; private set; }

        /// <summary>Optional active camera index set by Desktop selection/Enter-Camera so only that target's frame renders in the viewfinder.</summary>
        public int FocusedCameraIndex { get; set; } = -1;

        public event Action OnTaskOrStateChanged;

        TargetPathFile task1Data;
        TargetPathFile task2Data;
        readonly List<TargetCameraGhost> ghosts = new();
        readonly List<TargetEvaluation> evaluations = new();
        GameObject ghostsRoot;
        LineRenderer targetSpline;
        Material targetSplineMat;

        float trialStartTime;
        float frozenElapsedSeconds;
        string startedUtc;
        Vector3 lastTrackedPos;
        bool hasLastTrackedPos;
        float locomotionDistanceM;
        int cameraPlacements;
        int cameraEdits;
        int undoCount;
        int enterCameraCount;
        readonly HashSet<PathCamera> currentlyGrabbed = new();

        void Awake()
        {
            if (cameraTool == null) cameraTool = FindFirstObjectByType<CameraPathTool>();
            if (cameraTool != null) cameraTool.loadOnStart = false;
            LoadTargetsFromAssets();
        }

        void OnEnable()
        {
            if (cameraTool != null) cameraTool.OnCamerasChanged += HandleCamerasChanged;
        }

        void OnDisable()
        {
            if (cameraTool != null) cameraTool.OnCamerasChanged -= HandleCamerasChanged;
        }

        void Start()
        {
            ApplyTask(activeTask, clearCameras: true, startTimer: true);
        }

        public void LoadTargetsFromAssets()
        {
            task1Data = ParseTarget(task1TargetJson);
            task2Data = ParseTarget(task2TargetJson);
        }

        static TargetPathFile ParseTarget(TextAsset asset)
        {
            if (asset == null || string.IsNullOrWhiteSpace(asset.text)) return null;
            return JsonUtility.FromJson<TargetPathFile>(asset.text);
        }

        public void SetTask(StudyTaskKind task) => ApplyTask(task, clearCameras: true, startTimer: true);

        public void ResetTrial() => ApplyTask(activeTask, clearCameras: true, startTimer: true);

        public void ApplyTask(StudyTaskKind task, bool clearCameras, bool startTimer)
        {
            activeTask = task;
            LoadTargetsFromAssets();

            if (clearCameras && cameraTool != null)
                cameraTool.Clear();

            RebuildTargetVisuals();

            cameraPlacements = 0;
            cameraEdits = 0;
            undoCount = 0;
            enterCameraCount = 0;
            locomotionDistanceM = 0f;
            hasLastTrackedPos = false;
            currentlyGrabbed.Clear();
            LastSubmittedLog = null;

            if (startTimer)
            {
                trialStartTime = Time.time;
                frozenElapsedSeconds = 0f;
                startedUtc = DateTime.UtcNow.ToString("o");
                TrialRunning = true;
            }
            else
            {
                TrialRunning = false;
            }

            EvaluateNow();
            OnTaskOrStateChanged?.Invoke();
        }

        public void NotifyCameraPlacement() => cameraPlacements++;
        public void NotifyCameraEdit() => cameraEdits++;
        public void NotifyUndo() => undoCount++;
        public void NotifyEnterCamera() => enterCameraCount++;

        void HandleCamerasChanged()
        {
            if (cameraTool != null)
            {
                bool showBrackets = activeTask == StudyTaskKind.Task2_GuidedPath;
                foreach (var cam in cameraTool.Cameras)
                    TargetCameraGhost.EnsureViewfinderBrackets(cam, showBrackets);
            }
            EvaluateNow();
            OnTaskOrStateChanged?.Invoke();
        }

        void RebuildTargetVisuals()
        {
            if (ghostsRoot != null) MiniatureCameraProxy.SafeDestroy(ghostsRoot);
            ghosts.Clear();
            targetSpline = null;

            if (activeTask != StudyTaskKind.Task2_GuidedPath) return;
            var data = task2Data;
            if (data?.cameras == null || data.cameras.Length == 0) return;

            ghostsRoot = new GameObject("Study Target Ghosts");
            ghostsRoot.transform.SetParent(transform, false);

            for (int i = 0; i < data.cameras.Length; i++)
            {
                var c = data.cameras[i];
                var ghost = TargetCameraGhost.Create(ghostsRoot.transform, i + 1, c.position, c.rotation, font);
                ghosts.Add(ghost);
            }

            if (data.cameras.Length >= 2)
            {
                var splineGo = new GameObject("Target Path Spline");
                splineGo.transform.SetParent(ghostsRoot.transform, false);
                targetSpline = splineGo.AddComponent<LineRenderer>();
                targetSpline.useWorldSpace = true;
                targetSpline.widthMultiplier = 0.012f;
                targetSpline.shadowCastingMode = ShadowCastingMode.Off;
                targetSpline.receiveShadows = false;
                if (targetSplineMat == null)
                {
                    targetSplineMat = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                    VRJumpTool.ConfigureTranslucentUrp(targetSplineMat, new Color(1f, 0.2f, 0.22f, 0.65f));
                }
                targetSpline.sharedMaterial = targetSplineMat;

                var pts = data.cameras.Select(c => c.position).ToList();
                const int samples = 20;
                int total = (pts.Count - 1) * samples + 1;
                targetSpline.positionCount = total;
                for (int i = 0; i < total; i++)
                    targetSpline.SetPosition(i, CameraPathTool.CatmullRom(pts, (float)i / samples));
            }
        }

        void Update()
        {
            // Track user travel distance during active trials.
            if (TrialRunning && trackedUserTransform != null)
            {
                Vector3 p = trackedUserTransform.position;
                if (hasLastTrackedPos)
                {
                    float d = Vector3.Distance(p, lastTrackedPos);
                    if (d < 5f) locomotionDistanceM += d; // ignore teleports/resets
                }
                lastTrackedPos = p;
                hasLastTrackedPos = true;
            }

            // Track VR camera grabs & held camera viewfinder brackets.
            if (cameraTool != null)
            {
                bool showBrackets = activeTask == StudyTaskKind.Task2_GuidedPath;
                if (cameraTool.HeldCamera != null)
                    TargetCameraGhost.EnsureViewfinderBrackets(cameraTool.HeldCamera, showBrackets);

                foreach (var cam in cameraTool.Cameras)
                {
                    if (cam == null) continue;
                    bool grabbed = cam.IsGrabbed;
                    if (grabbed && !currentlyGrabbed.Contains(cam))
                    {
                        currentlyGrabbed.Add(cam);
                        cameraEdits++;
                    }
                    else if (!grabbed && currentlyGrabbed.Contains(cam))
                    {
                        currentlyGrabbed.Remove(cam);
                    }
                }
            }

            EvaluateNow();
        }

        /// <summary>
        /// Evaluates every target against the user's corresponding camera (including a held VR camera
        /// so targets turn green live in the user's hand before release). Safe in EditMode too.
        /// </summary>
        public void EvaluateNow()
        {
            evaluations.Clear();
            var data = ActiveTargetPath;
            if (data?.cameras == null || data.cameras.Length == 0) return;

            var placed = cameraTool != null ? cameraTool.Cameras : Array.Empty<PathCamera>();
            var held = cameraTool != null ? cameraTool.HeldCamera : null;

            // Determine which single target (if any) is currently being actively aligned.
            int activeTargetIdx = FocusedCameraIndex;
            if (activeTargetIdx < 0)
            {
                for (int i = 0; i < placed.Count; i++)
                {
                    if (placed[i] != null && placed[i].IsGrabbed) { activeTargetIdx = i; break; }
                }
            }
            if (activeTargetIdx < 0 && held != null)
                activeTargetIdx = placed.Count;

            int nextUnplacedIdx = placed.Count < data.cameras.Length ? placed.Count : -1;

            for (int i = 0; i < data.cameras.Length; i++)
            {
                var target = data.cameras[i];
                PathCamera candidate = null;
                if (i < placed.Count) candidate = placed[i];
                else if (i == placed.Count && held != null) candidate = held;

                TargetEvaluation eval;
                if (candidate != null)
                {
                    eval = StudyPoseMath.EvaluatePose(
                        i + 1,
                        candidate.transform.position, candidate.transform.rotation,
                        target.position, target.rotation,
                        positionToleranceCm, angleToleranceDeg);
                }
                else
                {
                    eval = new TargetEvaluation
                    {
                        targetIndex = i + 1,
                        hasSubmission = false,
                        isMatched = false,
                        posErrCm = -1f,
                        angleErrDeg = -1f,
                        yawErrDeg = -1f,
                        pitchErrDeg = -1f
                    };
                }
                evaluations.Add(eval);

                if (i < ghosts.Count && ghosts[i] != null)
                {
                    ghosts[i].SetMatched(eval.isMatched);
                    ghosts[i].SetHighlighted(i == activeTargetIdx || (activeTargetIdx < 0 && i == nextUnplacedIdx));
                    // Inside viewfinders, show only the currently aligned target's rectangle to avoid background clutter;
                    // if no specific camera is focused/held, keep all rectangles visible in viewfinders.
                    bool showInViewfinder = activeTargetIdx < 0 || activeTargetIdx >= ghosts.Count || i == activeTargetIdx;
                    ghosts[i].SetViewfinderVisible(showInViewfinder);
                }
            }

            if (targetSpline != null && targetSplineMat != null)
            {
                Color c = AllTargetsMatched
                    ? new Color(0.14f, 0.94f, 0.44f, 0.72f)
                    : new Color(1.00f, 0.22f, 0.22f, 0.65f);
                targetSplineMat.SetColor("_BaseColor", c);
                targetSplineMat.color = c;
            }
        }

        /// <summary>Stops the trial timer, computes final metrics, and writes the StudyTrialLog JSON.</summary>
        public StudyTrialLog SubmitTrial()
        {
            EvaluateNow();
            if (TrialRunning)
            {
                frozenElapsedSeconds = Time.time - trialStartTime;
                TrialRunning = false;
            }

            var placed = cameraTool != null ? cameraTool.Cameras : Array.Empty<PathCamera>();
            var valid = evaluations.Where(e => e.hasSubmission).ToList();

            var log = new StudyTrialLog
            {
                participantId = participantId,
                condition = condition.ToString(),
                sceneKey = sceneKey,
                task = activeTask.ToString(),
                startedUtc = startedUtc ?? DateTime.UtcNow.ToString("o"),
                submittedUtc = DateTime.UtcNow.ToString("o"),
                durationSeconds = frozenElapsedSeconds,
                positionToleranceCm = positionToleranceCm,
                angleToleranceDeg = angleToleranceDeg,
                allTargetsMatched = AllTargetsMatched,
                matchedCount = MatchedCount,
                targetCount = TargetCount,
                cameraPlacements = cameraPlacements,
                cameraEdits = cameraEdits,
                undoCount = undoCount,
                enterCameraCount = enterCameraCount,
                locomotionDistanceM = locomotionDistanceM,
                meanPosErrCm = valid.Count > 0 ? valid.Average(e => e.posErrCm) : -1f,
                meanAngleErrDeg = valid.Count > 0 ? valid.Average(e => e.angleErrDeg) : -1f,
                maxPosErrCm = valid.Count > 0 ? valid.Max(e => e.posErrCm) : -1f,
                maxAngleErrDeg = valid.Count > 0 ? valid.Max(e => e.angleErrDeg) : -1f,
                perTarget = evaluations.ToArray(),
                cameras = placed.Select(c => new CameraPathTool.SavedCamera(c.transform.position, c.transform.rotation)).ToArray()
            };

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string fileName = $"{condition.ToString().ToLowerInvariant()}_{sceneKey}_{activeTask}_{stamp}.json";
            string dir = Path.Combine(Application.persistentDataPath, "UserStudy", participantId);
            Directory.CreateDirectory(dir);
            string fullPath = Path.Combine(dir, fileName);
            string json = JsonUtility.ToJson(log, true);
            File.WriteAllText(fullPath, json);

            LastSubmittedPath = fullPath;
            LastSubmittedLog = log;
            Debug.Log($"[User Study] Submitted {fileName} | time={log.durationSeconds:F1}s | matched={log.matchedCount}/{log.targetCount} | meanPos={log.meanPosErrCm:F2}cm | meanAng={log.meanAngleErrDeg:F2}deg -> {fullPath}");

            OnTaskOrStateChanged?.Invoke();
            return log;
        }

        void OnDestroy()
        {
            MiniatureCameraProxy.SafeDestroy(targetSplineMat);
        }
    }
}
