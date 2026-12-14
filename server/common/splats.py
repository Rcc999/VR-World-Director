"""Shared helpers for Gaussian splats from a COLMAP capture: reading the
splat .ply and the COLMAP cameras, and the map from COLMAP's world (arbitrary
rotation and scale) to the Unity viewer frame:

- gravity from the cameras' right axes (phones are pitched, rarely rolled),
- floor = the densest height below the cameras, at y = 0,
- scale so the median camera height is --camera_height m,
- spawn (x = z = 0) in the middle of the capture path, +z = first frame's heading.
"""
import gzip
import os
import struct
import subprocess
import tempfile

import numpy as np


def read_gaussian_spz(path):
    """Decode a Niantic / World Labs .spz (v2/v3) Gaussian splat into the same
    structured float32 NumPy array as read_gaussian_ply."""
    with gzip.open(path, 'rb') as f:
        hdr = f.read(16)
        body = f.read()
    magic, ver, n, sh_deg, frac, flags, _ = struct.unpack('<4sIIBBBB', hdr)
    if magic != b'NGSP':
        raise ValueError(f"not an SPZ file: {path} (magic={magic!r})")
    if ver not in (2, 3):
        raise ValueError(f"unsupported SPZ version {ver} in {path}")

    off = 0
    raw_pos = np.frombuffer(body, dtype=np.uint8, count=n * 9, offset=off).reshape(n, 3, 3)
    off += n * 9
    p_u = (raw_pos[:, :, 0].astype(np.int32)
           | (raw_pos[:, :, 1].astype(np.int32) << 8)
           | (raw_pos[:, :, 2].astype(np.int32) << 16))
    p_s = np.where(p_u & 0x800000, p_u - 0x1000000, p_u)
    pos = p_s.astype(np.float32) / float(1 << frac)

    raw_alpha = np.frombuffer(body, dtype=np.uint8, count=n, offset=off).astype(np.float32)
    off += n
    a = np.clip(raw_alpha / 255.0, 1e-6, 1.0 - 1e-6)
    opacity = np.log(a / (1.0 - a))

    raw_col = np.frombuffer(body, dtype=np.uint8, count=n * 3, offset=off).reshape(n, 3).astype(np.float32)
    off += n * 3
    f_dc = (raw_col / 255.0 - 0.5) / 0.15

    raw_sc = np.frombuffer(body, dtype=np.uint8, count=n * 3, offset=off).reshape(n, 3).astype(np.float32)
    off += n * 3
    scale = raw_sc / 16.0 - 10.0

    if ver == 2:
        raw_rot = np.frombuffer(body, dtype=np.uint8, count=n * 3, offset=off).reshape(n, 3).astype(np.float32)
        off += n * 3
        xyz = raw_rot / 127.5 - 1.0
        w = np.sqrt(np.maximum(0.0, 1.0 - np.sum(xyz * xyz, axis=1)))
        rot = np.column_stack([w, xyz]).astype(np.float32)
    else:
        # SPZ v3: smallest-three 32-bit packed quaternion (2-bit largest index + 3 x 10-bit signed)
        packed = np.frombuffer(body, dtype='<u4', count=n, offset=off)
        off += n * 4
        i_max = (packed >> 30).astype(np.int32)
        c = np.zeros((n, 4), dtype=np.float32)
        inv_sqrt2 = np.float32(1.0 / np.sqrt(2.0))
        vals = np.empty((n, 3), dtype=np.float32)
        for k in range(3):
            bits = (packed >> (k * 10)) & 0x3FF
            mag = (bits & 0x1FF).astype(np.float32) / 511.0 * inv_sqrt2
            neg = (bits & 0x200) != 0
            vals[:, k] = np.where(neg, -mag, mag)
        rem = np.sqrt(np.maximum(0.0, 1.0 - np.sum(vals * vals, axis=1)))
        for idx in range(4):
            mask = i_max == idx
            if not np.any(mask):
                continue
            others = [j for j in range(4) if j != idx]
            c[mask, others[0]] = vals[mask, 0]
            c[mask, others[1]] = vals[mask, 1]
            c[mask, others[2]] = vals[mask, 2]
            c[mask, idx] = rem[mask]
        # SPZ stores (x, y, z, w); 3DGS PLY stores (rot_0=w, rot_1=x, rot_2=y, rot_3=z)
        rot = c[:, [3, 0, 1, 2]]

    sh_coeffs = {0: 0, 1: 9, 2: 24, 3: 45}.get(sh_deg, 0)
    fields = [('x', '<f4'), ('y', '<f4'), ('z', '<f4'),
              ('f_dc_0', '<f4'), ('f_dc_1', '<f4'), ('f_dc_2', '<f4')]
    for i in range(sh_coeffs):
        fields.append((f'f_rest_{i}', '<f4'))
    fields += [('opacity', '<f4'),
               ('scale_0', '<f4'), ('scale_1', '<f4'), ('scale_2', '<f4'),
               ('rot_0', '<f4'), ('rot_1', '<f4'), ('rot_2', '<f4'), ('rot_3', '<f4')]

    out = np.empty(n, dtype=fields)
    out['x'], out['y'], out['z'] = pos[:, 0], pos[:, 1], pos[:, 2]
    out['f_dc_0'], out['f_dc_1'], out['f_dc_2'] = f_dc[:, 0], f_dc[:, 1], f_dc[:, 2]
    if sh_coeffs > 0:
        raw_sh = np.frombuffer(body, dtype=np.uint8, count=n * sh_coeffs, offset=off).reshape(n, sh_coeffs)
        sh_f = (raw_sh.astype(np.float32) - 128.0) / 128.0
        for i in range(sh_coeffs):
            out[f'f_rest_{i}'] = sh_f[:, i]
    out['opacity'] = opacity
    out['scale_0'], out['scale_1'], out['scale_2'] = scale[:, 0], scale[:, 1], scale[:, 2]
    out['rot_0'], out['rot_1'], out['rot_2'], out['rot_3'] = rot[:, 0], rot[:, 1], rot[:, 2], rot[:, 3]
    return out


def write_gaussian_ply(path, records):
    """Write a structured Gaussian splat array as binary little-endian PLY."""
    ply_types = {np.dtype('<f4'): 'float', np.dtype('<f8'): 'double', np.dtype('u1'): 'uchar',
                 np.dtype('<i4'): 'int', np.dtype('<u4'): 'uint', np.dtype('<i2'): 'short',
                 np.dtype('<u2'): 'ushort'}
    lines = ['ply', 'format binary_little_endian 1.0', f'element vertex {len(records)}']
    for name in records.dtype.names:
        lines.append(f'property {ply_types[records.dtype.fields[name][0]]} {name}')
    lines.append('end_header\n')
    with open(path, 'wb') as f:
        f.write('\n'.join(lines).encode('ascii'))
        f.write(np.ascontiguousarray(records).tobytes())


def read_gaussian_ply(path):
    """Binary little-endian PLY (or Niantic/World Labs .spz) Gaussian splat."""
    if path.lower().endswith('.spz'):
        return read_gaussian_spz(path)
    types = {'float': '<f4', 'float32': '<f4', 'double': '<f8', 'uchar': 'u1',
             'uint8': 'u1', 'int': '<i4', 'uint': '<u4', 'short': '<i2', 'ushort': '<u2'}
    with open(path, 'rb') as f:
        fields, n, in_vertex = [], None, False
        while (line := f.readline().decode('ascii').strip()) != 'end_header':
            parts = line.split()
            if parts[:1] == ['format'] and parts[1] != 'binary_little_endian':
                raise ValueError(f"unsupported PLY format {parts[1]}")
            if parts[:1] == ['element']:
                in_vertex = parts[1] == 'vertex'
                if in_vertex:
                    n = int(parts[2])
                elif n is None:
                    raise ValueError('vertex must be the first element')
            elif parts[:1] == ['property'] and in_vertex:
                fields.append((parts[2], types[parts[1]]))
        return np.frombuffer(f.read(np.dtype(fields).itemsize * n), dtype=fields, count=n)


def read_colmap_cameras(model_dir):
    """Camera centers and world-space up/forward axes from a COLMAP model."""
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run(['colmap', 'model_converter', '--input_path', model_dir,
                        '--output_path', tmp, '--output_type', 'TXT'],
                       check=True, capture_output=True)
        lines = [l for l in open(os.path.join(tmp, 'images.txt'))
                 if l.strip() and not l.startswith('#')]
    centers, rights, ups, fwds = [], [], [], []
    for line in lines[::2]:  # every other line is the 2D point list
        qw, qx, qy, qz, tx, ty, tz = map(float, line.split()[1:8])
        R = quat_to_rot(np.array([qw, qx, qy, qz]))  # world -> camera
        centers.append(-R.T @ np.array([tx, ty, tz]))
        rights.append(R[0])  # camera +x in world
        ups.append(-R[1])    # camera -y (OpenCV up) in world
        fwds.append(R[2])    # camera +z (viewing direction) in world
    return np.array(centers), np.array(rights), np.array(ups), np.array(fwds)


def gravity_up(rights, ups):
    """World up from a hand-held capture. People tilt the phone up and down a
    lot but rarely roll it, so every camera's right axis is ~horizontal: up is
    the direction most orthogonal to all of them (smallest singular vector).
    The mean camera up only picks the sign."""
    up = np.linalg.svd(rights, full_matrices=False)[2][-1]
    return up if up @ ups.mean(axis=0) > 0 else -up


def floor_height(heights, below, bin_size):
    """Height of the floor: the densest height bin under the cameras."""
    h = heights[heights < below]
    hist, edges = np.histogram(h, bins=np.arange(h.min(), below + bin_size, bin_size))
    i = hist.argmax()
    return 0.5 * (edges[i] + edges[i + 1])


def quat_to_rot(q):
    """(..., 4) quaternions (w, x, y, z) -> (..., 3, 3) rotation matrices."""
    q = q / np.linalg.norm(q, axis=-1, keepdims=True)
    w, x, y, z = np.moveaxis(q, -1, 0)
    return np.stack([
        np.stack([1 - 2 * (y * y + z * z), 2 * (x * y - w * z), 2 * (x * z + w * y)], -1),
        np.stack([2 * (x * y + w * z), 1 - 2 * (x * x + z * z), 2 * (y * z - w * x)], -1),
        np.stack([2 * (x * z - w * y), 2 * (y * z + w * x), 1 - 2 * (x * x + y * y)], -1),
    ], -2)


def capture_frame(means, colmap_dir, camera_height):
    """Similarity map from the splat's COLMAP world to the Unity viewer frame,
    p_unity = A @ p + b (A = scale * reflection-rotation, since COLMAP is
    right-handed and Unity left-handed). Also returns the cameras in Unity."""
    centers, rights, ups, fwds = read_colmap_cameras(colmap_dir)
    up = gravity_up(rights, ups)
    fwd = fwds[0] - (fwds[0] @ up) * up  # first frame's heading, made horizontal
    fwd /= np.linalg.norm(fwd)
    down = -up
    right = np.cross(down, fwd)          # OpenCV axes: x = y cross z
    basis = np.stack([right, down, fwd])  # rows: world -> OpenCV-style frame

    # Origin on the floor below the cameras' center; scale from camera height.
    center = centers.mean(axis=0)
    cam_h = (centers - center) @ up
    span = np.ptp(cam_h) + np.ptp(centers @ right) + 1e-6
    floor = floor_height((means - center) @ up, below=cam_h.min(), bin_size=0.01 * span)
    origin = center + floor * up
    scale = camera_height / np.median(cam_h - floor)

    A = scale * np.diag([1.0, -1.0, 1.0]) @ basis  # same as opencv_to_unity
    b = -A @ origin
    # Spawn in the middle of the capture path: x = z = 0 there.
    b -= np.median(centers @ A.T + b, axis=0) * np.array([1.0, 0.0, 1.0])
    return A, b, scale, centers @ A.T + b
