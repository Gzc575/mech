"""Create a checked solution copy outside the source tree."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from solution_export import Exporter, inside, io_path, normal, read


def hidden(folder, enabled):
    if os.name != 'nt':
        return
    import ctypes
    from ctypes import wintypes
    set_attrs = ctypes.WinDLL('kernel32', use_last_error=True).SetFileAttributesW
    set_attrs.argtypes = (wintypes.LPCWSTR, wintypes.DWORD)
    set_attrs.restype = wintypes.BOOL
    # Only change the newly allocated staging directory, never its children.
    if not set_attrs(io_path(folder), 2 if enabled else 128):
        raise ctypes.WinError(ctypes.get_last_error())


class TransferExporter(Exporter):
    """Check the staged tree before a single same-volume rename."""
    def finalize_export(self, folder):
        # Verify the complete inventory including binary models, not just rewritten references.
        for key, (src, dest) in self.files.items():
            path = folder / dest
            if key in self.documents:
                expected = self.documents[key][1]
            else:
                expected = self.script_contents.get(key)
            if expected is not None:
                ok = read(path) == expected
            else:
                ok = os.stat(io_path(path)).st_size == os.stat(io_path(src)).st_size
            if not ok:
                raise ValueError("副本文件不完整："+str(dest))
            if src.suffix.casefold() == '.viz' and not isinstance(self.document_objects.get(key), dict):
                raise ValueError("Viz 工程内容无效："+str(dest))
        project = self.manifest.get('viz_project')
        if project and not any(dest.parent == Path(project) and dest.suffix.lower()=='.viz'
                               for _, dest in self.files.values()):
            raise ValueError('缺少 Viz 主文件：'+str(project))

    def before_publish(self, folder):
        hidden(folder, False)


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
    plan = TransferExporter(source).plan()
    report = plan.report()
    digest = hashlib.sha256()
    digest.update(json.dumps((str(source), str(target), report["problems"]), ensure_ascii=False,
                             sort_keys=True).encode("utf-8"))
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
    problems = report["problems"]
    missing = report["missing_dependencies"]
    return {
        "type": "result", "source": str(source), "destination": str(target), "stamp": stamp,
        "files": report["files"], "bytes": report["bytes"], "rewrites": len(report["rewrites"]),
        "recipes": len(report["recipes"]), "blocked": len(problems), "missing": len(missing),
        "can_continue": bool(missing) and not report["blocking_errors"],
        "review": len(report["review_items"]), "issues": [entry(x) for x in problems + report["review_items"]],
    }


def transfer(source, destination, expected=None, *, create=False, allow_missing=False, progress=None):
    if progress:
        progress("检查方案依赖", "", 0, 0)
    source, target, plan, report, stamp = solution_plan(source, destination)
    result = summary(source, target, report, stamp)
    if allow_missing and (not create or expected is None):
        raise ValueError("请先检查并确认缺失依赖后再继续转移。")
    if expected is None and (not create or report["problems"]):
        return result
    if expected is not None and expected != stamp:
        raise ValueError("方案内容或依赖已变化，请重新检查。")
    if report["problems"] and not (allow_missing and result["can_continue"]):
        raise ValueError("存在缺失或无效的必要依赖，请先处理检查结果。")
    if progress:
        progress("准备目标目录", "", 0, 0)
    # Staging and final publication stay on the same destination filesystem.
    with tempfile.TemporaryDirectory(prefix=".gzc-", dir=str(target.parent)) as scratch:
        scratch = Path(scratch).resolve(strict=True)
        if scratch.parent != target.parent or inside(scratch, source):
            raise ValueError("暂存目录超出目标范围。")
        hidden(scratch, True)
        plan.export(target, make_zip=False, allow_missing=allow_missing, progress=progress,
                    staging=scratch, checked_report=report)
    result["published"] = True
    return result


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("source")
    parser.add_argument("destination")
    parser.add_argument("--stamp")
    parser.add_argument("--create", action="store_true")
    parser.add_argument("--allow-missing", action="store_true")
    args = parser.parse_args()
    import time
    last_stage, last_update = '', 0
    def progress(stage, file, done, total):
        nonlocal last_stage, last_update
        now = time.monotonic()
        if stage == last_stage and done < total-1 and now-last_update < .1:
            return
        last_stage, last_update = stage, now
        print(json.dumps(dict(type="progress", stage=stage, file=file, done=done, total=total), ensure_ascii=True), flush=True)

    try:
        result = transfer(args.source, args.destination, args.stamp, create=args.create,
                          allow_missing=args.allow_missing, progress=progress if args.create else None)
    except Exception as error:
        print(json.dumps({"type": "error", "message": str(error)}, ensure_ascii=True))
        return 1
    print(json.dumps(result, ensure_ascii=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
