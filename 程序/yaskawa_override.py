"""Audited YRC external-override route. File operations expose download only."""
import hashlib
import math
import re
import socket
import struct
import time


def cio_digest(raw):
    text = raw.decode('ascii')
    canonical = '\n'.join(re.sub(r'\s+', '', line).upper()
                          for line in text.splitlines() if line.strip())
    return hashlib.sha256(canonical.encode('ascii')).hexdigest()


def parameters(raw, heading):
    lines = raw.decode('ascii').splitlines()
    if lines.count(heading) != 1:
        raise ValueError('参数段缺失或重复：' + heading)
    result = []
    for line in lines[lines.index(heading) + 1:]:
        if line.startswith('/'):
            break
        if line.strip():
            result.extend(int(value) for value in line.split(','))
    return result


def integer(value, low, high, label):
    if isinstance(value, bool):
        raise ValueError(label + '须为整数。')
    value = float(value)
    if not math.isfinite(value) or value != int(value) or not low <= value <= high:
        raise ValueError('%s须为 %s～%s 的整数。' % (label, low, high))
    return int(value)


def route_profile(value, host):
    if not isinstance(value, dict) or value.get('enabled') is not True:
        return None
    if value.get('format') != 'gzc.yrc-override-route.v1':
        raise ValueError('不是已审阅的安川倍率通道配置。')
    if str(value.get('expected_host', '')).casefold() != host.casefold():
        raise ValueError('倍率通道配置绑定的机器人地址与当前连接不同。')
    digest = str(value.get('expected_cio_digest', ''))
    if not re.fullmatch(r'[0-9a-f]{64}', digest):
        raise ValueError('倍率通道配置缺少已审阅梯形图指纹。')
    if value.get('disconnect_policy') != 'hold_last':
        raise ValueError('当前接入方案要求断网保持倍率。')
    return dict(network_group=integer(value.get('network_group'), 2701, 2956, '网络输入字节'),
                input_group=integer(value.get('input_group'), 1, 512, '通用输入组'),
                file_port=integer(value.get('file_port', 10041), 1, 65535, '文件端口'),
                expected_cio_digest=digest, expected_host=host, disconnect_policy='hold_last',
                exclusive_confirmed=value.get('exclusive_confirmed') is True)


def file_packet(name=b'', block=0, ack=0):
    return b'YERC' + struct.pack('<HHBBBBI8sHHBBH', 32, len(name), 3,
                                2, ack, 173, block, b'99999999', 0, 0, 0, 0x16, 0) + name


def download(host, port, name, deadline_seconds=90):
    if name not in ('ALL.PRM', 'CIOPRG.LST'):
        raise ValueError('只允许下载倍率核对所需的参数和 IO 程序。')
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.settimeout(4)
    sock.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 2 * 1024 * 1024)
    result = bytearray()
    sequence = 0
    last = None
    started = time.monotonic()
    try:
        sock.connect((host, port))
        sock.send(file_packet(name.encode('ascii')))
        while time.monotonic() - started < deadline_seconds:
            reply = sock.recv(65535)
            if (len(reply) < 32 or reply[:4] != b'YERC' or
                    struct.unpack_from('<H', reply, 4)[0] != 32 or
                    reply[9:12] != bytes([2, 1, 173]) or reply[24] != 0x96 or
                    len(reply) != 32 + struct.unpack_from('<H', reply, 6)[0]):
                raise ValueError('控制柜文件应答不匹配。')
            if reply[25]:
                raise ValueError('控制柜拒绝文件读取：%02X/%04X。' %
                                 (reply[25], struct.unpack_from('<H', reply, 28)[0]))
            block = struct.unpack_from('<I', reply, 12)[0]
            number = block & 0x7fffffff
            if number == sequence and number > 0 and reply[32:] == last:
                sock.send(file_packet(block=block, ack=1))
                continue
            if number != sequence + 1:
                raise ValueError('控制柜文件分包顺序不匹配。')
            last = reply[32:]
            result.extend(last)
            sequence = number
            if len(result) > 16 * 1024 * 1024:
                raise ValueError('控制柜核对文件超过 16 MiB。')
            sock.send(file_packet(block=block, ack=1))
            if block & 0x80000000:
                if not result:
                    raise ValueError('控制柜返回空核对文件。')
                return bytes(result)
        raise TimeoutError('控制柜文件读取超时，倍率写入保持锁定。')
    finally:
        sock.close()


def audit(route, parameter_file, cio_file):
    s2 = parameters(parameter_file, '///S2C')
    s4 = parameters(parameter_file, '///S4C')
    if len(s2) <= 701 or len(s4) <= 295:
        raise ValueError('控制柜参数段长度不足。')
    expected_line = 'BMOV#%05d,1,#%05d' % (route['network_group'] * 10,
                                           route['input_group'] * 10)
    normalized = [re.sub(r'\s+', '', line).upper()
                  for line in cio_file.decode('ascii').splitlines() if line.strip()]
    issues = []
    if not route['exclusive_confirmed']:
        issues.append('尚未确认此网络字节由本通道独占使用')
    if s4[287] != route['input_group']:
        issues.append('S4C287 当前为 %d，需要为 %d' % (s4[287], route['input_group']))
    if any(s4[288:296]):
        issues.append('S4C288～295 需要全部为 0（二进制百分比）')
    if cio_digest(cio_file) != route['expected_cio_digest']:
        issues.append('当前 IO 程序与已审阅的梯形图指纹不同')
    matching = [i for i, line in enumerate(normalized) if line == expected_line]
    if len(matching) != 1 or not matching[0] or normalized[matching[0] - 1] != 'STR#70017':
        issues.append('未找到唯一且按上电条件执行的专用字节映射')
    can_initialize = not issues and s2[701] == 0
    if s2[701] != 1:
        issues.append('S2C701 当前为 %d，需要为 1；请先在伺服关闭时初始化通道' % s2[701])
    return dict(verified=not issues, issues=issues,
                can_initialize=can_initialize,
                checked_parameters={'S2C701': s2[701], 'S4C287': s4[287],
                                    'S4C288_to_295': s4[288:296]},
                cio_digest=cio_digest(cio_file),
                network_group=route['network_group'], input_group=route['input_group'],
                disconnect_policy='hold_last', physical_effect_verified=False)
