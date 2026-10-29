"""Render a trained splat (.ply from train_3dgs.py) from the seed camera and from small
offsets (novel views), next to Puffin's seed image: does it hold off the training cameras?

    python -m puffin_fusion.render_check outputs/scenes/plaza3d outputs/splats/Plaza3D.ply
"""
import json
import sys
from pathlib import Path

import numpy as np
import torch
import torch.nn.functional as F
from PIL import Image

from puffin_fusion.train_3dgs import FLIP_Y


def load_ply(path, dev):
    f = open(path, 'rb')
    h = []
    while (l := f.readline().decode().strip()) != 'end_header':
        h.append(l)
    n = int([l for l in h if l.startswith('element vertex')][0].split()[-1])
    names = [l.split()[-1] for l in h if l.startswith('property')]
    a = torch.tensor(np.frombuffer(f.read(), '<f4').reshape(n, len(names)).copy(), device=dev)
    c = {k: a[:, i] for i, k in enumerate(names)}
    st = lambda ks: torch.stack([c[k] for k in ks], 1)
    rest = st([f'f_rest_{i}' for i in range(45)]).reshape(n, 3, 15).transpose(1, 2)
    return (st('xyz'), F.normalize(st([f'rot_{i}' for i in range(4)]), dim=-1),
            torch.exp(st([f'scale_{i}' for i in range(3)])), torch.sigmoid(c['opacity']),
            torch.cat([st([f'f_dc_{i}' for i in range(3)])[:, None], rest], 1))


def main():
    from gsplat import rasterization
    scene, ply = Path(sys.argv[1]), sys.argv[2]
    meta = json.loads((scene / 'scene_dense.json').read_text())
    raw = np.load(scene / 'raw.npz')
    K = torch.tensor(raw['K'], device='cuda').float()
    M = np.asarray(meta['trajectories_unity_c2w'][str(raw['runs'][0])][0])
    c2w = np.eye(4)
    c2w[:3, :3] = FLIP_Y @ M[:3, :3] @ FLIP_Y
    c2w[:3, 3] = FLIP_Y @ M[:3, 3]
    means, quats, scales, opac, sh = load_ply(ply, 'cuda')
    if len(sys.argv) > 3:   # a Unity camera pose: x y z pitch yaw (deg, Unity euler), vertical fov 60, 16:9
        x, y, z, pitch, yaw = map(float, sys.argv[3:8])
        def rot(axis, deg):
            c, s = np.cos(np.radians(deg)), np.sin(np.radians(deg))
            return {'x': np.array([[1, 0, 0], [0, c, -s], [0, s, c]]),
                    'y': np.array([[c, 0, s], [0, 1, 0], [-s, 0, c]])}[axis]
        Ru = rot('y', yaw) @ rot('x', pitch)                     # Unity camera axes in Unity world
        P = np.eye(4)
        P[:3, :3] = FLIP_Y @ Ru @ FLIP_Y
        P[:3, 3] = FLIP_Y @ [x, y, z]
        W, H = 1280, 720
        f = H / 2 / np.tan(np.radians(30))
        Kc = torch.tensor([[f, 0, W / 2], [0, f, H / 2], [0, 0, 1]], device='cuda').float()
        vm = torch.tensor(np.linalg.inv(P), device='cuda').float()[None]
        with torch.no_grad():
            r, _, _ = rasterization(means, quats, scales, opac, sh, vm, Kc[None], W, H, sh_degree=3)
        out = Path(ply).with_name(Path(ply).stem + '_unitypose.jpg')
        Image.fromarray((r[0].clamp(0, 1).cpu().numpy() * 255).astype(np.uint8)).save(out)
        print(out)
        return
    tiles = [raw[f'{raw["runs"][0]}_frames'][0]]
    for dx, dz in [(0, 0), (0.2, 0), (0.5, 0), (0, 0.5)]:      # meters: right, forward
        P = c2w.copy()
        P[:3, 3] += P[:3, :3] @ [dx, 0, dz]
        vm = torch.tensor(np.linalg.inv(P), device='cuda').float()[None]
        with torch.no_grad():
            r, _, _ = rasterization(means, quats, scales, opac, sh, vm, K[None], 640, 640, sh_degree=3)
        tiles.append((r[0].clamp(0, 1).cpu().numpy() * 255).astype(np.uint8))
    out = Path(ply).with_name(Path(ply).stem + '_novel.jpg')
    Image.fromarray(np.concatenate(tiles, 1)).resize((1600, 320)).save(out)
    print(out)


if __name__ == '__main__':
    main()
