import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "程序"))
from solution_transfer import transfer
from solution_export import Document, make_exporter
from virtual_project_export import encode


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

    def camera_solution(self):
        self.manifest.write_text(json.dumps(dict(vis_projects={'left':1,'right':2},viz_project='viz')))
        captures = self.source.parent / 'captures'
        (captures/'serial-color').mkdir(parents=True)
        (captures/'serial-color'/'rgb_image_1.jpg').write_bytes(b'frame')
        (captures/'work').mkdir()
        (captures/'work'/'unrelated.dll').write_bytes(b'private')
        for project in ('left','right'):
            folder=self.source/project
            folder.mkdir()
            eye=dict(virtualMode=True,dataPath='../../captures',cameraId='A',virtualCalibGroupName='C')
            (folder/(project+'.vis')).write_bytes(encode(dict(steps=[dict(MechEye=eye,roiPath='DL_ROI')])))
            (folder/'DL_ROI.json').write_text('{}')
        (self.source/'viz').mkdir()
        (self.source/'viz'/'viz.viz').write_bytes(encode(dict(mission=dict(tasks=[1],transitions=[]))))

    def test_shared_camera_only_and_one_publication(self):
        self.camera_solution()
        result=transfer(self.source, self.target, create=True)
        self.assertTrue(result['published'])
        self.assertEqual(list(self.target.rglob('rgb_image_1.jpg')),
                         [self.target/'resource/data/captures/serial-color/rgb_image_1.jpg'])
        self.assertFalse(list(self.target.rglob('unrelated.dll')))
        self.assertTrue((self.target/'left/DL_ROI.json').exists())
        self.assertEqual(Document(self.target/'viz/viz.viz').obj['mission']['tasks'], [1])
        self.assertFalse(list(self.source.parent.glob('.gzc-*')))
        for project in ('left','right'):
            eye=Document(self.target/project/(project+'.vis')).obj['steps'][0]['MechEye']
            self.assertEqual(eye['dataPath'],'../resource/data/captures')

    def test_runtime_no_data_preserves_camera_and_ignores_stale_date_selection(self):
        self.camera_solution()
        plan=make_exporter(self.source,'runtime_no_data',data_selection=[{'name':'stale'}]).plan()
        self.assertEqual(plan.report()['data_file_count'],0)
        self.assertEqual(len(plan.report()['data_excluded_references']),2)
        plan.export(self.target,make_zip=False)
        for name in ('left/left.vis','right/right.vis','viz/viz.viz'):
            self.assertEqual((self.target/name).read_bytes(),(self.source/name).read_bytes())
        self.assertFalse(list(self.target.rglob('*.jpg')))
        self.assertFalse(list(self.target.rglob('*.dll')))

    def test_failure_before_publish_leaves_no_target(self):
        self.camera_solution()
        with patch('solution_export.publish_move', side_effect=PermissionError('busy')) as move:
            with self.assertRaises(PermissionError):
                transfer(self.source,self.target,create=True)
            self.assertEqual(move.call_count,1)
        self.assertFalse(self.target.exists())
        self.assertFalse(list(self.source.parent.glob('.gzc-*')))
        self.assertTrue((self.source/'viz/viz.viz').exists())

    def test_complete_solution_still_copies_immediately(self):
        self.manifest.write_text("{}", encoding="utf-8")
        result = transfer(self.source, self.target, create=True)
        self.assertTrue(result["published"])
        self.assertEqual(result["missing"], 0)


if __name__ == "__main__":
    unittest.main()
