#!/usr/bin/env python3
"""
Offline evaluation for the VR World Director user study (VR vs. Desktop).

Compares participant-authored camera files (Unity `camera_path_<scene>.json` or
`shot.json`) against ground-truth target paths in Unity coordinates
(left-handed, Y-up, meters).

Computes per-camera and aggregate 5-DoF errors:
  - Position error (cm): Euclidean distance ||p - p*||
  - View-direction error (deg): angle between forward vectors q*(0,0,1)
  - Yaw & pitch error (deg): decomposed horizontal / vertical aim error

Usage:
  python3 user_study/evaluate.py --target targets/task2_A.json --submission results/P01/vr/task2.json
"""

from __future__ import annotations

import argparse
import json
import math
import sys
from pathlib import Path
from typing import Any


def load_cameras(path: Path) -> list[dict[str, Any]]:
    """Load keyframes from either SavedPath (`cameras`) or ShotData (`keyframes`)."""
    data = json.loads(path.read_text(encoding="utf-8"))
    if "cameras" in data and isinstance(data["cameras"], list):
        return data["cameras"]
    if "keyframes" in data and isinstance(data["keyframes"], list):
        return data["keyframes"]
    raise ValueError(f"No 'cameras' or 'keyframes' list found in {path}")


def quat_forward(q: dict[str, float]) -> tuple[float, float, float]:
    """Rotate Unity forward (0, 0, 1) by quaternion (x, y, z, w)."""
    x, y, z, w = float(q["x"]), float(q["y"]), float(q["z"]), float(q["w"])
    norm = math.sqrt(x * x + y * y + z * z + w * w)
    if norm < 1e-12:
        return (0.0, 0.0, 1.0)
    x, y, z, w = x / norm, y / norm, z / norm, w / norm
    fx = 2.0 * (x * z + w * y)
    fy = 2.0 * (y * z - w * x)
    fz = 1.0 - 2.0 * (x * x + y * y)
    return (fx, fy, fz)


def forward_to_yaw_pitch_deg(f: tuple[float, float, float]) -> tuple[float, float]:
    """Return (yaw_deg, pitch_deg) in Unity coordinates (Y-up, +Z forward)."""
    fx, fy, fz = f
    yaw = math.degrees(math.atan2(fx, fz))
    pitch = math.degrees(math.asin(max(-1.0, min(1.0, fy))))
    return yaw, pitch


def wrap_angle_deg(delta: float) -> float:
    return (delta + 180.0) % 360.0 - 180.0


def pose_error(pred: dict[str, Any], target: dict[str, Any]) -> dict[str, float]:
    pp, tp = pred["position"], target["position"]
    dx = float(pp["x"]) - float(tp["x"])
    dy = float(pp["y"]) - float(tp["y"])
    dz = float(pp["z"]) - float(tp["z"])
    pos_m = math.sqrt(dx * dx + dy * dy + dz * dz)

    pf = quat_forward(pred["rotation"])
    tf = quat_forward(target["rotation"])
    dot = max(-1.0, min(1.0, pf[0] * tf[0] + pf[1] * tf[1] + pf[2] * tf[2]))
    ang_deg = math.degrees(math.acos(dot))

    pyaw, ppitch = forward_to_yaw_pitch_deg(pf)
    tyaw, tpitch = forward_to_yaw_pitch_deg(tf)
    yaw_err = abs(wrap_angle_deg(pyaw - tyaw))
    pitch_err = abs(ppitch - tpitch)

    return {
        "pos_err_cm": pos_m * 100.0,
        "pos_err_x_cm": dx * 100.0,
        "pos_err_y_cm": dy * 100.0,
        "pos_err_z_cm": dz * 100.0,
        "angle_err_deg": ang_deg,
        "yaw_err_deg": yaw_err,
        "pitch_err_deg": pitch_err,
    }


def evaluate_pair(target_path: Path, submission_path: Path) -> dict[str, Any]:
    targets = load_cameras(target_path)
    preds = load_cameras(submission_path)

    n = min(len(targets), len(preds))
    per_cam = []
    for i in range(n):
        err = pose_error(preds[i], targets[i])
        err["camera_index"] = i + 1
        per_cam.append(err)

    def mean(key: str) -> float:
        return sum(c[key] for c in per_cam) / n if n > 0 else float("nan")

    def maximum(key: str) -> float:
        return max(c[key] for c in per_cam) if n > 0 else float("nan")

    return {
        "target_file": str(target_path),
        "submission_file": str(submission_path),
        "target_count": len(targets),
        "submission_count": len(preds),
        "matched_count": n,
        "count_mismatch": len(targets) != len(preds),
        "mean_pos_err_cm": mean("pos_err_cm"),
        "max_pos_err_cm": maximum("pos_err_cm"),
        "mean_angle_err_deg": mean("angle_err_deg"),
        "max_angle_err_deg": maximum("angle_err_deg"),
        "mean_yaw_err_deg": mean("yaw_err_deg"),
        "mean_pitch_err_deg": mean("pitch_err_deg"),
        "per_camera": per_cam,
    }


def print_report(result: dict[str, Any]) -> None:
    print(f"Target:     {result['target_file']} ({result['target_count']} cameras)")
    print(f"Submission: {result['submission_file']} ({result['submission_count']} cameras)")
    if result["count_mismatch"]:
        print("WARNING: Camera count mismatch; evaluated first matched cameras only.")
    print("-" * 68)
    print(f"{'Cam':>4} | {'Pos (cm)':>10} | {'Angle (deg)':>12} | {'Yaw (deg)':>10} | {'Pitch (deg)':>11}")
    print("-" * 68)
    for c in result["per_camera"]:
        print(
            f"{c['camera_index']:>4} | "
            f"{c['pos_err_cm']:>10.2f} | "
            f"{c['angle_err_deg']:>12.2f} | "
            f"{c['yaw_err_deg']:>10.2f} | "
            f"{c['pitch_err_deg']:>11.2f}"
        )
    print("-" * 68)
    print(
        f"{'MEAN':>4} | "
        f"{result['mean_pos_err_cm']:>10.2f} | "
        f"{result['mean_angle_err_deg']:>12.2f} | "
        f"{result['mean_yaw_err_deg']:>10.2f} | "
        f"{result['mean_pitch_err_deg']:>11.2f}"
    )
    print(
        f"{'MAX':>4} | "
        f"{result['max_pos_err_cm']:>10.2f} | "
        f"{result['max_angle_err_deg']:>12.2f} |"
    )


def main() -> int:
    parser = argparse.ArgumentParser(description="Evaluate VR World Director user study camera poses.")
    parser.add_argument("--target", type=Path, required=True, help="Ground-truth target JSON file.")
    parser.add_argument("--submission", type=Path, required=True, help="Participant exported JSON file.")
    parser.add_argument("--json-out", type=Path, default=None, help="Optional path to save JSON report.")
    args = parser.parse_args()

    result = evaluate_pair(args.target, args.submission)
    print_report(result)

    if args.json_out is not None:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(result, indent=2), encoding="utf-8")
        print(f"\nSaved report to {args.json_out}")

    return 0


if __name__ == "__main__":
    sys.exit(main())
