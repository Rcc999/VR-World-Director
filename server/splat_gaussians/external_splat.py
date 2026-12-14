"""A ready-made Gaussian splat .ply (e.g. exported by Atlas) that is already
metric with y up and the floor at y = 0 -> a smaller splat .ply for the Unity
Gaussian Splatting renderer + the .transform.json that places it.

Unlike splat_for_unity.py there is no COLMAP: the only things to fix are
- handedness: the file is right-handed (3DGS / OpenGL convention), Unity is
  left-handed, so z is mirrored (scale (1, 1, -1); --no_mirror to skip),
- spawn: the XR rig starts at x = z = 0, so the splat is moved so the median of
  the room (--center to override) is there, floor at y = 0 (densest height),
- yaw: the floor's long axis is turned to +z, so you start facing along the room.

Pruning for the headset: crop --min_y / --max_y (floaters above the ceiling),
drop faint splats, keep at most --max_splats ranked by opacity x footprint.
.spz files hold the same data; export / use the .ply.

Usage (from server/):
    .venv/bin/python -m splat_gaussians.external_splat ~/Downloads/splats-1.ply \
        --max_y 3.2 --out outputs/external_splats/Atlas.ply
Then Unity: VR Director > Build External Splat Worlds.
"""
import argparse
import json
import os

import numpy as np

from common.splats import read_gaussian_ply
from splat_gaussians.splat_for_unity import rot_to_quat, write_like


def floor_y(y):
    """Densest height in 1 cm bins near y = 0."""
    near = y[(y > -0.5) & (y < 0.5)]
    if len(near) == 0:
        return 0.0
    hist, edges = np.histogram(near, bins=np.arange(-0.5, 0.51, 0.01))
    i = hist.argmax()
    return 0.5 * (edges[i] + edges[i + 1])


def find_open_spawn(Pm):
    """Find an open, walkable floor spot near the scene core with clear head/body space
    (zero splats inside a 0.7 m cylinder from floor+0.35 m to floor+2.15 m) and point +z
    toward the richest nearby geometry so you never spawn inside a wall or under a terrace."""
    x, y, z = Pm[:, 0], Pm[:, 1], Pm[:, 2]
    rng = np.random.default_rng(0)
    n_sub = min(250_000, len(Pm))
    idx = rng.choice(len(Pm), n_sub, replace=False) if len(Pm) > n_sub else np.arange(len(Pm))
    sx, sy, sz = x[idx], y[idx], z[idx]

    xmin, xmax = np.percentile(x, [15, 85])
    zmin, zmax = np.percentile(z, [15, 85])
    # Include (0, 0) as a candidate too (often the capture/generation anchor)
    xs = np.unique(np.append(np.linspace(xmin, xmax, 19), 0.0))
    zs = np.unique(np.append(np.linspace(zmin, zmax, 19), 0.0))

    best = None
    for gx in xs:
        for gz in zs:
            r2 = (sx - gx) ** 2 + (sz - gz) ** 2
            in_col = r2 < 0.75 * 0.75
            if in_col.sum() < 15:
                continue
            ys = sy[in_col]
            # Test lower floor level and median level (handles multi-level fortresses/terraces)
            for y_floor in (float(np.percentile(ys, 5)), float(np.percentile(ys, 50))):
                floor_cnt = int((np.abs(ys - y_floor) < 0.25).sum())
                if floor_cnt < 15:
                    continue
                body_hits = int(((ys > y_floor + 0.35) & (ys < y_floor + 2.15)).sum())
                if body_hits > 3:
                    continue
                # Also reject spots with a solid ceiling slab immediately over your head (e.g. under a terrace)
                low_ceil = int(((ys >= y_floor + 2.15) & (ys < y_floor + 2.55)).sum())
                if low_ceil > 25:
                    continue
                d_eye = np.sqrt(r2 + (sy - (y_floor + 1.55)) ** 2)
                clear = float(d_eye.min())
                if clear < 0.9:
                    continue
                # Prefer open spots surrounded by rich detail within 2..16 m at eye height
                view_pts = int(((r2 > 2.0 ** 2) & (r2 < 16.0 ** 2)
                                & (sy > y_floor) & (sy < y_floor + 7.0)).sum())
                # Score balances headroom/clearance with rich surrounding geometry & solid floor
                score = min(clear, 2.2) * 1.0 + (view_pts / max(n_sub, 1)) * 4.0 + min(floor_cnt, 300) / 600.0
                if best is None or score > best[0]:
                    best = (score, gx, y_floor, gz, clear)

    if best is None:
        y0 = floor_y(y)
        return np.array([float(np.median(x)), y0, float(np.median(z))]), 0.0

    _, gx, yf, gz, clear = best
    # Refine y_floor to the exact 2 cm surface mode within r < 1.5 m of the chosen spawn
    # so the user's real floor sits dead-flat at y = 0.000 m.
    local_floor = ((x - gx) ** 2 + (z - gz) ** 2 < 1.5 ** 2) & (np.abs(y - yf) < 0.35)
    if local_floor.sum() >= 50:
        ly = y[local_floor]
        f_hist, f_edges = np.histogram(ly, bins=np.arange(ly.min(), ly.max() + 0.025, 0.02))
        yf = float(0.5 * (f_edges[f_hist.argmax()] + f_edges[f_hist.argmax() + 1]))

    # Pick yaw facing the densest visible wall/structure in [2.5 m, 18 m] at eye height
    dx = sx - gx
    dz = sz - gz
    r = np.sqrt(dx * dx + dz * dz)
    vis = (r > 2.5) & (r < 18.0) & (sy > yf + 0.5) & (sy < yf + 6.0)
    yaw = 0.0
    if vis.sum() > 200:
        ang = np.arctan2(dx[vis], dz[vis])  # 0 = +z, +pi/2 = +x
        bins = np.linspace(-np.pi, np.pi, 37)
        hist, edges = np.histogram(ang, bins=bins)
        # Smooth circularly (3-bin moving sum) so we face the broadest rich sector
        smooth = hist + np.roll(hist, 1) + np.roll(hist, -1)
        best_ang = 0.5 * (edges[smooth.argmax()] + edges[smooth.argmax() + 1])
        # Unity yaw R maps target direction (sin(best_ang), cos(best_ang)) onto +z
        yaw = -best_ang
    return np.array([gx, yf, gz]), float(yaw)


def external_frame(P, center=None, mirror=True, align=True):
    """File positions P (n, 3) -> Unity: p_unity = R @ M @ p + t, with M the z
    mirror (or identity), R a yaw facing the richest open view, and t moving
    the walkable floor to y = 0 and spawn `center` (auto-detected open floor
    spot if None) to x = z = 0. Returns R, M, t and a one-line summary."""
    M = np.diag([1.0, 1.0, -1.0 if mirror else 1.0])
    Pm = P @ M
    if center is not None:
        y0 = floor_y(Pm[:, 1])
        c = np.array([center[0], y0, center[1]]) @ M
        c[1] = y0
        yaw = 0.0
        if align:
            floor = Pm[(np.abs(Pm[:, 1] - y0) < 0.1)
                       & (np.linalg.norm(Pm[:, [0, 2]] - c[[0, 2]], axis=1) < 5)][:, [0, 2]]
            if len(floor) > 1000:
                d = np.linalg.svd(floor - floor.mean(0), full_matrices=False)[2][0]
                yaw = np.arctan2(-d[0], d[1])
    else:
        c, yaw = find_open_spawn(Pm)
        y0 = c[1]
        if not align:
            yaw = 0.0
    cs, sn = np.cos(yaw), np.sin(yaw)
    R = np.array([[cs, 0, sn], [0, 1, 0], [-sn, 0, cs]])  # Unity's matrix for a yaw quaternion
    t = -R @ np.array([c[0], y0, c[2]])
    info = f"floor y={y0:.3f}, spawn at file ({c[0]:.2f}, {c[2] * M[2, 2]:.2f}), yaw {np.degrees(yaw):.1f} deg"
    return R, M, t, info


def voxel_stratified_indices(positions, significance, max_count, voxel_size=0.025):
    """Select up to `max_count` splats while preserving fine spatial detail and zero holes:
    within each 3D voxel, rank splats by `significance`, then take rank-0 from every
    occupied voxel first, then rank-1, rank-2, etc. (ordered by significance within each tier)."""
    n = len(positions)
    if n <= max_count:
        return np.arange(n, dtype=np.int64)

    # Quantize positions into integer voxel IDs and group via lexicographic sort.
    mins = positions.min(axis=0)
    ijk = np.floor((positions - mins) / voxel_size).astype(np.int64)
    span = ijk.max(axis=0) + 1
    voxel_id = ijk[:, 0] + span[0] * (ijk[:, 1] + span[1] * ijk[:, 2])

    # Sort by (voxel_id ASC, significance DESC) so each voxel's best splats come first.
    order = np.lexsort((-significance, voxel_id))
    sorted_vid = voxel_id[order]

    # Compute 0-based within-voxel rank for every splat (pure vectorized NumPy).
    is_new = np.empty(n, dtype=bool)
    is_new[0] = True
    is_new[1:] = sorted_vid[1:] != sorted_vid[:-1]
    group_starts = np.flatnonzero(is_new)
    group_ids = np.cumsum(is_new) - 1
    in_voxel_rank = np.arange(n, dtype=np.int64) - group_starts[group_ids]

    # Pick lowest in-voxel rank first, breaking ties by highest significance.
    pick_order = np.lexsort((-significance[order], in_voxel_rank))
    chosen = order[pick_order[:max_count]]
    return np.sort(chosen)


def main():
    p = argparse.ArgumentParser(description=__doc__,
                                formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument('splat_ply')
    p.add_argument('--out', required=True, help='output .ply (a .transform.json goes next to it)')
    p.add_argument('--max_splats', type=int, default=600_000,
                   help='Galaxy XR smooth sweet spot (~550k-650k; 1M+ causes glitches/stutters)')
    p.add_argument('--voxel_size', type=float, default=0.025,
                   help='3D voxel size (m) for spatially balanced pruning (keeps crisp fine detail)')
    p.add_argument('--min_opacity', type=float, default=0.05)
    p.add_argument('--min_y', type=float, default=-0.3, help='crop below this height (m, after leveling)')
    p.add_argument('--max_y', type=float, default=None, help='crop above this height (m), e.g. just over the ceiling')
    p.add_argument('--center', type=float, nargs=2, metavar=('X', 'Z'),
                   help='spawn point in the file\'s x, z (default: median of the splats)')
    p.add_argument('--no_mirror', action='store_true', help='file is already left-handed (Unity)')
    p.add_argument('--no_align', action='store_true', help='keep the file\'s yaw')
    args = p.parse_args()

    g = read_gaussian_ply(args.splat_ply)
    n0 = len(g)
    P = np.stack([g['x'], g['y'], g['z']], 1).astype(np.float64)

    R, mirror, t, info = external_frame(P, args.center, not args.no_mirror, not args.no_align)
    Pm = P @ mirror
    U = Pm @ R.T + t  # Unity positions

    opacity = 1 / (1 + np.exp(-g['opacity']))
    keep = (opacity >= args.min_opacity) & (U[:, 1] >= args.min_y)
    if args.max_y is not None:
        keep &= U[:, 1] <= args.max_y
    g, opacity, U = g[keep], opacity[keep], U[keep]
    print(f"{n0} splats, {len(g)} after crop y in [{args.min_y}, {args.max_y}] and opacity >= {args.min_opacity}")

    if len(g) > args.max_splats:
        scales = np.sort(np.exp(np.stack([g['scale_0'], g['scale_1'], g['scale_2']], 1)), 1)
        # Drop extreme needle/spike artifacts (aspect ratio > 18) that cause criss-cross streaks when thinned.
        aspect = scales[:, 2] / np.maximum(scales[:, 1], 1e-5)
        needle_penalty = np.where(aspect > 12.0, 12.0 / aspect, 1.0)
        # Distance-aware focus around the walkable spawn so large outdoor worlds keep crisp nearby detail.
        dist = np.linalg.norm(U - np.array([0.0, 1.5, 0.0]), axis=1)
        focus_r = max(8.0, float(np.percentile(dist, 55)))
        dist_weight = 1.0 / (1.0 + 0.35 * (dist / focus_r) ** 2)
        # Mild area weight (0.18) preserves crisp small detail splats instead of favoring giant blobs,
        # and we keep original trained scales (no artificial puffing/blurring).
        significance = opacity * np.power(np.maximum(scales[:, 2] * scales[:, 1], 1e-8), 0.18) * needle_penalty * dist_weight
        sel = voxel_stratified_indices(U, significance, args.max_splats, voxel_size=args.voxel_size)
        g = g[sel]
        kept_med = float(np.median(np.exp(np.maximum.reduce([g['scale_0'], g['scale_1'], g['scale_2']]))))
        print(f"kept {len(g)} crisp voxel-balanced splats (no scale puffing, median max-scale {kept_med*1000:.1f} mm)")

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    write_like(args.out, args.splat_ply, g)
    transform = {'position': t.tolist(), 'rotation': rot_to_quat(R).tolist(),
                 'scale': np.diag(mirror).tolist()}
    json_path = os.path.splitext(args.out)[0] + '.transform.json'
    with open(json_path, 'w') as f:
        json.dump(transform, f, indent=2)
    print(f"{info}\n{len(g)} splats -> {args.out}\ntransform -> {json_path}")


if __name__ == '__main__':
    main()
