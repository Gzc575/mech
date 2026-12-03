"""Send generated native files through a controller's documented file service."""
from pathlib import Path
import re
import tempfile
from types import SimpleNamespace
import urllib.parse
import uuid
from xml.etree import ElementTree

from robot_program_export import run
from solution_export import Document


def fields(xml, css_class):
    return [node for node in ElementTree.fromstring(xml).iter()
            if css_class in node.get('class', '').split()]


def one_text(nodes, label):
    values = {node.text.strip() for node in nodes if node.text and node.text.strip()}
    if len(values) != 1:
        raise ValueError(f'控制器返回的{label}无法唯一确认。')
    return values.pop()


def abb_identity(adapter):
    system = adapter.request('/rw/system')
    system_id = one_text(fields(system, 'sysid'), '系统 ID')
    version = one_text(fields(system, 'rwversion'), 'RobotWare 版本')
    version_number = re.match(r'^6[.](\d+)(?:[.]|$)', version)
    if not version_number or not 2 <= int(version_number[1]) <= 15:
        raise ValueError(f'当前自动上传支持 RobotWare 6，控制器报告版本 {version}。')
    robots = fields(adapter.request('/rw/cfg/moc/ROBOT/instances'), 'cfg-dt-instance-li')
    if len(robots) != 1:
        raise ValueError('控制器须返回唯一的实体机器人配置。')
    attributes = [node for node in robots[0].iter() if node.get('title', '').casefold() == 'use_robot_type']
    model = one_text([node for attribute in attributes for node in attribute.iter()
                      if 'value' in node.get('class', '').split()], '机器人型号')
    return system_id, version, model


def model_key(name):
    return re.sub(r'[^A-Z0-9]', '', name.upper()).removeprefix('ABB')


def upload_abb(adapter, command):
    source = Path(command['workflow']).resolve(strict=True)
    doc = Document(source)
    robots = doc.obj.get('robots', [])
    if len(robots) != 1:
        raise ValueError('Viz 工程须登记唯一的机器人。')
    expected_model = robots[0].get('robot_type', '')
    expected_host = doc.obj.get('robot_server', {}).get('ip', '')
    active_host = urllib.parse.urlsplit(adapter.base).hostname
    if not expected_host or active_host.casefold() != expected_host.strip().casefold():
        raise ValueError('当前机器人连接地址与 Viz 保存的机器人地址不一致。')
    identity = abb_identity(adapter)
    if not model_key(expected_model) or model_key(expected_model) != model_key(identity[2]):
        raise ValueError(f'机器人型号不一致。Viz 为 {expected_model}，实体连接返回 {identity[2]}。')
    names = ('MM_Module.mod', 'GZC_Export.mod')
    with tempfile.TemporaryDirectory(prefix='gzc-program-upload-') as temp:
        output = Path(temp) / 'native'
        run(SimpleNamespace(
            workflow=source, interface=Path(command['interfacePath']), output=output,
            source_sha256=command['source_sha256'], solution_root=Path(command['solution_root'])
            if command.get('solution_root') else None, profile='abb6',
            host=command['vision_host'], port=command['vision_port'], vision_after=command.get('vision_after'),
            execute_joint_path=False, tool=None, abb_tool=command['motion_tool'], template=None,
        ))
        if abb_identity(adapter) != identity:
            raise ValueError('生成程序期间控制器身份发生变化，请重新连接。')
        folder = 'GZC' + uuid.uuid4().hex[:16]
        adapter.create_program_folder(folder)
        base = '/fileservice/$home/' + folder + '/'
        verified = []
        try:
            for name in names:
                data = (output / name).read_bytes()
                adapter.put_file(base + name, data)
                if adapter.request(base + name) != data:
                    raise ValueError(name + ' 回读内容与生成文件不同。')
                verified.append(name)
        except (ValueError, OSError) as error:
            raise ValueError(f'上传未全部核验。控制器目录 $HOME/{folder}，已核验 {len(verified)} 个文件。'
                             f' {error}') from error
    return dict(robot_model=identity[2], robotware=identity[1], remote_folder='$HOME/' + folder,
                files=verified)


def upload_program(controller, command):
    if not controller.adapter or controller.session != command.get('session'):
        raise ValueError('机器人连接已更改，请重新连接。')
    if controller.adapter.brand != 'ABB' or not hasattr(controller.adapter, 'put_file'):
        raise ValueError('当前控制器的程序上传协议尚未接入。')
    return upload_abb(controller.adapter, command)
