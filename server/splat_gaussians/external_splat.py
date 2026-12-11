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


def external_frame(P, center=None, mirror=True, align=True):
    """File positions P (n, 3) -> Unity: p_unity = R @ M @ p + t, with M the z
    mirror (or identity), R a yaw putting the floor's long axis on +z and t
    moving the floor to y = 0 and `center` (file x, z; default median) to x = z = 0.
    Returns R, M, t and a one-line summary."""
    M = np.diag([1.0, 1.0, -1.0 if mirror else 1.0])
    Pm = P @ M
    y0 = floor_y(Pm[:, 1])
    c = (np.array([center[0], 0, center[1]]) @ M if center is not None
         else np.array([np.median(Pm[:, 0]), 0, np.median(Pm[:, 2])]))
    yaw = 0.0
    if align:
        floor = Pm[(np.abs(Pm[:, 1] - y0) < 0.1)
                   & (np.linalg.norm(Pm[:, [0, 2]] - c[[0, 2]], axis=1) < 5)][:, [0, 2]]
        if len(floor) > 1000:
            d = np.linalg.svd(floor - floor.mean(0), full_matrices=False)[2][0]  # long axis (x, z)
            yaw = np.arctan2(-d[0], d[1])  # turns d onto +z
    cs, sn = np.cos(yaw), np.sin(yaw)
    R = np.array([[cs, 0, sn], [0, 1, 0], [-sn, 0, cs]])  # Unity's matrix for a yaw quaternion
    t = -R @ np.array([c[0], y0, c[2]])
    info = f"floor y={y0:.3f}, spawn at file ({c[0]:.2f}, {c[2] * M[2, 2]:.2f}), yaw {np.degrees(yaw):.1f} deg"
    return R, M, t, info


def main():
    p = argparse.ArgumentParser(description=__doc__,
                                formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument('splat_ply')
    p.add_argument('--out', required=True, help='output .ply (a .transform.json goes next to it)')
    p.add_argument('--max_splats', type=int, default=500_000,
                   help='headset budget (room: 300k; 1M+ Gaussian worlds crash the Galaxy XR)')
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
    g, opacity = g[keep], opacity[keep]
    print(f"{n0} splats, {len(g)} after crop y in [{args.min_y}, {args.max_y}] and opacity >= {args.min_opacity}")

    if len(g) > args.max_splats:
        scales = np.sort(np.exp(np.stack([g['scale_0'], g['scale_1'], g['scale_2']], 1)), 1)
        importance = opacity * scales[:, 2] * scales[:, 1]
        g = g[np.sort(np.argsort(-importance)[:args.max_splats])]
        print(f"kept the {len(g)} most visible splats")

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
