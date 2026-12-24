from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from package_clean import EXECUTABLE, MODEL_ASSETS, PROFILE_MARKER, PROGRAM_PAGE, ROOT, TEACHING_PAGE, package, runtime_files, write_bundled_runtimes


class CleanPackageTests(unittest.TestCase):
    def test_release_excludes_old_workspace_data_and_disables_the_embedded_model(self):
        with TemporaryDirectory() as scratch:
            folder = Path(scratch)
            root = folder / "source"
            root.mkdir()
            for name in runtime_files(ROOT):
                if name == EXECUTABLE:
                    continue
                target = root / name
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(ROOT / name, target)
            (root / EXECUTABLE).write_bytes(b"test fixture")
            manifest = "IoBoard/runtime-files.txt"
            (root / manifest).parent.mkdir()
            (root / manifest).write_text("runtime/pythonw.exe\n", encoding="utf-8")
            io_runtime = root / "IO总表/runtime"
            io_runtime.mkdir(parents=True)
            (io_runtime / "pythonw.exe").write_bytes(b"IO runtime fixture")
            old_files = (
                "settings.json", "io_settings.json", "station-setup.json",
                "程序/settings.json", "界面/旧站.msoln", "程序/cache/private.py",
                "旧方案/Viz-Workflow.viz", "旧方案/工件识别.vis",
                "离线机器人模型/GP12/gp12.urdf", "model_library/夹具.stl",
                "model_library/工件.obj", "logs/old.log", "data/history.json",
                "界面/程序示教/fanuc/model.js", "界面/程序示教/fanuc/LR-Mate-200iD.model.json",
            )
            for name in old_files:
                file = root / name
                file.parent.mkdir(parents=True, exist_ok=True)
                file.write_text("old workspace", encoding="utf-8")
            subprocess.run(["git", "init", "-q", str(root)], check=True)
            subprocess.run(["git", "-C", str(root), "add", "."], check=True)
            first = package(root, folder / "first.zip")
            second = package(root, folder / "second.zip")
            with ZipFile(first) as release, ZipFile(second) as another:
                self.assertTrue(set(old_files).isdisjoint(release.namelist()))
                self.assertIn("程序/solution_transfer.py", release.namelist())
                self.assertIn("界面/程序示教/fanuc/diagnostics.js", release.namelist())
                html = release.read(TEACHING_PAGE).decode()
                self.assertEqual(MODEL_ASSETS.search(html).group(),
                                 '<script id="model-assets" type="application/json">null</script>')
                self.assertIn('<meta name="gzc-clean-delivery">', release.read(PROGRAM_PAGE).decode())
                self.assertNotEqual(release.read(PROFILE_MARKER), another.read(PROFILE_MARKER))
                self.assertGreater((root / TEACHING_PAGE).stat().st_size, len(html.encode()))
            with self.assertRaises(FileExistsError):
                package(root, first)


    def test_runtime_copy_keeps_only_the_two_environments(self):
        with TemporaryDirectory() as scratch:
            root = Path(scratch)
            source = root / "known.zip"
            with ZipFile(source, "w") as prior:
                prior.writestr("MECH-GZC/运行环境/python.exe", b"export fixture")
                prior.writestr("MECH-GZC/定位运行环境/python.exe", b"scene fixture")
                prior.writestr("MECH-GZC/data/history.json", b"private fixture")
            with ZipFile(root / "test.zip", "w") as result:
                write_bundled_runtimes(result, source)
            with ZipFile(root / "test.zip") as result:
                self.assertEqual(set(result.namelist()), {"运行环境/python.exe", "定位运行环境/python.exe"})
            with ZipFile(source, "w") as prior:
                prior.writestr("运行环境/python.exe", b"export fixture")
            with ZipFile(root / "missing.zip", "w") as result:
                with self.assertRaisesRegex(ValueError, "定位运行环境"):
                    write_bundled_runtimes(result, source)


if __name__ == "__main__":
    unittest.main()
