"""Center discovery and direct-control routing tested with synthetic RPC only."""
import sys
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / '程序'))

from plc_io_tool import Worker
from station_io_config import discover_center_plcs


class CenterEntry(unittest.TestCase):
    def setUp(self):
        self.endpoint = '127.0.0.1:5308'
        self.a = dict(name='Cell-A', ip='127.0.0.1', port=5501)
        self.b = dict(name='Cell-B', ip='127.0.0.1', port=5502)
        self.status = dict(plc_type='ab', ip='192.0.2.10',
                           di_tag='In', do_tag='Out', heartbeat='HB',
                           di_length=8, do_length=8, connected=True,
                           cache_ok=True, cache_age_ms=50)
        self.worker = Worker()
        self.worker.emit = Mock()

    def services(self, kind):
        self.assertEqual(kind,'plc')
        return [self.a,self.b]

    def read(self, row, method):
        self.assertEqual(method, 'getPlcStatus')
        return dict(self.status, cache_age_ms=50 if row == self.a else 1200)

    def list_profiles(self):
        with patch('station_io_config.hub_services',
                   return_value=(self.endpoint, self.services, lambda row:row)), \
             patch('station_io_config.call', side_effect=self.read):
            return discover_center_plcs('suite',{})['devices']

    def test_discovery_without_project_and_read_only_session(self):
        ready, stale = self.list_profiles()
        self.assertTrue(ready['ready'])
        self.assertFalse(stale['ready'])
        self.assertIn('过期',stale['problem'])
        request = dict(action='connect', suite='suite',hub_address=self.endpoint,center_pick=ready)
        def rpc(method):
            if method == 'getPlcStatus':
                return self.status
            self.assertEqual(method,'getDigitalIo')
            return dict(digital_in=3,digital_out=0)
        with patch('station_io_config.hub_services',
                   return_value=(self.endpoint,self.services,lambda row:Mock())), \
             patch('plc_io_tool.OnlinePlcReadback.call',side_effect=rpc), \
             patch('plc_io_tool.InstalledAdapter') as direct:
            self.worker.command(request)
            self.assertEqual(self.worker.adapter.snapshot()['di'],3)
            with self.assertRaisesRegex(ValueError,'只读'):
                self.worker.command(dict(action='manual_enable',enabled=True))
            self.status['do_tag']='NewTag'
            with self.assertRaisesRegex(ConnectionError,'参数已变化'):
                self.worker.adapter.snapshot()
            direct.assert_not_called()

    def test_selected_service_moved(self):
        ready=self.list_profiles()[0]
        with patch('station_io_config.hub_services',return_value=(self.endpoint,lambda kind:[self.b],Mock())), \
             patch('plc_io_tool.InstalledAdapter') as direct:
            with self.assertRaisesRegex(ValueError,'已变化'):
                self.worker.command(dict(action='connect',suite='suite',hub_address=self.endpoint,center_pick=ready))
            self.assertIsNone(self.worker.adapter)
            direct.assert_not_called()

    def test_saved_direct_config_has_no_center_dependency(self):
        config = dict(plc_type='ab')
        device=Mock()
        device.read_only=False
        device.snapshot.return_value=dict(di=0,do=0,di_length=8,do_length=8)
        with patch('station_io_config.read_config',return_value=config), \
             patch('station_io_config.validate',return_value=config), \
             patch('station_io_config.hub_services') as center, \
             patch('plc_io_tool.InstalledAdapter',return_value=device) as create:
            self.worker.command(dict(action='connect',suite='suite',path='known.json',force_direct=True))
            create.assert_called_once_with('suite',config,force_direct=True)
            self.assertEqual(self.worker.manual.remaining(),0)
            device.write.assert_not_called()
            self.worker.command(dict(action='manual_enable',enabled=True))
            self.assertGreater(self.worker.manual.remaining(),0)
            device.write.assert_not_called()
            center.assert_not_called()


if __name__ == '__main__':
    unittest.main()
