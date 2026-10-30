"""Real video frames -> textured depth meshes for Unity (one per kept frame).

Like puffin_fusion/depth_mesh.py, but the images are the captured frames and the depth
comes from the trained splat (render_depths.py on Euler). Placed exactly like the splat
world from splat_for_unity.py (same cameras, floor and scale), so the two line up.

    python -m splat_gaussians.colmap_mesh outputs/re10k_living-colmap_brush \\
        --out ../unity/vr-director/Assets/Meshes/Puffin/Re10kLiving-ColmapMesh
Then Unity: VR Director > Build Puffin Mesh Worlds.
"""
import argparse
from pathlib import Path

import numpy as np
from PIL import Image

from common.splats import capture_frame, read_gaussian_ply
from puffin_fusion.depth_mesh import dome_mesh, panorama, view_mesh, write_obj


def clip_to_floor(depth, K, c2w, to_unity):
    """Stop depth at the floor (Unity y = 0). A shiny floor makes Brush model its
    reflections as a mirrored room below it; the depth of those pixels goes through the
    floor. Along a pixel's ray Unity y is linear in depth, so the floor depth is
    d * c_y / (c_y - p_y)."""
    H, W = depth.shape
    gy, gx = np.mgrid[0:H, 0:W]
    cam = np.stack([(gx + 0.5 - K[0, 2]) / K[0, 0],
                    (gy + 0.5 - K[1, 2]) / K[1, 1], np.ones_like(depth)], -1) * depth[..., None]
    p = to_unity(cam.reshape(-1, 3) @ c2w[:3, :3].T + c2w[:3, 3]).reshape(H, W, 3)
    c_y = to_unity(c2w[:3, 3][None])[0, 1]
    below = (depth > 0) & (p[..., 1] < 0) & (c_y > 0)
    out = depth.copy()
    out[below] = depth[below] * c_y / (c_y - p[..., 1][below])
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('run', help='COLMAP + Brush folder: splat_15000.ply, sparse/0, images/, depths.npz')
    ap.add_argument('--out', required=True)
    ap.add_argument('--every', type=int, default=6, help='use every N-th frame')
    ap.add_argument('--keep_frac', type=float, default=0.8, help='middle fraction of columns per frame')
    ap.add_argument('--stride', type=int, default=2)
    ap.add_argument('--edge_tol', type=float, default=0.15)
    ap.add_argument('--sky_m', type=float, default=150.0)
    ap.add_argument('--camera_height', type=float, default=1.45, help='same as splat_for_unity.py')
    ap.add_argument('--min_opacity', type=float, default=0.05, help='same as splat_for_unity.py')
    args = ap.parse_args()

    run = Path(args.run)
    g = read_gaussian_ply(str(run / 'splat_15000.ply'))
    g = g[1 / (1 + np.exp(-g['opacity'])) >= args.min_opacity]
    means = np.stack([g['x'], g['y'], g['z']], 1).astype(np.float64)
    A, b, scale, _ = capture_frame(means, str(run / 'sparse' / '0'), args.camera_height)
    to_unity = lambda p: p @ A.T + b                      # COLMAP world -> Unity (meters)
    R_unity = A / scale                                   # rotation (+ mirror) part, for the dome

    d = np.load(run / 'depths.npz')
    names, K, w2c, depths = list(d['names']), d['K'], d['w2c'], d['depths']
    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    W = depths.shape[2]
    lo, hi = int(W / 2 - args.keep_frac * W / 2), int(W / 2 + args.keep_frac * W / 2)
    pano_views, total = [], 0
    for i, name in enumerate(names):
        img = np.asarray(Image.open(run / 'images' / name).convert('RGB'))
        c2w = np.linalg.inv(w2c[i])
        pano_views.append((img, K, c2w))
        if i % args.every:
            continue
        verts, uv, tris = view_mesh(clip_to_floor(depths[i], K, c2w, to_unity), K, c2w, to_unity, (lo, hi), args.stride,
                                    args.edge_tol, args.sky_m, scale)
        stem = f'frame_{i:03d}'
        Image.fromarray(img).save(out / f'{stem}.png')
        write_obj(out / f'{stem}.obj', verts, uv, tris, f'{stem}.png')
        total += len(tris)
    # Dome: panorama() maps directions with OPENCV_TO_UNITY @ R; here the COLMAP world is
    # already OpenCV-like, so pass the COLMAP -> Unity rotation undone by that flip.
    from common.pointcloud import OPENCV_TO_UNITY
    Image.fromarray(panorama(pano_views, R_unity @ OPENCV_TO_UNITY)).save(out / 'dome.png')
    cams = np.array([to_unity(np.linalg.inv(w)[:3, 3]) for w in w2c])
    write_obj(out / 'dome.obj', *dome_mesh(cams.mean(0), args.sky_m + 20), 'dome.png')
    print(f'{len(range(0, len(names), args.every))} frames, {total} triangles -> {out}')


if __name__ == '__main__':
    main()
