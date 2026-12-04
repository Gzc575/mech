"""Read-only EtherNet/IP identity session for AB PLCs without an IO map."""
from ipaddress import IPv4Address
import secrets
import socket
import struct
import time


HEADER = struct.Struct("<HHII8sI")


def read_exact(connection, size):
    chunks = bytearray()
    while len(chunks) < size:
        part = connection.recv(size - len(chunks))
        if not part:
            raise ConnectionError("PLC 关闭了 EtherNet/IP 连接。")
        chunks.extend(part)
    return bytes(chunks)


class AbIdentitySession:
    def __init__(self, address):
        self.host = str(IPv4Address(address))
        self.session = 0
        self.connection = socket.create_connection((self.host, 44818), timeout=2)
        try:
            self.refresh()
            reply, session = self.exchange(0x65, b"\x01\x00\x00\x00")
            if reply != b"\x01\x00\x00\x00" or session == 0:
                raise ConnectionError("PLC 未确认 EtherNet/IP 会话。")
            self.session = session
        except Exception:
            self.connection.close()
            raise

    def exchange(self, command, payload=b""):
        context = secrets.token_bytes(8)
        self.connection.sendall(HEADER.pack(command, len(payload), 0, 0, context, 0) + payload)
        code, size, session, status, echoed, options = HEADER.unpack(read_exact(self.connection, HEADER.size))
        if code != command or status or echoed != context or options or size > 4096:
            raise ConnectionError("PLC EtherNet/IP 回包校验失败。")
        return read_exact(self.connection, size), session

    def refresh(self):
        data, _ = self.exchange(0x63)
        if len(data) < 6:
            raise ConnectionError("PLC 未返回有效的设备身份。")
        items, = struct.unpack_from("<H", data)
        offset = 2
        for _ in range(items):
            if offset + 4 > len(data):
                break
            kind, count = struct.unpack_from("<HH", data, offset)
            offset += 4
            body = data[offset:offset + count]
            if len(body) != count:
                break
            offset += count
            if kind != 0x000c or count < 34 or count < 34 + body[32]:
                continue
            vendor, category = struct.unpack_from("<HH", body, 18)
            if vendor != 1 or category != 14:
                raise ValueError("该地址的响应未确认为 Allen-Bradley PLC。")
            name = body[33:33 + body[32]].decode("ascii", errors="replace").strip()
            if not name:
                break
            self.model = name
            self.serial = f"{struct.unpack_from('<I', body, 28)[0]:08X}"
            self.sampled_at = time.monotonic()
            return
        raise ConnectionError("设备未返回有效的 Allen-Bradley PLC 身份。")

    def snapshot(self):
        if time.monotonic() - self.sampled_at >= 0.7:
            self.refresh()
        return dict(identity_only=True, di=0, do=0, di_length=0, do_length=0, port_space="plc",
                    mode=f"已连接 · {self.model} · {self.host} · 仅身份，待配置 DI/DO 标签")

    def close(self):
        try:
            if self.session:
                self.connection.sendall(HEADER.pack(0x66, 0, self.session, 0, secrets.token_bytes(8), 0))
        except OSError:
            pass
        finally:
            self.connection.close()
