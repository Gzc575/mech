"""Read declared camera/calibration identity without contacting any device."""
import hashlib
import json
import math
from pathlib import Path
import re

from gzc_correction import matrix, inverse
from scene_project_reader import captures


def calibration(path):
    path = Path(path)
    raw = path.read_bytes()
    data = json.loads(raw.decode('utf-8-sig'))
    if data.get('depthToCloud_offset'):
        raise ValueError('标定含额外 depthToCloud_offset，不能忽略偏移直接使用。')
    direction = None
    if 'depthInBase' in data and not data.get('is_eye_in_hand', False):
        mode, field, value, unit = 'fixed', 'depthInBase', data['depthInBase'], 'm'
    elif 'depthInFlange' in data or 'cameraInFlange' in data:
        mode = 'hand';field = 'depthInFlange' if 'depthInFlange' in data else 'cameraInFlange'
        value, unit = data[field], 'm'
    elif data.get('schema') == 'mech-gzc-camera-calibration/v1':
        mode, field, value, unit = data['mode'], 'matrix', data['matrix'], data['translation_unit']
        direction = data['direction']
    else:
        raise ValueError('未识别到明确方向的相机标定结果。')
    if mode not in ('fixed', 'hand') or unit not in ('m', 'mm'):
        raise ValueError('标定模式或单位无效。')
    if isinstance(value, list) and len(value) == 7:
        value = matrix(value)
    value = [[float(v) for v in row] for row in value]
    if len(value) != 4 or any(len(row) != 4 for row in value) or not all(math.isfinite(v) for row in value for v in row):
        raise ValueError('标定矩阵必须是有限数值的 4×4 矩阵。')
    if max(abs(value[3][i] - [0, 0, 0, 1][i]) for i in range(4)) > 1e-7:
        raise ValueError('标定矩阵最后一行无效。')
    if unit == 'mm':
        for i in range(3):value[i][3] *= .001
    if max(abs(sum(value[k][i]*value[k][j] for k in range(3)) - int(i == j)) for i in range(3) for j in range(3)) > 1e-5:
        raise ValueError('标定旋转含缩放或不正交。')
    a = value
    det = a[0][0]*(a[1][1]*a[2][2]-a[1][2]*a[2][1])-a[0][1]*(a[1][0]*a[2][2]-a[1][2]*a[2][0])+a[0][2]*(a[1][0]*a[2][1]-a[1][1]*a[2][0])
    if det < .999:
        raise ValueError('标定旋转包含镜像。')
    expected = 'camera_to_base' if mode == 'fixed' else 'camera_to_flange'
    if direction == ('base_to_camera' if mode == 'fixed' else 'flange_to_camera'):
        value = inverse(value)
    elif direction is not None and direction != expected:
        raise ValueError('标定方向与安装方式不一致。')
    result = dict(mode=mode, matrix=value, source_field=field, unit='m', direction=expected,
        path=str(path.resolve()), sha256=hashlib.sha256(raw).hexdigest(), modify_time=data.get('modify_time', ''))
    intrinsic = path.parent/'intri_param.json'
    serial = re.match(r'^(.+?)-Eye(?:To|In)Hand-', path.parent.name)
    if serial:result['camera_serial'] = serial.group(1)
    if intrinsic.is_file():
        result['camera_intrinsics'] = json.loads(intrinsic.read_text('utf-8-sig'))
        actual = result['camera_intrinsics'].get('camera_id', '')
        if actual:
            if result.get('camera_serial') and result['camera_serial'] != actual:
                raise ValueError('标定目录与内参中的相机序列号不一致。')
            result['camera_serial'] = actual
    return result


def resolve(vision_path, capture_guid='', serial=''):
    path = Path(vision_path)
    if path.is_dir():
        files = list(path.glob('*.vis'))
        if len(files) != 1:raise ValueError('请选择唯一的 Vision 工程文件。')
        path = files[0]
    vision_raw = path.read_bytes()
    cameras = captures(path)
    if capture_guid:cameras = [c for c in cameras if c['guid'] == capture_guid]
    elif serial and len(cameras) > 1:cameras = [c for c in cameras if c['serial'] == serial]
    if len(cameras) != 1:
        raise ValueError('当前 Vision 工程含多个或没有匹配的相机，请重新选择采集步骤。')
    camera = cameras[0]
    if not camera['calibration']:
        raise ValueError('当前采集步骤没有唯一的标定文件，请重新选择标定。')
    cal = calibration(camera['calibration'])
    if camera['serial'] and cal.get('camera_serial') and camera['serial'] != cal['camera_serial']:
        raise ValueError('当前采集相机与标定序列号不一致，本次未修改模型。')
    cal.update(camera_serial=camera['serial'] or cal.get('camera_serial', ''), capture_guid=camera['guid'],
        vision_path=str(path.resolve()), camera_ip=camera['ip'], camera_model=camera['model'],
        vision_sha256=hashlib.sha256(vision_raw).hexdigest())
    if path.read_bytes() != vision_raw or hashlib.sha256(Path(cal['path']).read_bytes()).hexdigest() != cal['sha256']:
        raise ValueError('读取期间 Vision 工程或标定文件已变化，请重新读取。')
    return camera, cal
