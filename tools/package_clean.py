"""Package the Windows executable and shipped runtime resources for a fresh installation."""
import argparse
import os
from pathlib import Path, PurePosixPath
import re
import subprocess
from tempfile import TemporaryDirectory
import uuid
from zipfile import ZIP_DEFLATED, ZipFile


ROOT = Path(__file__).resolve().parents[1]
EXECUTABLE = "MECH-GZC.exe"
PROFILE_MARKER = "clean-delivery.id"
TEACHING_PAGE = "界面/程序示教/index.html"
PROGRAM_PAGE = "界面/程序示教/program.html"
MODEL_ASSETS = re.compile(r'(<script id="model-assets" type="application/json">).*?(</script>)', re.S)
RUNTIME_FILES = {
    "app-icon.ico", "app-icon.png", "Microsoft.Web.WebView2.Core.dll",
    "Microsoft.Web.WebView2.Wpf.dll", "WebView2Loader.dll", "机器人控制支持清单.json",
    "程序/camera_model_catalog.json", "程序/robot_model_catalog.json",
    "程序/EyeCapture.exe", "程序/VizCameraSelection.exe", "程序/VizNativeSelection.exe",
    "程序/Interop.UIAutomationClient.dll", "程序/estun_program_sdk.ps1",
    "程序/licenses/Interop.UIAutomationClient.txt", "程序/机器人控制服务接口.txt",
    "程序/YMConnect/ConvertGp12Pulses.dll", "程序/YMConnect/ReadYaskawaTeachState.dll",
    "程序/YMConnect/ConvertGp12Pulses.runtimeconfig.json",
    "程序/YMConnect/ReadYaskawaTeachState.runtimeconfig.json",
    "程序/YMConnect/YMConnect.dll", "程序/YMConnect/YMConnect_CS.dll", "程序/YMConnect/LICENSE.txt",
    TEACHING_PAGE, PROGRAM_PAGE, "界面/程序示教/records.js",
    "界面/程序示教/panel-sizes.js", "界面/程序示教/WebView2-License.txt",
    "手机页面/app-icon.png", "手机页面/mobile.css", "手机页面/mobile.html", "手机页面/mobile.js",
}


def runtime_files(root):
    raw = subprocess.check_output(["git", "-C", str(root), "ls-files", "-z", "--", "程序", "界面"])
    tracked = (PurePosixPath(name) for name in raw.decode("utf-8").split("\0") if name)
    code = {
        str(path) for path in tracked if len(path.parts) == 2 and (
            (path.parts[0] == "程序" and path.suffix == ".py" and not path.name.startswith("test_"))
            or (path.parts[0] == "界面" and path.suffix == ".xaml")
        )
    }
    return sorted(RUNTIME_FILES | code | {EXECUTABLE})


def write_runtime(archive, root, name):
    source = root / name
    if source.is_symlink() or not source.resolve(strict=True).is_relative_to(root):
        raise ValueError(f"打包文件必须位于源码目录内：{name}")
    if name == TEACHING_PAGE:
        html, replaced = MODEL_ASSETS.subn(r"\g<1>null\g<2>", source.read_text(encoding="utf-8"))
        if replaced != 1:
            raise ValueError("未找到唯一的示教模型数据块，无法确认交付包为空白。")
        archive.writestr(name, html)
    elif name == PROGRAM_PAGE:
        html = source.read_text(encoding="utf-8")
        charset = '<meta charset="utf-8">'
        if html.count(charset) != 1:
            raise ValueError("无法写入空白程序页的交付标记。")
        archive.writestr(name, html.replace(charset, charset+'\n<meta name="gzc-clean-delivery">', 1))
    else:
        archive.write(source, name)


def package(root, output):
    root = root.resolve(strict=True)
    output = output.absolute()
    if output.exists():
        raise FileExistsError(f"交付包已存在：{output}")
    if not (root / EXECUTABLE).is_file():
        raise FileNotFoundError("缺少 MECH-GZC.exe，请先在 Windows 构建。")
    with TemporaryDirectory(prefix=".gzc-delivery-", dir=output.parent) as scratch:
        pending = Path(scratch) / output.name
        with ZipFile(pending, "w", compression=ZIP_DEFLATED, compresslevel=6) as archive:
            for name in runtime_files(root):
                write_runtime(archive, root, name)
            archive.writestr(PROFILE_MARKER, uuid.uuid4().hex + "\n")
        with ZipFile(pending) as archive:
            bad = archive.testzip()
            if bad:
                raise ValueError(f"交付包校验失败：{bad}")
        # Windows rename refuses to overwrite. A hard link provides the same
        # no-replace publication when checking package contents on Linux.
        if os.name == "nt":
            pending.rename(output)
        else:
            os.link(pending, output)
    return output


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    print(package(ROOT, args.output))
