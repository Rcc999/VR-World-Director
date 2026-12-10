# User Study Protocol: VR vs. Desktop Camera-Path Authoring

## 1. Research Question & Hypotheses

- **RQ:** Does authoring camera poses and paths inside a 1:1 VR world improve speed, spatial accuracy, and perceived usability compared to a standard 3D desktop editor?
- **H1 (Speed):** VR reduces task completion time for both single-shot framing (Task 1) and multi-keyframe 3D path fitting (Task 2).
- **H2 (Accuracy):** VR achieves comparable or lower 5-DoF pose error (position + orientation) on multi-keyframe 3D paths, while Desktop may rival or beat VR on fine single-camera micro-adjustments.
- **H3 (Usability & Workload):** VR achieves higher SUS scores and lower cognitive workload (NASA-TLX Mental Demand), while Physical Demand may be higher due to hands-only interaction.

---

## 2. Counterbalancing (2×2 Latin Square)

Use the two Puffin mesh worlds — **Ruin (`Puffin-RuinMesh`)** and **Plaza (`Puffin-PlazaMesh`)** — as matched scenes so participants never repeat the exact same camera positions across VR and Desktop. Target `N = 12` or `16` participants (equal count per group):

| Group | Condition 1 | Condition 2 |
|---|---|---|
| **G1** | VR — Ruin | Desktop — Plaza |
| **G2** | VR — Plaza | Desktop — Ruin |
| **G3** | Desktop — Ruin | VR — Plaza |
| **G4** | Desktop — Plaza | VR — Ruin |

---

## 3. Task Specifications

### Task 1: Single-Camera Target Shot Reproduction (1 Camera)
- **Setup:** Participant starts at the scene origin. A reference still image (rendered from ground-truth pose $T^*$) is shown on a reference panel (in VR and on Desktop). No 3D ghost is shown.
- **Instruction:** *"Place **one** camera so that its view matches the reference image as closely as possible. You may move around and adjust the camera as much as you like. Press Submit/Save when satisfied."*
- **Ruin vs. Plaza:** Pick one ground-truth shot per scene inside the well-reconstructed region, with clear foreground + background depth cues (so parallax constrains 3D position, not just orientation).

### Task 2: Guided Multi-Camera Path Fitting (Translucent Red → Green Ghosts)
- **Setup:** A pre-authored ground-truth path of $K$ cameras (recommended $K = 4$ or $5$, spanning low, eye-level, and elevated viewpoints inside the clean reconstructed area of Ruin / Plaza) is displayed in the scene in **translucent red**:
  - Translucent red camera body + lens + index label (`1..K`), **no collider** (never blocks grabbing).
  - Translucent red spline connecting `1 → 2 → … → K`.
  - Red frustum cone ending in a **red alignment rectangle** in front of each target lens — visible both in 3D space **and** inside the camera viewfinder (VR preview screen & Desktop camera view).
- **Lock-in feedback:** When the participant's corresponding camera is within tolerance (**`5 cm` position error AND `3°` view-direction error**, configurable), that target ghost turns **translucent green**. Exact residual pose error is still logged for analysis, and the trial completes once all $K$ targets are green (or when the user presses Submit).
- **Instruction:** *"Reproduce the red camera path in order (1 to K). Place one camera at each red target, matching both its position (camera body) and its orientation (aligning the red rectangle in the viewfinder) until it turns green."*

---

## 4. Session Timeline (~30 min per Participant)

1. **Welcome & Pre-Study Form (3 min)**
   - Consent + participant ID (`P01`, `P02`, …).
   - Background ratings (1–5): prior VR experience, prior 3D software experience (Unity/Blender/CAD), prior photography/video framing experience.
2. **Condition 1 — Guided Onboarding (4 min)**
   - Practice scene (not scored): move, turn, elevate (VR Jump/Fall or Desktop Q/E), place a camera, edit/reposition it, preview/enter camera, undo.
   - Start timed trials only once the participant can perform every basic action comfortably.
3. **Condition 1 — Timed Trials (8–10 min)**
   - **Task 1** (1 camera, reference image) → save/export.
   - **Task 2** ($K$ cameras, translucent red path) → save/export.
4. **Condition 1 — Subjective Questionnaire (3 min)**
   - SUS (10 items, 1–5) + Raw NASA-TLX (6 items, 0–100).
5. **Condition 2 — Guided Onboarding (4 min) → Task 1 & Task 2 (8–10 min) → SUS & NASA-TLX (3 min)**
6. **Post-Study Exit Questions (2 min)**
   - Overall preference (VR / Desktop / No preference).
   - Preference specifically for Task 1 (single-shot framing) vs. Task 2 (multi-camera 3D path).
   - Open questions: *"What felt easiest in each interface?"* and *"What felt hardest or most tiring?"*

---

## 5. Metrics & Statistical Analysis

### Objective Metrics (computed by `evaluate.py`)
- **Completion time** (seconds) per task.
- **Position error** $\Delta p = \|p_i - p_i^*\|_2$ (cm) — per camera and path mean/max.
- **Orientation error** $\Delta\theta = \arccos(\text{clip}(f_i \cdot f_i^*, -1, 1))$ (degrees), where $f = q \cdot (0,0,1)$ is the camera forward direction (plus separate **yaw** and **pitch** error decomposition).
- **Trajectory error (Task 2):** Mean/max Euclidean & angular deviation along the resampled Catmull-Rom + SLERP curve (captures whether errors compound along the path).
- **Interaction count:** Number of edits/grabs, undos, and total locomotion distance (logged by Unity).
- **Visual framing similarity (Task 1, optional):** SSIM / LPIPS between the participant's rendered frame and the ground-truth reference PNG.

### Subjective Metrics
- **SUS score** (0–100) per condition.
- **Raw NASA-TLX** (overall + all 6 subscales, highlighting Mental vs. Physical Demand).
- **Preference & qualitative themes.**

### Statistical Tests
- Paired comparisons (VR vs. Desktop) per metric: **Shapiro-Wilk** normality test on paired differences → **paired t-test** (if normal) or **Wilcoxon signed-rank test** (if non-normal), reporting effect size ($d$ or $r$), median/IQR, and mean/SD.
