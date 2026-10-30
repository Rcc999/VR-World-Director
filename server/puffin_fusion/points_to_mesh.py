"""Colored point cloud (Unity frame) -> one continuous colored surface (Poisson), for Unity.

1. Downsample to a voxel grid (merges near-duplicate points from overlapping views).
2. Remove outliers: points far from their neighbors (specks, flying pixels).
3. Normals: estimated from each point's neighborhood, turned to face the seed camera.
4. Poisson surface reconstruction: one watertight surface through all the points,
   vertex colors interpolated from them; the parts Poisson invents far from any point
   (low point density) are cut away.

Writes <out>.vcmesh (positions, sRGB colors, triangles; see VcMeshImporter.cs). Put it in
Assets/Meshes/Puffin/<Name>/ and run VR Director > Build Puffin Mesh Worlds.

    python -m puffin_fusion.points_to_mesh ../data/vrwd_scenes/v2/outdoor/scene_unity_dense.ply \\
        --out ../unity/vr-director/Assets/Meshes/Puffin/RuinPoisson/ruin.vcmesh
"""
import argparse
import struct
from pathlib import Path

import numpy as np


def write_vcmesh(path, verts, colors, tris):
    """'VCM1', vertex count, triangle count, float32 xyz, uint8 rgb, int32 indices."""
    with open(path, 'wb') as f:
        f.write(b'VCM1')
        f.write(struct.pack('<ii', len(verts), len(tris)))
        f.write(np.asarray(verts, '<f4').tobytes())
        f.write(np.asarray(colors, 'u1').tobytes())
        f.write(np.asarray(tris, '<i4').tobytes())


def main():
    import open3d as o3d
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('points_ply')
    ap.add_argument('--out', required=True)
    ap.add_argument('--voxel', type=float, default=0.04, help='m; merges points closer than this')
    ap.add_argument('--depth', type=int, default=10, help='Poisson octree depth (detail vs. holes/time)')
    ap.add_argument('--trim', type=float, default=0.05,
                    help='cut the lowest-density fraction of the surface (where Poisson invents)')
    ap.add_argument('--camera', type=float, nargs=3, default=[0.0, 1.5, 0.0])
    ap.add_argument('--radius', type=float, default=40.0, help='m around the camera')
    args = ap.parse_args()

    pcd = o3d.io.read_point_cloud(args.points_ply)
    print(f'{len(pcd.points)} points', flush=True)
    # Far points (sky, haze) stretch Poisson's octree: keep a radius around the camera.
    d = np.linalg.norm(np.asarray(pcd.points) - args.camera, axis=1)
    pcd = pcd.select_by_index(np.where(d < args.radius)[0])
    print(f'{len(pcd.points)} within {args.radius:g} m', flush=True)
    pcd = pcd.voxel_down_sample(args.voxel)
    print(f'{len(pcd.points)} after {args.voxel * 100:g} cm voxels', flush=True)
    pcd, _ = pcd.remove_statistical_outlier(nb_neighbors=20, std_ratio=2.0)
    print(f'{len(pcd.points)} after outlier removal', flush=True)
    pcd.estimate_normals(o3d.geometry.KDTreeSearchParamHybrid(radius=10 * args.voxel, max_nn=30))
    pcd.orient_normals_towards_camera_location(np.array(args.camera))

    mesh, density = o3d.geometry.TriangleMesh.create_from_point_cloud_poisson(
        pcd, depth=args.depth, n_threads=1)  # multithreaded Poisson can fail: 'Failed to close loop'
    density = np.asarray(density)
    mesh.remove_vertices_by_mask(density < np.quantile(density, args.trim))
    mesh = mesh.crop(pcd.get_axis_aligned_bounding_box())
    mesh.remove_unreferenced_vertices()
    v = np.asarray(mesh.vertices)
    c = (np.clip(np.asarray(mesh.vertex_colors), 0, 1) * 255).round().astype(np.uint8)
    t = np.asarray(mesh.triangles)
    Path(args.out).parent.mkdir(parents=True, exist_ok=True)
    write_vcmesh(args.out, v, c, t)
    print(f'{len(v)} vertices, {len(t)} triangles -> {args.out}')


if __name__ == '__main__':
    main()
