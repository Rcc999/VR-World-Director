"""Gaussian splat .ply (Brush / 3DGS export) -> colored point cloud for the
Unity viewer, leveled and scaled using the COLMAP cameras.

- Color: base SH coefficient (f_dc) -> RGB; splats below --min_opacity are dropped.
- Large splats get several points sampled inside their Gaussian, so flat
  surfaces covered by a few big splats do not show holes.
- Every point carries a `size` (diameter in m) from its splat's footprint, so
  the viewer draws big splats as big squares and surfaces close up.
- Frame: leveled, metric, spawn at x=z=0 in the middle of the capture path
  (see common/splats.py). Put the XR rig at the origin.

Without --colmap, the splat is taken as already metric with y up and the
floor at y = 0 (e.g. exported by Atlas) and placed like external_splat.py
does (z mirrored, centered, long axis on +z).

Usage:
    python -m splat_points.splat_to_points outputs/room_splat/splat_15000.ply \
        --colmap outputs/room_splat/sparse/0 --out outputs/room_splat/scene_unity.ply
    python -m splat_points.splat_to_points ~/Downloads/splats-1.ply --radius 10 --max_y 3.2 \
        --max_points 2000000 --out ../unity/vr-director/Assets/PointClouds/External/AtlasPoints.ply
"""
import argparse
import json
import os

import numpy as np

from common.pointcloud import write_ply
from common.splats import capture_frame, quat_to_rot, read_gaussian_ply
from splat_gaussians.external_splat import external_frame, voxel_stratified_indices

SH_C0 = 0.28209479177387814


def splat_footprint(scales):
    """Diameter (m) of a splat seen face-on: 2 sigma of its two largest axes,
    as the geometric mean so needles do not become huge squares."""
    s = np.sort(scales, axis=1)[:, ::-1]
    return 2 * np.sqrt(s[:, 0] * s[:, 1])


def fill_points(means, axes, scales, colors, spacing, budget, rng):
    """Extra points inside splats larger than `spacing`: count ~ area of the
    two largest axes / spacing^2 (capped), drawn from each Gaussian within
    1.5 sigma. `axes` are per-splat 3x3 matrices mapping local -> output frame.
    Each fill point's size is its share of the splat's footprint."""
    s = np.sort(scales, axis=1)[:, ::-1]
    counts = np.clip(s[:, 0] * s[:, 1] / spacing ** 2, 0, 50).astype(int)
    if counts.sum() > budget:
        counts = (counts * (budget / counts.sum())).astype(int)
    idx = np.repeat(np.arange(len(means)), counts)
    local = np.clip(rng.normal(size=(len(idx), 3)), -1.5, 1.5) * scales[idx]
    sizes = (splat_footprint(scales) / np.sqrt(np.maximum(counts, 1)))[idx] * 1.5
    return means[idx] + np.einsum('nij,nj->ni', axes[idx], local), colors[idx], sizes


def main():
    p = argparse.ArgumentParser(description=__doc__,
                                formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument('splat_ply')
    p.add_argument('--colmap', help='COLMAP model dir (sparse/0); without it, see the docstring')
    p.add_argument('--out', required=True)
    p.add_argument('--camera_height', type=float, default=1.45,
                   help='median capture height above the floor, in meters')
    p.add_argument('--min_opacity', type=float, default=0.05)
    p.add_argument('--max_points', type=int, default=750_000,
                   help='Galaxy XR smooth budget (~700k-850k with 1-triangle billboards & 8x8 chunks)')
    p.add_argument('--radius', type=float, default=6.0,
                   help='drop points farther than this from the capture center (m)')
    p.add_argument('--min_size', type=float, default=0.009,
                   help='smallest point diameter (m); raise it if the cloud shows gaps')
    p.add_argument('--max_size', type=float, default=0.04,
                   help='largest point diameter (m); big blurry splats are capped to this')
    p.add_argument('--max_y', type=float, default=8.0, help='drop points above this height (m)')
    p.add_argument('--center', type=float, nargs=2, metavar=('X', 'Z'),
                   help='no --colmap: spawn point in the file\'s x, z (default: open walkable spot)')
    p.add_argument('--transform', help='no --colmap: reuse exact .transform.json written by external_splat.py')
    p.add_argument('--no_mirror', action='store_true', help='no --colmap: file is already left-handed')
    p.add_argument('--no_align', action='store_true', help='no --colmap: keep the file\'s yaw')
    args = p.parse_args()
    rng = np.random.default_rng(0)

    g = read_gaussian_ply(args.splat_ply)
    means = np.stack([g['x'], g['y'], g['z']], axis=1).astype(np.float64)
    colors = np.clip(0.5 + SH_C0 * np.stack([g['f_dc_0'], g['f_dc_1'], g['f_dc_2']], 1), 0, 1)
    colors = (colors * 255 + 0.5).astype(np.uint8)
    opacity = 1 / (1 + np.exp(-g['opacity']))
    scales = np.exp(np.stack([g['scale_0'], g['scale_1'], g['scale_2']], 1)).astype(np.float64)
    quats = np.stack([g['rot_0'], g['rot_1'], g['rot_2'], g['rot_3']], 1).astype(np.float64)
    keep = opacity >= args.min_opacity
    print(f"{len(g)} splats, {keep.sum()} with opacity >= {args.min_opacity}")
    means, colors, scales, quats = means[keep], colors[keep], scales[keep], quats[keep]

    # --- COLMAP world -> Unity viewer frame ----------------------------------
    if args.colmap:
        A, b, scale, cams = capture_frame(means, args.colmap, args.camera_height)
    elif args.transform:
        t = json.load(open(args.transform))
        q = t['rotation']  # x, y, z, w
        R = quat_to_rot(np.array([q[3], q[0], q[1], q[2]], dtype=np.float64))
        M = np.diag(np.array(t['scale'], dtype=np.float64))
        b = np.array(t['position'], dtype=np.float64)
        A, scale, cams = R @ M, 1.0, None
        print(f"reusing transform from {args.transform}")
    else:
        R, M, b, info = external_frame(means, args.center, not args.no_mirror, not args.no_align)
        A, scale, cams = R @ M, 1.0, None
        print(info)
    pts = means @ A.T + b

    # Fill large splats (target 1 cm spacing), then drop far floaters and
    # enforce the budget. Splat axes go through the same map as the points.
    axes = (A / scale) @ quat_to_rot(quats)
    extra, extra_cols, extra_sizes = fill_points(
        pts, axes, scales * scale, colors, spacing=0.01,
        budget=max(args.max_points - len(pts), 0), rng=rng)
    all_pts = np.concatenate([pts, extra])
    all_cols = np.concatenate([colors, extra_cols])
    all_sizes = np.clip(np.concatenate([splat_footprint(scales * scale), extra_sizes]),
                        args.min_size, args.max_size)

    horiz = np.linalg.norm(all_pts[:, [0, 2]], axis=1)
    inside = (horiz < args.radius) & (all_pts[:, 1] > -0.5) & (all_pts[:, 1] < args.max_y)
    all_pts, all_cols, all_sizes = all_pts[inside], all_cols[inside], all_sizes[inside]
    if len(all_pts) > args.max_points:
        n_before = len(all_pts)
        sel = voxel_stratified_indices(all_pts, all_sizes, args.max_points, voxel_size=0.02)
        all_pts, all_cols, all_sizes = all_pts[sel], all_cols[sel], all_sizes[sel]
        boost = min(1.30, (n_before / float(len(all_pts))) ** 0.22)
        all_sizes = np.clip(all_sizes * boost, args.min_size, args.max_size)

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    write_ply(args.out, all_pts, all_cols, all_sizes)
    if cams is not None:
        print(f"scale x{scale:.3f} | cameras at {np.percentile(cams[:, 1], [5, 50, 95]).round(2)} m | "
              f"cameras span {np.diff(np.percentile(cams[:, [0, 2]], [5, 95], axis=0), axis=0)[0].round(2)} m (p5-p95)")
    print(f"point size p5/50/95 {np.percentile(all_sizes, [5, 50, 95]).round(3)} m | "
          f"{len(pts)} centers + {len(extra)} fill -> {len(all_pts)} points -> {args.out}")


if __name__ == '__main__':
    main()
