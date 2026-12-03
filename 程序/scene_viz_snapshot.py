"""Read Viz state only; no motion or project changes."""
import json
import sys
import time
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent))
from viz_scene_reader import Reader
from gzc_correction import matrix, mul, inverse, pose

def flange_from_geometry(geometry,config):
    tcp=geometry.get('tcp_pose');local=config.get('tcp_in_flange')
    if not isinstance(tcp,list) or len(tcp)!=7 or not isinstance(local,list) or len(local)!=7:
        raise ValueError('Viz 没有返回完整 TCP 位姿及其相对法兰定义。')
    return pose(mul(matrix(tcp),inverse(matrix(local))))

def snapshot(expected='', objects=False):
    reader=Reader()
    try:
        attached=reader.attach(expected)
        reader.guard();before=time.time();config=reader.call('getRobotConfig');geometry=reader.call('getRobotGeometry');execution=reader.call('getExecutionState');latest=reader.call('getRobotConfig');after=time.time();reader.guard()
        if config.get('current_tool_index')!=latest.get('current_tool_index') or config.get('tcp_in_flange')!=latest.get('tcp_in_flange'):
            raise ValueError('读取期间当前工具发生变化，请停稳后重新读取。')
        if execution.get('running'):raise ValueError('Viz 正在执行。请在拍照位置停稳后再采集配对位姿。')
        flange=flange_from_geometry(geometry,config);base=geometry.get('robot_base_pose')
        if not flange or not base:raise ValueError('Viz 没有返回完整的法兰和基座位姿。')
        result=dict(pid=attached['pid'],created=reader.created,project=attached['project'],robot_type=config.get('robot_type'),tcp_in_flange=config.get('tcp_in_flange'),flange_in_world=flange,robot_base_in_world=base,
                    tcp_in_world=geometry.get('tcp_pose'),sample_started_unix=before,sample_finished_unix=after,
                    joint_positions=geometry.get('joint_positions'),current_tool_index=config.get('current_tool_index'),source='Viz simulation state')
        return result, reader.call('getSceneObjects').get('scene_objects',[]) if objects else []
    finally:reader.close()

if __name__=='__main__':
    try:
        data,objects=snapshot(sys.argv[1] if len(sys.argv)>1 else '', '--objects' in sys.argv)
        print(json.dumps(dict(type='viz_snapshot',snapshot=data,scene_objects=objects),ensure_ascii=False),flush=True)
    except Exception as ex:
        message=str(ex)
        if 'UNAVAILABLE' in message or 'Connection refused' in message:message='未检测到可用的 Viz 服务。请打开对应工作站的 Viz 工程及通信组件，再重试。'
        print(json.dumps(dict(type='error',message=message),ensure_ascii=False),flush=True);sys.exit(1)
