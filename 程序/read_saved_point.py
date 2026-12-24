"""Resolve a named GZC teaching point for offline program generation."""

import argparse
import json
import math
from pathlib import Path


def read_saved_point(filename, name, robot_model):
    """Read one point, preserving joint degrees and the saved tool definition."""
    doc = json.loads(Path(filename).read_text(encoding="utf-8-sig"))
    if doc.get("format") != "gzc-teaching-points-v1" or doc.get("model") != robot_model:
        raise ValueError("点位文件格式或机器人型号不匹配。")
    matches = [point for point in doc["points"] if point["name"] == name]
    if len(matches) != 1:
        raise ValueError("点名未找到或重复，请使用唯一的保存点名称。")
    point = matches[0]
    for field in ("joints_deg", "tcp_xyz_mm_rxyz_deg"):
        values = point[field]
        if not isinstance(values, list) or len(values) != 6 or not all(
            type(value) in (int, float) and math.isfinite(value) for value in values
        ):
            raise ValueError("保存点的六轴数据或 TCP 无效。")
    if point["frame"] not in ("flange", "tcp"):
        raise ValueError("保存点的移动基准无效。")
    return {"model": robot_model, **point}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("file")
    parser.add_argument("name")
    parser.add_argument("--model", required=True)
    args = parser.parse_args()
    try:
        print(json.dumps(read_saved_point(args.file, args.name, args.model), ensure_ascii=False))
    except (OSError, TypeError, KeyError, ValueError) as error:
        parser.exit(2, str(error) + "\n")
