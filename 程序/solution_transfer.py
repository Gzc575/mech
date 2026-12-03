"""Create a checked solution copy outside the source tree."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from solution_export import Exporter, inside, normal, io_path, publish_move


def solution_plan(source, destination):
    source = normal(source).resolve(strict=True)
    requested = normal(destination)
    parent = requested.parent.resolve(strict=True)
    if not parent.is_dir() or requested.name in ("", ".", ".."):
        raise ValueError("请选择已存在的目标父目录，并填写副本名称。")
    target = parent / requested.name
    if inside(target, source) or inside(source, target):
        raise ValueError("目标必须在原方案目录之外。")
    if os.path.lexists(io_path(target)):
        raise ValueError("目标目录已存在，请换一个副本名称。")
    plan = Exporter(source).plan()
    report = plan.report()
    digest = hashlib.sha256()
    for path, copied in sorted(plan.files.values(), key=lambda entry: str(entry[1])):
        info = os.stat(io_path(path))
        digest.update(json.dumps((str(path), str(copied), info.st_size, info.st_mtime_ns), ensure_ascii=False).encode("utf-8"))
        if path.suffix.lower() in {".vis", ".viz", ".json", ".msoln", ".py"} or path.name == ".msoln":
            with open(io_path(path), "rb") as handle:
                for chunk in iter(lambda: handle.read(256 * 1024), b""):
                    digest.update(chunk)
    return source, target, plan, report, digest.hexdigest()


def summary(source, target, report, stamp):
    def entry(problem):
        return {key: problem.get(key, "") for key in ("file", "value", "reason")}
    return {
        "type": "result", "source": str(source), "destination": str(target), "stamp": stamp,
        "files": report["files"], "bytes": report["bytes"], "rewrites": len(report["rewrites"]),
        "recipes": len(report["recipes"]), "blocked": len(report["problems"]),
        "review": len(report["review_items"]), "issues": [entry(x) for x in (report["problems"] + report["review_items"])[:40]],
    }


def transfer(source, destination, expected=None, *, create=False, progress=None):
    if progress:
        progress("检查方案依赖", "", 0, 0)
    source, target, plan, report, stamp = solution_plan(source, destination)
    result = summary(source, target, report, stamp)
    if expected is None and (not create or report["problems"]):
        return result
    if expected is not None and expected != stamp:
        raise ValueError("方案内容或依赖已变化，请重新检查。")
    if report["problems"]:
        raise ValueError("存在缺失或无效的必要依赖，请先处理检查结果。")
    if progress:
        progress("准备目标目录", "", 0, 0)
    # Staging and final publication stay on the same destination filesystem.
    with tempfile.TemporaryDirectory(prefix=".gzc-transfer-", dir=str(target.parent)) as scratch:
        scratch = Path(scratch).resolve(strict=True)
        if scratch.parent != target.parent or inside(scratch, source):
            raise ValueError("暂存目录超出目标范围。")
        candidate = scratch / target.name
        plan.export(candidate, make_zip=False, progress=progress)
        if progress:
            progress("生成正式目录", "", report["files"], report["files"])
        if inside(target.resolve(strict=False), source):
            raise ValueError("目标路径已改变，请重新选择。")
        publish_move(candidate, target)
    result["published"] = True
    return result


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("source")
    parser.add_argument("destination")
    parser.add_argument("--stamp")
    parser.add_argument("--create", action="store_true")
    args = parser.parse_args()
    def progress(stage, file, done, total):
        print(json.dumps(dict(type="progress", stage=stage, file=file, done=done, total=total), ensure_ascii=True), flush=True)

    try:
        result = transfer(args.source, args.destination, args.stamp, create=args.create, progress=progress if args.create else None)
    except Exception as error:
        print(json.dumps({"type": "error", "message": str(error)}, ensure_ascii=True))
        return 1
    print(json.dumps(result, ensure_ascii=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
