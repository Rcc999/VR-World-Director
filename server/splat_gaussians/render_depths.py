"""Render a trained splat's depth at every COLMAP camera (GPU, gsplat; runs on Euler).

Input for splat_gaussians/colmap_mesh.py, which turns the real video frames into
textured meshes: the splat gives each frame the depth a photo does not have.

    python -m splat_gaussians.render_depths outputs/re10k_living-colmap_brush/splat_15000.ply \\
        outputs/re10k_living-colmap_brush/sparse/0 --out outputs/re10k_living-colmap_brush/depths.npz
"""
import argparse
import struct
from pathlib import Path

import numpy as np
import torch

from common.splats import quat_to_rot
from puffin_fusion.render_check import load_ply


def read_pinhole(model_dir):
    with open(Path(model_dir) / 'cameras.bin', 'rb') as f:
        struct.unpack('<Q', f.read(8))
        _, model, w, h = struct.unpack('<iiQQ', f.read(24))
        n = {0: 3, 1: 4, 2: 4, 3: 5, 4: 8}[model]
        p = struct.unpack(f'<{n}d', f.read(8 * n))
    fx, fy, cx, cy = (p[0], p[0], p[1], p[2]) if model in (0, 2, 3) else p[:4]
    return np.array([[fx, 0, cx], [0, fy, cy], [0, 0, 1]]), int(w), int(h)


def read_images(model_dir):
    """(name, world-to-camera 4x4) per image, sorted by name."""
    out = []
    with open(Path(model_dir) / 'images.bin', 'rb') as f:
        for _ in range(struct.unpack('<Q', f.read(8))[0]):
            vals = struct.unpack('<i7di', f.read(64))
            name = b''
            while (c := f.read(1)) != b'\0':
                name += c
            f.seek(24 * struct.unpack('<Q', f.read(8))[0], 1)
            M = np.eye(4)
            M[:3, :3] = quat_to_rot(np.array(vals[1:5]))
            M[:3, 3] = vals[5:8]
            out.append((name.decode(), M))
    return sorted(out)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('splat_ply')
    ap.add_argument('colmap')
    ap.add_argument('--out', required=True)
    args = ap.parse_args()
    from gsplat import rasterization

    K, W, H = read_pinhole(args.colmap)
    views = read_images(args.colmap)
    means, quats, scales, opac, sh = load_ply(args.splat_ply, 'cuda')
    Kt = torch.tensor(K, device='cuda').float()[None]
    depths = []
    for name, w2c in views:
        vm = torch.tensor(w2c, device='cuda').float()[None]
        with torch.no_grad():
            r, alpha, _ = rasterization(means, quats, scales, opac, sh, vm, Kt, W, H,
                                        sh_degree=3, render_mode='ED')
        d = r[0, ..., 0].cpu().numpy()
        d[alpha[0, ..., 0].cpu().numpy() < 0.5] = 0          # nothing solid there
        depths.append(d.astype(np.float32))
    np.savez_compressed(args.out, names=np.array([v[0] for v in views]), K=K,
                        w2c=np.stack([v[1] for v in views]), depths=np.stack(depths))
    print(f'{len(views)} depth maps {W}x{H} -> {args.out}')


if __name__ == '__main__':
    main()
