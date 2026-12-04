import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "程序"))
from solution_transfer import transfer


class SolutionTransferTests(unittest.TestCase):
    def setUp(self):
        scratch = TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.source = Path(scratch.name) / "source"
        self.source.mkdir()
        self.target = Path(scratch.name) / "copy"
        self.manifest = self.source / ".msoln"

    def write_missing(self, adapter="missing-adapter", **extra):
        data = {"comm_setting": {"interface": {"project_dir": adapter}}, **extra}
        self.manifest.write_text(json.dumps(data), encoding="utf-8")

    def test_missing_dependency_requires_confirmation_and_is_reported(self):
        self.write_missing()
        original = self.manifest.read_bytes()
        checked = transfer(self.source, self.target, create=True)
        self.assertTrue(checked["can_continue"])
        self.assertFalse(self.target.exists())
        with self.assertRaises(ValueError):
            transfer(self.source, self.target, create=True, allow_missing=True)
        result = transfer(self.source, self.target, checked["stamp"], create=True, allow_missing=True)
        self.assertTrue(result["published"])
        self.assertEqual(result["missing"], 1)
        self.assertIn("missing-adapter", (self.target / "导出说明.txt").read_text(encoding="utf-8-sig"))
        self.assertEqual(self.manifest.read_bytes(), original)

    def test_invalid_project_still_blocks(self):
        self.write_missing(vis_projects={"missing-project": {}})
        checked = transfer(self.source, self.target, create=True)
        self.assertFalse(checked["can_continue"])
        with self.assertRaises(ValueError):
            transfer(self.source, self.target, checked["stamp"], create=True, allow_missing=True)
        self.assertFalse(self.target.exists())

    def test_stale_confirmation_cannot_publish(self):
        self.write_missing()
        checked = transfer(self.source, self.target, create=True)
        self.write_missing("different-missing-adapter")
        with self.assertRaisesRegex(ValueError, "已变化"):
            transfer(self.source, self.target, checked["stamp"], create=True, allow_missing=True)
        self.assertFalse(self.target.exists())

    def test_complete_solution_still_copies_immediately(self):
        self.manifest.write_text("{}", encoding="utf-8")
        result = transfer(self.source, self.target, create=True)
        self.assertTrue(result["published"])
        self.assertEqual(result["missing"], 0)


if __name__ == "__main__":
    unittest.main()
