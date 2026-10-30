# Puffin-World → 3D worlds for VR

Everything we tried to turn a Puffin-World run (one photo or prompt) into a world you can stand
in on the Galaxy XR, what each method does, and how it turned out. Commands run from `server/`.

## What Puffin gives us

A *run* is a short camera path from the seed image (Puffin drifts on long paths, so every run
starts again from the seed). Per run, `raw.npz` holds, for each generated view:

| Output | Used for |
|---|---|
| RGB image, 640 × 640 | colors / textures of every representation |
| depth map (same scale across a run's chunks) | 3D position of every pixel |
| camera pose along the path | where each view was taken |
| camera estimate of the seed (roll, pitch, vertical FOV) | projection (FOV) and leveling (pitch = gravity) |

The fusion json (`scene_dense.json`, or `scene.json` from the generation-server branch) holds
the scale to meters (seed camera 1.5 m above a RANSAC floor) and every camera in Unity
coordinates. **Every world below uses Puffin's images, depth and gravity / FOV**; the latitude
field is the same gravity per pixel, so leveling needs nothing more.

Runs we have (`data/vrwd_scenes/`, git-ignored, ~1.5 GB):

| Folder | Runs | Notes |
|---|---|---|
| `v2/{indoor,text,outdoor}` | left + right turns (±105°, 22 views each) + a walk (15) | the *Wide* / *Mesh* worlds |
| `v3/{plaza3d,indoor3d}` | + sideways slides and orbits (7 runs, ~120 views) | for 3DGS; ~3 h each on an A100 |
| `re10k_living-puffin` | turns + walk from a RealEstate10K living-room frame | from a teammate |

## The representations, in the order we tried them

| # | World (Unity scene) | Method | Code | Result |
|---|---|---|---|---|
| 1 | `Puffin-<Name>` | upstream fusion: 512³ voxel average, 1M points | Puffin | pixelated |
| 2 | `Puffin-<Name>Wide` | **dense points**: every pixel, no voxel averaging, 9M points | `dense_fuse.py`, `scenes_dense.patch` | denser, still squares; doubled objects, specks |
| 3 | `Puffin-<Name>` (splat) | **points → round Gaussians** (size = gap to neighbors) | `../splat_gaussians/points_to_gaussians.py` | smooth but soft |
| 4 | — | **3DGS trained on turn-only views** (Brush) | `to_3dgs_dataset.py` | streaks: no parallax → needle Gaussians |
| 5 | `Puffin-<Name>Mesh` | **textured depth meshes** + 360° dome | `depth_mesh.py` | **sharpest**; holes and smears off the start spot |
| 6 | `Puffin-<Name>3D` | **depth-guided 3DGS** on parallax runs (gsplat, Euler) | `train_3dgs.py` | near-perfect within ~0.5 m of the start, streaks beyond |
| 7 | `Puffin-<Name>Hybrid` | flat Gaussians on the mesh surfaces + round ones for gaps | `hybrid_gaussians.py` | not much better than 5 |
| 8 | mesh + `gaps.ply` | mesh + the dense points the mesh does not cover | `mesh_gaps.py` | specks; dropped |
| 9 | `Puffin-RuinPoisson` | **Poisson surface** from the point cloud, vertex colors | `points_to_mesh.py` | one clean surface, but soft colors |
| 10 | `Puffin-RuinPoissonTex` | **Poisson surface textured with Puffin's views** | `texture_poisson.py` | clean geometry + Puffin's pixels |

### 2. Dense points
Upstream fusion averages into a 512³ grid, caps 1M points per run and skips views. With only
640 px views every pixel counts, so we turn that off (`voxel_res 0`, 3M points per run, every view).
```bash
.venv/bin/python -m puffin_fusion.dense_fuse ../data/vrwd_scenes/v2/outdoor --out ../data/vrwd_scenes/dense/Ruin.ply
```
On Euler, the same via the patched `generation/scenes.py` (`--voxel_res 0 --max_points 3000000 --max_stride 1`).

### 5. Textured depth meshes (best look from the start spot)
Each kept view's depth map becomes a triangle grid (every 2nd pixel) textured with the view's image:
every 20° of the turns, middle 80 % of each view (overlap hides seams); triangles across a depth
jump > 15 % are cut and a backdrop patch at the background depth fills behind them; sky on a
shell at 150 m; a 360° dome at 170 m painted from all views (gaps: blurred sky / ground colors).
Same scale and frame as the dense cloud (≈ 2 cm apart). ~1.8M triangles.
```bash
.venv/bin/python -m puffin_fusion.depth_mesh ../data/vrwd_scenes/v2/outdoor ../data/vrwd_scenes/v2/outdoor/scene_dense.json \
    --out ../unity/vr-director/Assets/Meshes/Puffin/RuinMesh          # --upscale: 4x Real-ESRGAN textures
```

### 6. Depth-guided 3DGS (Euler)
Runs with **parallax** first (patch: `--runs left right strafe_l strafe_r orbit_l orbit_r walk`),
then gsplat training on all ~120 views from the dense points + a sky shell, with an image loss,
a loss against Puffin's depth (keeps Gaussians on surfaces) and a penalty on needle shapes.
```bash
sbatch -J 3dgs-plaza puffin_fusion/train_3dgs.sbatch outputs/scenes/plaza3d --out outputs/splats/Plaza3D.ply
sbatch -J rcheck puffin_fusion/render_check.sbatch outputs/scenes/plaza3d outputs/splats/Plaza3D.ply   # novel views
```
The indoor splat matches Puffin's views almost exactly; but rendered from where you actually walk
(e.g. 3.7 m forward, turned 50°) gsplat shows the same streaks as Unity: **the limit is coverage**,
Puffin only generated views around the start spot. In Unity, Puffin splats import at Medium and
render at full resolution, without contribution culling, with an exact sort (the room's speed
settings drop and blur their many faint Gaussians).

### 9–10. Poisson surface from the point cloud (+ Puffin textures)
The point cloud as the only input: keep 40 m around the camera (far sky points crash Poisson), merge
points within 4 cm, remove outliers, estimate normals (facing the camera), Poisson reconstruction
(depth 10, single-threaded: Open3D's parallel Poisson can fail with "Failed to close loop"), cut the
5 % least-supported surface. Then every triangle takes the pixels of the Puffin view that sees it
best (visible = Puffin's depth agrees; best = most frontal and closest); 97 % of the ruin is covered,
the rest keeps vertex colors.
```bash
.venv/bin/python -m puffin_fusion.points_to_mesh ../data/vrwd_scenes/v2/outdoor/scene_unity_dense.ply \
    --out ../unity/vr-director/Assets/Meshes/Puffin/RuinPoisson/ruin.vcmesh
.venv/bin/python -m puffin_fusion.texture_poisson ../data/vrwd_scenes/v2/outdoor ../data/vrwd_scenes/v2/outdoor/scene_dense.json \
    ../unity/vr-director/Assets/Meshes/Puffin/RuinPoisson/ruin.vcmesh --out ../unity/vr-director/Assets/Meshes/Puffin/RuinPoissonTex
```
`.vcmesh` (positions, sRGB vertex colors, triangles) imports with `Editor/VcMeshImporter.cs` and draws
with `Shaders/VertexColorUnlit.shader`. The Poisson worlds have **no dome**: only what Puffin generated
is drawn, black elsewhere (e.g. the floor within ~2.5 m of the photo spot: no view looks lower than
~31°). A `world_state.txt` in a world's folder (`indoor`, `plaza`, `ruin`: same runs as
`Assets/WorldStates/`) adds the World state panel. All Puffin mesh / Poisson worlds follow its color
modes (photo / height / depth; `Shaders/TexturedUnlit.shader`, `VRDColorModes.hlsl`); in the editor,
press **C** in Play mode.

**Best result: textured Poisson.** Clean, consistent geometry with Puffin's pixels, and it runs on the
Galaxy XR (Gaussian worlds of 1M+ crash it; 9M-point clouds are too heavy).

## Real capture for comparison: the re10k living room

The same room also exists from the real video (COLMAP + Brush, a teammate's run in
`outputs/re10k_living-colmap_brush/`, git-ignored):

| World | From |
|---|---|
| `Puffin-Re10kLiving-ColmapBrushGS` | the trained Brush splat, 15 m radius (`splat_for_unity.py --radius 15`) |
| `Puffin-Re10kLiving-ColmapMesh` | real frames as textured meshes; depth rendered from the splat (`render_depths.py` on Euler, `colmap_mesh.py`), clipped at the floor (Brush puts the shiny floor's reflections below it) |
| `Puffin-Re10kLivingMesh`, `-PuffinGS`, `-Hybrid` | the Puffin run of that room (methods 5, 3, 7) |

## Into Unity

| Files | Menu (VR Director →) |
|---|---|
| `.ply` points in `Assets/PointClouds/Puffin/` | *Build Puffin World Scenes* |
| splat `.ply` + `.transform.json` in `server/outputs/puffin_splats/` | *Build Puffin Splat Worlds* |
| `.obj` + `.png` views, `.vcmesh`, `.ply` in `Assets/Meshes/Puffin/<Name>/` | *Build Puffin Mesh Worlds* |

Every menu puts its scenes in `Scenes/Puffin/` and in the build / Worlds menu. Mesh, Poisson and
splat worlds draw up to 1000 m (the sky shell is at 150 m).

## Euler notes

- `ls_polle` account; at most **2 GPUs per user**; jobs also wait when the group's CPU quota is full
  (`QOSGrpCpuLimit`: ask for 1 CPU, `scontrol update JobId=… NumCPUs=1`).
- Container `$SCRATCH/vrwd-puffin.sif`; gsplat in `$SCRATCH/gsplat_lib`, compiled for all Euler GPUs.
- `puffin_fusion/gpu_module.sbatch <module> <args>` runs any server module on one GPU.
- An A100 generates ~1.4 min per view; RTX Pro 6000 is faster but usually queued.

## Lessons

- Every representation shows the same Puffin content; the differences are **how the gaps between
  pixels and between views are drawn**. Meshes keep Puffin's pixels; points and Gaussians blur them.
- **Coverage is the hard limit**: anything Puffin did not generate (behind objects, up, a few
  meters away) cannot be recovered by any reconstruction, only invented (more Puffin runs, or a
  generative model).
- **Consistency is the second limit**: Puffin's views disagree a little (scale, edges, invented
  details), which shows up as doubled objects in points and as blur in trained splats.
- Ideas not yet tried: VGGT on Puffin's views (consistent depth before fusion), TSDF fusion,
  rendering the point cloud and refining it with a point-cloud-conditioned video model (GEN3C,
  ViewCrafter), and letting Puffin itself render the final shot along the camera path.
