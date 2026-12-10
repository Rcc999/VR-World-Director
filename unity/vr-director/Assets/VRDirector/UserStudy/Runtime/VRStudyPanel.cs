using MixedReality.Toolkit.UX;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Rendering;

namespace VRDirector.UserStudy
{
    /// <summary>
    /// World-space VR Study Board for Study-VR-Ruin and Study-VR-Plaza:
    /// - Shows active task (Task 1 Reference Framing vs. Task 2 Guided Red->Green Path),
    ///   live timer, matched progress (e.g. "2 / 4 MATCHED"), and MRTK PressableButtons
    ///   (Switch Task, Reset Trial, Submit Trial).
    /// - In Task 1, automatically displays the high-resolution Target Reference Image above
    ///   the controls so the VR participant can compare framing directly in 3D space.
    /// </summary>
    public class VRStudyPanel : MonoBehaviour
    {
        public StudyManager study;
        public XROrigin origin;
        public TMP_FontAsset font;
        public Material backgroundMaterial;
        public Material imageMaterial;
        public PressableButton switchTaskButton;
        public PressableButton resetTrialButton;
        public PressableButton submitButton;

        GameObject referenceQuad;
        Renderer referenceRenderer;
        TextMeshPro headerText;
        TextMeshPro statusText;
        TextMeshPro detailText;
        float submittedNoticeUntil = -1f;

        void Awake()
        {
            if (study == null) study = FindFirstObjectByType<StudyManager>();
            if (origin == null) origin = FindFirstObjectByType<XROrigin>();
            BuildVisuals();

            if (switchTaskButton != null)
            {
                switchTaskButton.OnClicked.AddListener(() =>
                {
                    if (study == null) return;
                    var next = study.activeTask == StudyTaskKind.Task1_SingleFraming
                        ? StudyTaskKind.Task2_GuidedPath
                        : StudyTaskKind.Task1_SingleFraming;
                    study.SetTask(next);
                });
            }
            if (resetTrialButton != null)
            {
                resetTrialButton.OnClicked.AddListener(() => study?.ResetTrial());
            }
            if (submitButton != null)
            {
                submitButton.OnClicked.AddListener(() =>
                {
                    study?.SubmitTrial();
                    submittedNoticeUntil = Time.time + 3f;
                });
            }
        }

        void Start()
        {
            RefreshDisplay();
        }

        void Update()
        {
            RefreshDisplay();
        }

        public void BuildVisuals()
        {
            if (headerText != null) return;

            var bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bg.name = "Board Backing";
            MiniatureCameraProxy.SafeDestroy(bg.GetComponent<Collider>());
            bg.transform.SetParent(transform, false);
            bg.transform.localPosition = new Vector3(0f, 0.04f, 0.012f);
            bg.transform.localScale = new Vector3(0.66f, 0.44f, 1f);
            var bgMat = backgroundMaterial != null
                ? new Material(backgroundMaterial)
                : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            VRJumpTool.ConfigureTranslucentUrp(bgMat, new Color(0.05f, 0.06f, 0.09f, 0.88f));
            bg.GetComponent<Renderer>().sharedMaterial = bgMat;
            bg.layer = gameObject.layer;

            // Task 1 Reference Image quad hovering cleanly above the header.
            referenceQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            referenceQuad.name = "Task 1 Reference Photo";
            MiniatureCameraProxy.SafeDestroy(referenceQuad.GetComponent<Collider>());
            referenceQuad.transform.SetParent(transform, false);
            referenceQuad.transform.localPosition = new Vector3(0f, 0.47f, 0.004f);
            referenceQuad.transform.localScale = new Vector3(0.64f, 0.64f / PathCamera.Aspect, 1f);
            referenceRenderer = referenceQuad.GetComponent<Renderer>();
            var imgMat = imageMaterial != null
                ? new Material(imageMaterial)
                : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            imgMat.color = Color.white;
            referenceRenderer.sharedMaterial = imgMat;
            referenceQuad.layer = gameObject.layer;

            // Subtle white border behind reference photo.
            var border = GameObject.CreatePrimitive(PrimitiveType.Quad);
            border.name = "Ref Border";
            MiniatureCameraProxy.SafeDestroy(border.GetComponent<Collider>());
            border.transform.SetParent(referenceQuad.transform, false);
            border.transform.localPosition = new Vector3(0f, 0f, 0.004f);
            border.transform.localScale = new Vector3(1.03f, 1.05f, 1f);
            var borderMat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { color = new Color(0.25f, 0.68f, 1f) };
            border.GetComponent<Renderer>().sharedMaterial = borderMat;
            border.layer = gameObject.layer;

            headerText = CreateLabel("Header", new Vector3(0f, 0.19f, 0f), 0.24f, FontStyles.Bold, new Color(0.45f, 0.85f, 1f), 0.60f, 0.06f);
            statusText = CreateLabel("Status", new Vector3(0f, 0.11f, 0f), 0.22f, FontStyles.Bold, Color.white, 0.60f, 0.07f);
            detailText = CreateLabel("Detail", new Vector3(0f, 0.02f, 0f), 0.15f, FontStyles.Normal, new Color(0.84f, 0.88f, 0.94f), 0.60f, 0.10f);
        }

        TextMeshPro CreateLabel(string name, Vector3 pos, float size, FontStyles style, Color color, float w, float h)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = pos;
            go.layer = gameObject.layer;
            var tmp = go.AddComponent<TextMeshPro>();
            if (font != null) tmp.font = font;
            tmp.fontSize = size;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.rectTransform.sizeDelta = new Vector2(w, h);
            return tmp;
        }

        public void RefreshDisplay()
        {
            if (study == null) return;
            if (headerText == null) BuildVisuals();

            bool isTask1 = study.activeTask == StudyTaskKind.Task1_SingleFraming;
            string taskTitle = isTask1 ? "TASK 1  ·  REFERENCE FRAMING (1 CAM)" : "TASK 2  ·  GUIDED PATH FITTING";
            headerText.text = $"USER STUDY (VR · {study.sceneKey.ToUpperInvariant()})\n{taskTitle}";

            int min = Mathf.FloorToInt(study.ElapsedSeconds / 60f);
            float sec = study.ElapsedSeconds - min * 60f;
            string timer = $"{min:00}:{sec:00.0}";

            if (Time.time < submittedNoticeUntil && study.LastSubmittedLog != null)
            {
                statusText.color = new Color(0.20f, 0.96f, 0.50f);
                statusText.text = $"SUBMITTED  ({timer})";
            }
            else if (isTask1)
            {
                int placed = study.cameraTool != null ? study.cameraTool.Cameras.Count : 0;
                statusText.color = placed >= 1 ? new Color(0.45f, 0.92f, 1f) : Color.white;
                statusText.text = $"TIME {timer}   |   CAMERAS: {placed} / 1";
            }
            else
            {
                bool allOk = study.AllTargetsMatched;
                statusText.color = allOk ? new Color(0.20f, 0.96f, 0.50f) : new Color(1f, 0.45f, 0.42f);
                statusText.text = $"TIME {timer}   |   MATCHED: {study.MatchedCount} / {study.TargetCount}";
            }

            if (isTask1)
            {
                detailText.text = "Match the reference photo above with 1 camera.\nUse left-palm menu: New camera -> aim -> pinch.";
            }
            else
            {
                detailText.text = $"Align cameras 1..{study.TargetCount} to red ghosts & viewfinder\nrectangle until green (< {study.positionToleranceCm:F0} cm, < {study.angleToleranceDeg:F0} deg).";
            }

            if (referenceQuad != null)
            {
                referenceQuad.SetActive(isTask1 && study.task1ReferenceImage != null);
                if (isTask1 && study.task1ReferenceImage != null && referenceRenderer != null)
                    referenceRenderer.sharedMaterial.mainTexture = study.task1ReferenceImage;
            }

            if (switchTaskButton != null)
                PathMenu.SetLabel(switchTaskButton, isTask1 ? "Go to Task 2" : "Go to Task 1");
        }
    }
}
