"""Texture a Poisson surface (points_to_mesh.py) with Puffin's own images.

Poisson gives one clean, consistent surface, but colors only at its vertices (soft).
Here every triangle gets the pixels of the Puffin view that sees it best:
1. visible in a view = inside the image and Puffin's depth there agrees with the
   triangle's depth (otherwise something is in front of it);
2. best = facing the camera most directly, from closest (score |cos| / distance);
3. triangles are grouped by their view: one .obj per view, textured with that view's
   image (UVs = where the vertices project), like the textured mesh worlds;
4. triangles no view sees keep their vertex colors (rest.vcmesh).

    python -m puffin_fusion.texture_poisson ../data/vrwd_scenes/v2/outdoor \\
        ../data/vrwd_scenes/v2/outdoor/scene_dense.json \\
        ../unity/vr-director/Assets/Meshes/Puffin/RuinPoisson/ruin.vcmesh \\
        --out ../unity/vr-director/Assets/Meshes/Puffin/RuinPoissonTex
Then Unity: VR Director > Build Puffin Mesh Worlds.
"""
import argparse
import json
import struct
from pathlib import Path

import numpy as np
from PIL import Image

from common.pointcloud import OPENCV_TO_UNITY
from puffin_fusion.dense_fuse import load_reconstruction
from puffin_fusion.depth_mesh import aligned_depths, write_obj
from puffin_fusion.points_to_mesh import write_vcmesh


def read_vcmesh(path):
    d = Path(path).read_bytes()
    nv, nt = struct.unpack('<ii', d[4:12])
    at = 12
    v = np.frombuffer(d, '<f4', nv * 3, at).reshape(nv, 3).astype(np.float64)
    at += nv * 12
    c = np.frombuffer(d, 'u1', nv * 3, at).reshape(nv, 3)
    at += nv * 3
    t = np.frombuffer(d, '<i4', nt * 3, at).reshape(nt, 3)
    return v, c, t


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('scene_dir')
    ap.add_argument('scene_json')
    ap.add_argument('vcmesh')
    ap.add_argument('--out', required=True)
    ap.add_argument('--depth_tol', type=float, default=0.05, help='relative depth agreement for visibility')
    args = ap.parse_args()

    raw = np.load(Path(args.scene_dir) / 'raw.npz')
    meta = json.loads(Path(args.scene_json).read_text())
    K = raw['K'].astype(np.float64)
    runs = [str(r) for r in raw['runs']]
    M0 = np.asarray(meta['trajectories_unity_c2w'][runs[0]][0])
    R, scale, off = M0[:3, :3], float(meta['scale_to_meters']), M0[:3, 3]
    S = OPENCV_TO_UNITY

    def to_seed(u):  # Unity -> Puffin's seed camera frame (inverse of unity = (R S p) * scale + off)
        return ((u - off) / scale) @ R @ S.T

    V, C, T = read_vcmesh(args.vcmesh)
    Vs = to_seed(V)
    a, b, c = Vs[T[:, 0]], Vs[T[:, 1]], Vs[T[:, 2]]
    cen = (a + b + c) / 3
    nrm = np.cross(b - a, c - a)
    nrm /= np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-12)
    print(f'{len(T)} triangles', flush=True)

    rec = load_reconstruction()
    ref = raw[f'{runs[0]}_depths'][0].astype(np.float32)
    views = []  # (name, image, w2c, depth)
    for run in runs:
        frames, poses = raw[f'{run}_frames'], raw[f'{run}_poses'].astype(np.float64)
        d = raw[f'{run}_depths'].astype(np.float32)
        ok = (ref > 0) & (d[0] > 0)
        d *= float(np.median(ref[ok] / d[0][ok]))
        dal = aligned_depths(rec, list(d), list(poses), K)
        for i in range(len(frames)):
            if i == 0 and views:
                continue  # the seed view, already in from the first run
            views.append((f'{run}_{i:02d}', frames[i], np.linalg.inv(poses[i]), dal[i]))
    H, W = views[0][3].shape

    best = np.full(len(T), -1)
    score = np.zeros(len(T))
    for k, (name, img, w2c, dep) in enumerate(views):
        pc = cen @ w2c[:3, :3].T + w2c[:3, 3]
        z = pc[:, 2]
        x = K[0, 0] * pc[:, 0] / np.maximum(z, 1e-9) + K[0, 2]
        y = K[1, 1] * pc[:, 1] / np.maximum(z, 1e-9) + K[1, 2]
        inside = (z > 0) & (x >= 0) & (x < W - 1) & (y >= 0) & (y < H - 1)
        idx = np.where(inside)[0]
        dz = dep[y[idx].astype(int), x[idx].astype(int)]
        vis = idx[np.abs(dz - z[idx]) < args.depth_tol * z[idx]]
        cam = -w2c[:3, :3].T @ w2c[:3, 3]
        ray = cen[vis] - cam
        dist = np.linalg.norm(ray, axis=1)
        s = np.abs(np.einsum('ij,ij->i', nrm[vis], ray)) / dist / dist
        better = s > score[vis]
        best[vis[better]] = k
        score[vis[better]] = s[better]
    print(f'{(best >= 0).mean():.0%} of triangles seen by a Puffin view', flush=True)

    out = Path(args.out)
    out.mkdir(parents=True, exist_ok=True)
    used = 0
    for k, (name, img, w2c, dep) in enumerate(views):
        tk = T[best == k]
        if len(tk) == 0:
            continue
        vid, inv = np.unique(tk, return_inverse=True)
        pc = Vs[vid] @ w2c[:3, :3].T + w2c[:3, 3]
        z = np.maximum(pc[:, 2], 1e-9)
        uv = np.stack([np.clip((K[0, 0] * pc[:, 0] / z + K[0, 2]) / W, 0, 1),
                       np.clip(1 - (K[1, 1] * pc[:, 1] / z + K[1, 2]) / H, 0, 1)], 1)
        Image.fromarray(img).save(out / f'{name}.png')
        write_obj(out / f'{name}.obj', V[vid], uv, inv.reshape(-1, 3), f'{name}.png')
        used += 1
    rest = T[best < 0]
    if len(rest):
        vid, inv = np.unique(rest, return_inverse=True)
        write_vcmesh(out / 'rest.vcmesh', V[vid], C[vid], inv.reshape(-1, 3))
    print(f'{used} textured pieces + {len(rest)} vertex-colored triangles -> {out}')


if __name__ == '__main__':
    main()
