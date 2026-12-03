"""Read Mech-Mind's official model catalog and merge installed previews."""
import argparse
import base64
import json
from pathlib import Path
import sys
from urllib.request import urlopen
from zipfile import BadZipFile, ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from robot_program_export import solution_workflow
from solution_export import Document

INDEX_URL = 'https://resources.mech-mind.com.cn/robot/list'
SNAPSHOT = Path(__file__).with_suffix('.json')
LIMIT = 2 * 1024 * 1024
# Mech-Mind 2.2.2 master-control adaptation table. A manufacturer entry is
# evidence for listed controllers, not proof of support for each catalog model.
VIZ_MASTER = frozenset('ABB ADT AE AUBO CGXI COMAU DENSO DOBOT DOOSAN ELITE EPSON FANUC FAIRINO FRUITCORE HANS HYUNDAI INOVANCE JAKA KAWASAKI KUKA MELFA NACHI ROKAE SIASUN STAUBLI TM TOPSTAR UR YASKAWA'.split())


def sync_support(model):
    brand = model['brand']
    if model['id'] == 'YASKAWA_GP12':
        return '六轴、TCP 和三维跟随 · 已实机回读'
    return {
        'YASKAWA': 'HSES 基座 TCP · 其他型号的整机跟随待接入',
        'ABB': 'RWS 1.x 单机械单元关节与 TCP · 待实机验证',
        'UR': 'RTDE v2 六轴角和 TCP · 待实机验证',
        'DENSO': 'RC8 b-CAP 原生关节轴值 · 待实机验证',
        'ESTUN': 'RCS2 World TCP XYZ · 待实机验证',
    }.get(brand, 'GZC 实机位姿接口待接入')


def fill_profile(model, data):
    model['name'] = data.get('robot_display_name') or model['id']
    for key in ('axes', 'payload', 'reach'):
        value = data.get(key)
        if type(value) in (int, float) and value > 0:
            model[key] = value


def official_rows(refresh):
    status = '官方目录快照'
    if refresh:
        try:
            with urlopen(INDEX_URL, timeout=8) as reply:
                raw = reply.read(LIMIT + 1)
            if len(raw) > LIMIT:
                raise ValueError('官方目录超出读取大小')
            rows = json.loads(raw)
            if not isinstance(rows, list) or not rows:
                raise ValueError('官方目录未返回型号')
            return rows, '已从梅卡曼德更新'
        except (OSError, ValueError):
            status = '在线目录暂不可用，已显示随包官方快照'
    return json.loads(SNAPSHOT.read_text(encoding='utf-8'))['models'], status


def read_model(path):
    identifier = path.stem.upper()
    brand, _, _ = identifier.partition('_')
    model = dict(id=identifier, brand=brand, name=identifier)
    with ZipFile(path) as archive:
        members = {Path(item.filename).name.lower(): item for item in archive.infolist()}
        profile = members.get(path.stem.lower() + '_profile.json')
        preview = members.get(path.stem.lower() + '_preview.png')
        if profile and profile.file_size <= 65536:
            fill_profile(model, json.loads(archive.read(profile)))
        if preview and preview.file_size <= 300_000:
            model['preview'] = base64.b64encode(archive.read(preview)).decode('ascii')
    return model


def catalog(suite, solution, extra, library=None, refresh=False):
    current = ''
    paths = []
    if solution:
        root = Path(solution)
        if root.name.lower() == '.msoln':
            root = root.parent
        try:
            workflow = solution_workflow(root)
            robots = Document(workflow).obj.get('robots') or []
            if len(robots) == 1:
                current = robots[0].get('robot_type', '')
            paths.extend(workflow.parent.glob('*.mrob'))
            paths.extend((root / 'resource').glob('*.mrob'))
        except (ValueError, OSError):
            pass
    paths.extend(Path(path) for path in extra if Path(path).suffix.lower() == '.mrob')
    resources = Path(suite) / 'Mech-Viz' / 'resource'
    for name in ('robot_library', 'model_library'):
        paths.extend((resources / name).rglob('*.mrob'))
    models = {}
    rows, status = official_rows(refresh)
    for row in rows:
        if not isinstance(row, dict):
            continue
        identifier, brand = row.get('robot_name'), row.get('manufacturer')
        if not isinstance(identifier, str) or not identifier or not isinstance(brand, str) or not brand:
            continue
        model = dict(id=identifier.upper(), brand=brand.upper(), source='官方型号目录')
        fill_profile(model, row)
        models[model['id']] = model

    if library:
        for path in Path(library).glob('*/*/*_profile.json'):
            stem = path.stem[:-8]
            preview = path.with_name(stem + '_preview.png')
            try:
                identifier = stem.upper()
                model = models.setdefault(identifier, dict(id=identifier, brand=path.parent.parent.name.upper()))
                fill_profile(model, json.loads(path.read_text(encoding='utf-8-sig')))
                model['source'] = '已安装的 Viz 模型'
                if preview.is_file() and preview.stat().st_size <= 300_000:
                    model['preview_file'] = str(preview)
            except (ValueError, OSError):
                continue

    ignored = []
    loaded = set()
    for path in paths:
        identifier = path.stem.upper()
        if identifier in loaded:
            continue
        try:
            source = read_model(path)
            model = models.setdefault(identifier, {})
            model.update(source)
            model['source'] = '方案或导入的 Viz 模型'
            loaded.add(identifier)
        except (BadZipFile, ValueError, OSError, RuntimeError):
            ignored.append(path.name)
    if current and current.upper() not in models:
        brand, _, _ = current.partition('_')
        models[current.upper()] = dict(id=current.upper(), name=current, brand=brand.upper())
    for model in models.values():
        model['viz_master_brand'] = model['brand'] in VIZ_MASTER
        model['pose_sync'] = sync_support(model)
    return dict(current=current, status=status, models=sorted(models.values(), key=lambda row: (row['id'] != current.upper(), row['id'])),
                ignored=sorted(set(ignored)))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('request', type=Path)
    request = json.loads(parser.parse_args().request.read_text(encoding='utf-8-sig'))
    try:
        print(json.dumps(dict(type='result', **catalog(request['suite'], request.get('solution'), request.get('extra', []),
                                                       request.get('library'), request.get('refresh', False))),
                         ensure_ascii=False))
    except Exception as error:
        print(json.dumps(dict(type='error', message=str(error)), ensure_ascii=False))
        sys.exit(1)
