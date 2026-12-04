from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
from package_clean import EXECUTABLE, MODEL_ASSETS, PROFILE_MARKER, PROGRAM_PAGE, ROOT, TEACHING_PAGE, package, runtime_files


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
            old_files = ("程序/settings.json", "界面/旧站.msoln", "程序/cache/private.py",
                         "离线机器人模型/GP12/gp12.urdf", "data/history.json")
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
                html = release.read(TEACHING_PAGE).decode()
                self.assertEqual(MODEL_ASSETS.search(html).group(),
                                 '<script id="model-assets" type="application/json">null</script>')
                self.assertIn('<meta name="gzc-clean-delivery">', release.read(PROGRAM_PAGE).decode())
                self.assertNotEqual(release.read(PROFILE_MARKER), another.read(PROFILE_MARKER))
                self.assertGreater((root / TEACHING_PAGE).stat().st_size, len(html.encode()))
            with self.assertRaises(FileExistsError):
                package(root, first)


if __name__ == "__main__":
    unittest.main()
