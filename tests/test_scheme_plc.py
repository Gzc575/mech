"""Scheme PLC tests use only synthetic services and temporary files."""
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / '程序'))
from plc_io_tool import Worker
from station_io_config import verify_plc_sample


class SchemePlc(unittest.TestCase):
    def setUp(self):
        self.cfg = dict(plc_type='ab', service_name='CellA',
                        ab=dict(ip='192.0.2.10', di_tag='Inputs', do_tag='Outputs', heartbeat_tag='Heartbeat'))
        self.status = dict(plc_type='ab', ip='192.0.2.10', di_tag='Inputs', do_tag='Outputs',
                           heartbeat='Heartbeat', cache_ok=True, cache_age_ms=250, connected=True,
                           di_length=8, do_length=8)

    def test_address_tags_and_freshness(self):
        self.assertEqual(verify_plc_sample(self.status, self.cfg), self.status)
        for bad in (dict(do_tag='Other'), dict(ip='192.0.2.11'), dict(cache_age_ms=None),
                    dict(cache_age_ms=-10), dict(cache_age_ms=1001), dict(connected=False)):
            with self.assertRaises(ValueError):
                verify_plc_sample(dict(self.status, **bad), self.cfg)

    def test_reuse_or_stop_without_opening_a_backend(self):
        with tempfile.TemporaryDirectory() as folder:
            path=Path(folder)/'plc_io_config.json'
            path.touch()
            worker=Worker()
            worker.emit=Mock()
            args=dict(action='connect',path=str(path),suite=folder,scheme_root=folder)
            def rpc(method):
                if method=='getPlcStatus':
                    return self.status
                self.assertEqual(method,'getDigitalIo')
                return dict(digital_in=1,digital_out=0)
            services=lambda kind:[dict(name='CellA')]
            with patch('station_io_config.solution',return_value=(Path(folder),path,Path(folder))), \
                 patch('station_io_config.read_config',return_value=self.cfg), \
                 patch('station_io_config.validate',return_value=self.cfg), \
                 patch('station_io_config.native_clients',return_value=(None,services,Mock())), \
                 patch('plc_io_tool.load_io_config',return_value=self.cfg), \
                 patch('plc_io_tool.display_mapping',return_value={}), \
                 patch('plc_io_tool.OnlinePlcReadback.call',side_effect=rpc), \
                 patch('plc_io_tool.InstalledAdapter') as direct:
                self.status['cache_age_ms']=1500
                with self.assertRaises(ValueError):
                    worker.command(args)
                self.assertIsNone(worker.adapter)
                self.status['cache_age_ms']=25
                worker.command(args)
                self.assertTrue(worker.adapter.read_only)
                self.assertEqual(worker.adapter.snapshot()['di'],1)
                direct.assert_not_called()


if __name__=='__main__':
    unittest.main()
