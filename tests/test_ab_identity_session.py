import socket
import struct
import sys
import threading
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "程序"))
from ab_identity_session import HEADER, read_exact
from direct_io import DirectWorker


class IdentityOnlyTest(unittest.TestCase):
    def fake_controller(self, vendor, verify):
        errors = []
        received = []
        listener = socket.socket()
        listener.bind(("127.0.0.1", 0))
        listener.listen(1)
        listener.settimeout(3)

        def serve():
            try:
                with listener.accept()[0] as connection:
                    connection.settimeout(3)
                    while True:
                        try:
                            header = read_exact(connection, HEADER.size)
                        except ConnectionError:
                            break
                        command, size, session, status, context, options = HEADER.unpack(header)
                        received.append(command)
                        data = read_exact(connection, size)
                        if command == 0x63:
                            name = b"Compact GuardLogix fixture"
                            item = bytearray(34 + len(name))
                            struct.pack_into("<HH", item, 18, vendor, 14)
                            struct.pack_into("<I", item, 28, 0xAABBCCDD)
                            item[32] = len(name)
                            item[33:33 + len(name)] = name
                            answer = struct.pack("<HHH", 1, 0x0c, len(item)) + item
                            response_session = 0
                        elif command == 0x65:
                            self.assertEqual(data, b"\x01\x00\x00\x00")
                            answer, response_session = data, 7
                        elif command == 0x66:
                            self.assertEqual(session, 7)
                            break
                        else:
                            self.fail(f"Unexpected service {command}")
                        packet = HEADER.pack(command, len(answer), response_session, 0, context, 0) + answer
                        connection.sendall(packet[:11])
                        connection.sendall(packet[11:])
            except Exception as error:
                errors.append(error)

        server = threading.Thread(target=serve, daemon=True)
        server.start()
        open_connection = socket.create_connection
        try:
            with patch("ab_identity_session.socket.create_connection", side_effect=
                       lambda address, timeout: open_connection(listener.getsockname(), timeout)):
                verify()
        finally:
            server.join(timeout=4)
            listener.close()
        self.assertFalse(server.is_alive())
        self.assertEqual(errors, [])
        return received

    def test_connect_without_file_and_block_all_output(self):
        worker = DirectWorker()
        with patch.object(worker, "emit") as emit:
            def verify():
                worker.command(dict(action="connect_direct", device="plc", host="127.0.0.1", identity_only=True))
                state = emit.call_args.kwargs
                self.assertTrue(state["identity_only"])
                self.assertEqual((state["di_length"], state["do_length"]), (0, 0))
                self.assertIn("Compact GuardLogix fixture", state["mode"])
                worker.adapter.sampled_at -= 2
                self.assertTrue(worker.adapter.snapshot()["identity_only"])
                for command in (dict(action="manual_enable", enabled=True),
                                dict(action="manual_toggle", port=0, target=1, expected=0)):
                    with self.assertRaisesRegex(ValueError, "身份只读"):
                        worker.command(command)
                worker.command(dict(action="disconnect"))
                self.assertIsNone(worker.adapter)

            self.assertEqual(self.fake_controller(1, verify), [0x63, 0x65, 0x63, 0x66])

    def test_other_vendor_is_not_connected_as_ab(self):
        worker = DirectWorker()
        def verify():
            with self.assertRaisesRegex(ValueError, "未确认为 Allen-Bradley"):
                worker.command(dict(action="connect_direct", device="plc", host="127.0.0.1", identity_only=True))
            self.assertIsNone(worker.adapter)

        self.assertEqual(self.fake_controller(7, verify), [0x63])


if __name__ == "__main__":
    unittest.main()
