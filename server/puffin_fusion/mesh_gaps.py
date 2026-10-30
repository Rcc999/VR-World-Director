"""Dense Puffin points that the textured meshes do not cover -> gaps.ply in the mesh folder.

The mesh worlds (depth_mesh.py) are sharp but leave holes: cut depth edges, seams between
views, places only the walk or another view saw. This keeps the dense cloud's points that
are farther than a small margin from every mesh surface, and writes them next to the
meshes; Build Puffin Mesh Worlds then adds them to the scene as points. Points ON the
surfaces are dropped, so they do not fight with the mesh (specks).

    python -m puffin_fusion.mesh_gaps ../data/vrwd_scenes/v2/outdoor \\
        ../data/vrwd_scenes/v2/outdoor/scene_dense.json ../data/vrwd_scenes/v2/outdoor/scene_unity_dense.ply \\
        --out ../unity/vr-director/Assets/Meshes/Puffin/RuinMesh/gaps.ply
"""
import argparse
import json
from pathlib import Path

import numpy as np
from scipy.spatial import cKDTree

from common.pointcloud import OPENCV_TO_UNITY, write_ply
from puffin_fusion.dense_fuse import load_reconstruction
from puffin_fusion.depth_mesh import aligned_depths
from splat_gaussians.points_to_gaussians import read_points


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('scene_dir')
    ap.add_argument('scene_json')
    ap.add_argument('points_ply')
    ap.add_argument('--out', required=True)
    ap.add_argument('--every', type=int, default=4, help='same views as depth_mesh.py')
    ap.add_argument('--keep_frac', type=float, default=0.8, help='same as depth_mesh.py')
    ap.add_argument('--margin', type=float, default=0.02, help='x distance from the seed camera, + 1 cm')
    ap.add_argument('--max_points', type=int, default=2_000_000)
    args = ap.parse_args()

    raw = np.load(Path(args.scene_dir) / 'raw.npz')
    meta = json.loads(Path(args.scene_json).read_text())
    K = raw['K'].astype(np.float64)
    runs = [str(r) for r in raw['runs']]
    M0 = np.asarray(meta['trajectories_unity_c2w'][runs[0]][0])
    R, scale, off = M0[:3, :3], float(meta['scale_to_meters']), M0[:3, 3]
    rec = load_reconstruction()
    ref = raw[f'{runs[0]}_depths'][0].astype(np.float32)

    # The mesh surfaces: every pixel of the views depth_mesh.py keeps (not the far sky shell).
    surf = []
    for run in [r for r in runs if r != 'walk']:
        poses = raw[f'{run}_poses'].astype(np.float64)
        d = raw[f'{run}_depths'].astype(np.float32)
        ok = (ref > 0) & (d[0] > 0)
        d *= float(np.median(ref[ok] / d[0][ok]))
        depths = aligned_depths(rec, list(d), list(poses), K)
        last = len(depths) - 1
        picks = list(range(0 if run == runs[0] else args.every, last + 1, args.every))
        if picks[-1] != last:
            if last - picks[-1] < args.every / 2:
                picks.pop()
            picks.append(last)
        yaw = (poses[last][:3, :3] @ [0, 0, 1])[0]
        for i in picks:
            dep = depths[i]
            H, W = dep.shape
            lo, hi = int(W / 2 - args.keep_frac * W / 2), int(W / 2 + args.keep_frac * W / 2)
            if i == last:
                lo, hi = (0, hi) if yaw < 0 else (lo, W)
            gy, gx = np.mgrid[0:H:2, lo:hi:2]
            z = dep[gy, gx]
            good = (z > 0) & (z < 20 * np.median(dep[dep > 0]))
            cam = np.stack([(gx + 0.5 - K[0, 2]) / K[0, 0] * z, (gy + 0.5 - K[1, 2]) / K[1, 1] * z, z], -1)[good]
            w = cam @ poses[i][:3, :3].T + poses[i][:3, 3]
            surf.append((w @ OPENCV_TO_UNITY.T) @ R.T * scale + off)
    surf = np.concatenate(surf)
    print(f'{len(surf)} mesh surface samples', flush=True)

    pts, rgb = read_points(args.points_ply)
    seed = np.array([0.0, 1.5, 0.0])
    dist, _ = cKDTree(surf).query(pts, workers=-1)
    gap = dist > args.margin * np.linalg.norm(pts - seed, axis=1) + 0.01
    pts, rgb = pts[gap], rgb[gap]
    if len(pts) > args.max_points:
        idx = np.sort(np.random.default_rng(0).choice(len(pts), args.max_points, replace=False))
        pts, rgb = pts[idx], rgb[idx]
    Path(args.out).parent.mkdir(parents=True, exist_ok=True)
    write_ply(args.out, pts, (rgb * 255).round().astype(np.uint8))
    print(f'{gap.sum()} of {len(gap)} points are gaps; wrote {len(pts)} -> {args.out}')


if __name__ == '__main__':
    main()
