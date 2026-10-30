"""Puffin scene -> one Gaussian splat combining surfaces and points (no training).

1. Surfaces (like the textured meshes): every pixel of the kept Puffin views becomes a
   flat Gaussian lying on the surface (oriented by the depth's slope, as wide as the
   pixel's footprint, colored by Puffin's image). Pixels at depth jumps are left out.
2. Gaps (from the dense point cloud): Puffin points that no surface Gaussian covers
   (behind edges, seams, the far side of objects seen by other views) become round,
   soft Gaussians, sized by their neighbors like points_to_gaussians.py.

All in the Unity frame (meters, floor y = 0, seed camera at (0, 1.5, 0)), identity
transform. Into Unity with VR Director > Build Puffin Splat Worlds.

    python -m puffin_fusion.hybrid_gaussians ../data/vrwd_scenes/v2/text \\
        ../data/vrwd_scenes/v2/text/scene_dense.json ../data/vrwd_scenes/v2/text/scene_unity_dense.ply \\
        --out outputs/puffin_splats/PlazaHybrid.ply
"""
import argparse
import json
from pathlib import Path

import numpy as np
from scipy.spatial import cKDTree

from common.pointcloud import OPENCV_TO_UNITY
from puffin_fusion.dense_fuse import load_reconstruction
from puffin_fusion.depth_mesh import aligned_depths
from splat_gaussians.points_to_gaussians import SH_C0, read_points


def rot_to_quat(R):
    """(n, 3, 3) rotations -> (n, 4) quaternions (w, x, y, z)."""
    w = np.sqrt(np.clip(1 + R[:, 0, 0] + R[:, 1, 1] + R[:, 2, 2], 0, None)) / 2
    x = np.sqrt(np.clip(1 + R[:, 0, 0] - R[:, 1, 1] - R[:, 2, 2], 0, None)) / 2
    y = np.sqrt(np.clip(1 - R[:, 0, 0] + R[:, 1, 1] - R[:, 2, 2], 0, None)) / 2
    z = np.sqrt(np.clip(1 - R[:, 0, 0] - R[:, 1, 1] + R[:, 2, 2], 0, None)) / 2
    x = np.copysign(x, R[:, 2, 1] - R[:, 1, 2])
    y = np.copysign(y, R[:, 0, 2] - R[:, 2, 0])
    z = np.copysign(z, R[:, 1, 0] - R[:, 0, 1])
    q = np.stack([w, x, y, z], 1)
    return q / np.linalg.norm(q, axis=1, keepdims=True)


def surface_gaussians(depth, img, K, c2w, to_unity, cols, edge_tol, sky_m, scale, flat=0.1):
    """Flat Gaussians for one view's pixels (columns cols[0]:cols[1])."""
    H, W = depth.shape
    valid = np.isfinite(depth) & (depth > 0)
    dv = depth[valid]
    far = min(20 * float(np.median(dv)), float(np.percentile(dv, 98)), sky_m / scale)
    d = np.where(valid, np.minimum(depth, far), far)
    gy, gx = np.mgrid[0:H, 0:W]
    cam = np.stack([(gx + 0.5 - K[0, 2]) / K[0, 0] * d, (gy + 0.5 - K[1, 2]) / K[1, 1] * d, d], -1)
    P = to_unity(cam.reshape(-1, 3) @ c2w[:3, :3].T + c2w[:3, 3]).reshape(H, W, 3)
    # Footprint vectors to the right / lower neighbor (central differences inside).
    ex = np.zeros_like(P)
    ey = np.zeros_like(P)
    ex[:, 1:-1] = (P[:, 2:] - P[:, :-2]) / 2
    ey[1:-1] = (P[2:] - P[:-2]) / 2
    # Keep pixels with a smooth neighborhood (no depth jump) inside the column range.
    rel = np.zeros_like(d)
    rel[1:-1, 1:-1] = np.maximum.reduce([np.abs(d[1:-1, 2:] - d[1:-1, :-2]), np.abs(d[2:, 1:-1] - d[:-2, 1:-1])]) / d[1:-1, 1:-1]
    keep = np.zeros_like(d, bool)
    keep[1:-1, max(cols[0], 1):min(cols[1], W - 1)] = True
    keep &= rel < edge_tol
    P, ex, ey, rgb = P[keep], ex[keep], ey[keep], img[keep] / 255.0
    lx, ly = np.linalg.norm(ex, axis=1), np.linalg.norm(ey, axis=1)
    a1 = ex / np.maximum(lx, 1e-9)[:, None]
    n = np.cross(ex, ey)
    n /= np.maximum(np.linalg.norm(n, axis=1), 1e-12)[:, None]
    a2 = np.cross(n, a1)
    R = np.stack([a1, a2, n], 2)                       # columns: in-plane x, in-plane y, normal
    ly_in = np.abs(np.einsum('ij,ij->i', ey, a2))      # footprint along a2
    s = np.stack([0.6 * lx, 0.6 * ly_in, flat * 0.6 * np.minimum(lx, ly_in)], 1)
    return P, rgb, np.maximum(s, 1e-4), rot_to_quat(R)


def write_splat(path, xyz, rgb, scales, quats, opacity):
    names = ['x', 'y', 'z', 'f_dc_0', 'f_dc_1', 'f_dc_2', 'opacity',
             'scale_0', 'scale_1', 'scale_2', 'rot_0', 'rot_1', 'rot_2', 'rot_3']
    rec = np.zeros(len(xyz), dtype=[(k, '<f4') for k in names])
    rec['x'], rec['y'], rec['z'] = xyz.T
    dc = (rgb - 0.5) / SH_C0
    rec['f_dc_0'], rec['f_dc_1'], rec['f_dc_2'] = dc.T
    rec['opacity'] = np.log(opacity / (1 - opacity))
    ls = np.log(scales)
    rec['scale_0'], rec['scale_1'], rec['scale_2'] = ls.T
    rec['rot_0'], rec['rot_1'], rec['rot_2'], rec['rot_3'] = quats.T
    header = ('ply\nformat binary_little_endian 1.0\n' f'element vertex {len(xyz)}\n'
              + ''.join(f'property float {k}\n' for k in names) + 'end_header\n')
    with open(path, 'wb') as f:
        f.write(header.encode('ascii'))
        f.write(rec.tobytes())
    Path(path).with_suffix('.transform.json').write_text(json.dumps(
        {'position': [0, 0, 0], 'rotation': [0, 0, 0, 1], 'scale': [1, 1, 1]}, indent=2))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('scene_dir', help='folder with raw.npz')
    ap.add_argument('scene_json', help='json of the dense cloud (trajectories_unity_c2w, scale_to_meters)')
    ap.add_argument('points_ply', help='the dense Puffin cloud, for the gaps')
    ap.add_argument('--out', required=True)
    ap.add_argument('--every', type=int, default=4, help='use every N-th view of each turn')
    ap.add_argument('--keep_frac', type=float, default=0.6, help='middle fraction of columns per view')
    ap.add_argument('--edge_tol', type=float, default=0.05, help='relative depth jump: no surface there')
    ap.add_argument('--sky_m', type=float, default=150.0)
    ap.add_argument('--gap_points', type=int, default=1_000_000, help='max round Gaussians for the gaps')
    ap.add_argument('--gap_rel', type=float, default=0.004,
                    help='a point is a gap if no surface Gaussian is within this x its distance')
    args = ap.parse_args()

    raw = np.load(Path(args.scene_dir) / 'raw.npz')
    meta = json.loads(Path(args.scene_json).read_text())
    K = raw['K'].astype(np.float64)
    runs = [str(r) for r in raw['runs']]
    M0 = np.asarray(meta['trajectories_unity_c2w'][runs[0]][0])
    R, scale, off = M0[:3, :3], float(meta['scale_to_meters']), M0[:3, 3]
    to_unity = lambda p: (p @ OPENCV_TO_UNITY.T) @ R.T * scale + off

    rec = load_reconstruction()
    ref = raw[f'{runs[0]}_depths'][0].astype(np.float32)
    parts = []
    for run in [r for r in runs if r in ('left', 'right')]:
        frames, poses = raw[f'{run}_frames'], raw[f'{run}_poses'].astype(np.float64)
        d = raw[f'{run}_depths'].astype(np.float32)
        ok = (ref > 0) & (d[0] > 0)
        d *= float(np.median(ref[ok] / d[0][ok]))
        depths = aligned_depths(rec, list(d), list(poses), K)
        last = len(frames) - 1
        picks = list(range(0 if run == 'left' else args.every, last + 1, args.every))
        yaw = (poses[last][:3, :3] @ [0, 0, 1])[0]
        for i in picks:
            W = depths[i].shape[1]
            lo, hi = int(W / 2 - args.keep_frac * W / 2), int(W / 2 + args.keep_frac * W / 2)
            if i == picks[-1]:
                lo, hi = (0, hi) if yaw < 0 else (lo, W)
            parts.append(surface_gaussians(depths[i], frames[i], K, poses[i], to_unity, (lo, hi),
                                           args.edge_tol, args.sky_m, scale))
    xyz, rgb, sc, q = (np.concatenate(x) for x in zip(*parts))
    print(f'{len(xyz)} surface Gaussians from {len(parts)} views', flush=True)

    # Gaps: dense points with no surface Gaussian nearby.
    pts, prgb = read_points(args.points_ply)
    seed = np.array([0.0, 1.5, 0.0])
    dist, _ = cKDTree(xyz).query(pts, workers=-1)
    gap = dist > args.gap_rel * np.linalg.norm(pts - seed, axis=1) + 0.01
    pts, prgb = pts[gap], prgb[gap]
    if len(pts) > args.gap_points:
        idx = np.random.default_rng(0).choice(len(pts), args.gap_points, replace=False)
        pts, prgb = pts[idx], prgb[idx]
    nd, _ = cKDTree(pts).query(pts, k=5, workers=-1)
    sig = np.clip(0.6 * nd[:, 1:].mean(1), 1e-3, 0.02 + 0.01 * np.linalg.norm(pts - seed, axis=1))
    print(f'{len(pts)} gap Gaussians from the dense cloud', flush=True)

    rng = np.random.default_rng(0)
    xyz = np.concatenate([xyz, pts])
    rgb = np.concatenate([rgb, prgb])
    sc = np.concatenate([sc, np.repeat(sig[:, None], 3, 1)])
    q = np.concatenate([q, np.tile([1.0, 0, 0, 0], (len(pts), 1))])
    # Varied opacity: Unity's importer collapses a block whose opacities are all equal.
    opacity = np.clip(0.9 + rng.uniform(-0.05, 0.05, len(xyz)), 0.05, 0.99)
    Path(args.out).parent.mkdir(parents=True, exist_ok=True)
    write_splat(args.out, xyz, rgb, sc, q, opacity)
    print(f'{len(xyz)} Gaussians -> {args.out}')


if __name__ == '__main__':
    main()
