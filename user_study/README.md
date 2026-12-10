# VR World Director — User Study (VR vs. Desktop)

Independent module containing the experiment design, session protocol, ground-truth target paths, raw participant logs, and offline evaluation scripts for comparing **VR (Samsung Galaxy XR, hands-only)** against the **Desktop (mouse + keyboard)** camera-path editor.

## Layout

```text
user_study/
├── README.md                    # This file (overview & workflow)
├── PROTOCOL.md                  # Full experiment protocol, counterbalancing & questionnaires
├── evaluate.py                  # Computes 5-DoF pose errors & summary stats from Unity JSONs
├── targets/                     # Ground-truth JSONs & Task 1 reference PNGs (Ruin & Plaza)
├── screenshots/                 # Rendered Unity screenshots of Desktop & VR study views
└── results/                     # Participant runs: results/<participant_id>/<condition>/<task>/
```

### Independent Unity Study Module

All Unity study scripts, data, and scenes live independently from the main app:

- `unity/vr-director/Assets/VRDirector/UserStudy/Runtime/` — `StudyModels.cs`, `TargetCameraGhost.cs`, `StudyManager.cs`, `VRStudyPanel.cs`, `DesktopDirectorController.cs`, `DesktopStudyHUD.cs`
- `unity/vr-director/Assets/VRDirector/UserStudy/Editor/` — `UserStudySceneBuilder.cs`, `UserStudyScreenshotCapture.cs`
- `unity/vr-director/Assets/VRDirector/UserStudy/Data/` — `ruin_task1.json`, `ruin_task1_ref.png`, `ruin_task2.json`, `plaza_task1.json`, `plaza_task1_ref.png`, `plaza_task2.json`
- `unity/vr-director/Assets/Scenes/UserStudy/` — 4 independent ready-to-run scenes:
  - `Study-VR-Ruin.unity` & `Study-VR-Plaza.unity`
  - `Study-Desktop-Ruin.unity` & `Study-Desktop-Plaza.unity`

Unity menu shortcuts:
- **VR Director → User Study → Build All Study Scenes & Targets**
- **VR Director → User Study → Capture All Study Screenshots**

## Experiment Summary

- **Design:** Within-subjects (`N = 12–16`), counterbalanced across **interface order** (VR first vs. Desktop first) and **scene** (`Puffin-RuinMesh` vs. `Puffin-PlazaMesh`) in a 2×2 Latin square.
- **Desktop Baseline:** Built inside `unity/vr-director/Assets/VRDirector/UserStudy/` reusing `CameraPathTool` and `ShotRenderer` for strict backend parity.
- **Camera DoF:** 5-DoF (`position` + `yaw` + `pitch`), matching the app's fixed `60°` vertical FoV (`16:9`) and level horizon (`roll = 0°`).

### Tasks

1. **Task 1 — Single-Camera Shot Reproduction (Framing from Reference Image)**
   - **Goal:** Given a static reference photograph captured from a hidden ground-truth pose, place **1 camera** to match its framing as closely as possible.
   - **Visual cue:** Reference image only (no 3D ghost in the scene).
   - **Tests:** Spatial estimation, parallax alignment, and framing precision from visual reference.

2. **Task 2 — Guided Multi-Camera Path Fitting (Translucent Red → Green Ghost Matching)**
   - **Goal:** A pre-authored ground-truth camera path (e.g., 4–5 numbered cameras + spline) is displayed in the scene in **translucent red**. For each numbered target camera, the participant places and aligns their own camera to match both **position** and **orientation**.
   - **Visual cues:**
     - **Position:** Translucent red camera body + base + camera number (`1, 2, 3…`), with **no collider** so it never blocks grabbing.
     - **Orientation:** Red frustum cone ending in a **red alignment rectangle** in front of the lens — visible both in 3D space **and** inside the camera viewfinder (VR preview screen & Desktop camera view). Aligning the rectangle to the viewport border constrains all 5 DoF visually (yaw/pitch shift it, depth scales it, lateral offset skews it).
     - **Lock-in feedback:** Each target camera turns **translucent green** once the matching user camera is within tolerance (default `5 cm` position & `3°` view angle), measuring time to reach a fixed precision bar while still logging exact residual pose error.
     - **Path continuity:** Translucent red spline showing the sequence order `1 → 2 → … → K`.
   - **Tests:** 3D navigation, elevation changes, and 5-DoF pose matching speed across a full multi-keyframe trajectory.

## Workflow

1. **Author ground-truth targets** directly in VR (or Desktop) using the normal camera tool → click *Save* (`camera_path_<scene>.json`) → copy into `user_study/targets/` (e.g., `task1_A.json`, `task2_A.json`). For Task 1, also render 1 frame as the reference PNG.
2. **Run sessions** following `PROTOCOL.md` and save each participant's exported JSON + timing log under `user_study/results/<PID>/<vr|desktop>/`.
3. **Evaluate** any trial or full study folder:

```bash
# Evaluate a participant's camera path against a ground-truth target
python3 user_study/evaluate.py \
  --target user_study/targets/task2_A.json \
  --submission user_study/results/P01/vr/task2_camera_path.json \
  --json-out user_study/results/P01/vr/task2_metrics.json
```
