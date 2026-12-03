"""Export an explicit, user-selected scene location package. Standard library only."""
import csv
import io
import json
from pathlib import Path
import sys
import tempfile
import zipfile


def export(config):
    output=Path(config['output']);data=config['result'];selection=config['selection']
    if not any(selection.values()):raise ValueError('请至少选择一项导出内容。')
    pose=data.get('pose')
    if selection.get('pose') and (not pose or not data.get('confirmed_by_user')):raise ValueError('请先确认本次定位结果。')
    sources=[]
    if selection.get('model'):sources.append((Path(data['stl']),'原始模型/'+Path(data['stl']).name))
    if selection.get('raw'):
        for key,name in [('photo','照片.png'),('cloud','点云.ply')]:
            path=data.get(key)
            if path and Path(path).is_file():sources.append((Path(path),name))
    for path,_ in sources:
        if not path.is_file():raise ValueError('导出文件不存在：'+str(path))
    output.parent.mkdir(parents=True,exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=output.parent,suffix='.zip.partial',delete=False) as temp:temporary=Path(temp.name)
    try:
        with zipfile.ZipFile(temporary,'w',zipfile.ZIP_DEFLATED,compresslevel=4) as z:
            if selection.get('pose'):
                xyz=[p*1000 for p in pose[:3]];q=pose[3:]
                text='物体：'+data['name']+'\n参考坐标系：'+data['coordinate_frame']+'\n位置单位：mm\n旋转顺序：qw,qx,qy,qz\n原始 STL 原点保留\n\n'+', '.join('%.10g'%v for v in xyz+q)+'\n'
                z.writestr('物体位姿.txt',text.encode('utf-8-sig'))
                f=io.StringIO();writer=csv.writer(f);writer.writerow(['物体','坐标系','X_mm','Y_mm','Z_mm','qw','qx','qy','qz']);writer.writerow([data['name'],data['coordinate_frame']]+xyz+q);z.writestr('物体位姿.csv',f.getvalue().encode('utf-8-sig'))
                local=data.get('flange_pose')
                if local:
                    values=[v*1000 for v in local[:3]]+local[3:]
                    z.writestr('夹具相对法兰位姿.txt',('参考坐标系：机器人法兰\n位置单位：mm\n旋转：qw,qx,qy,qz\n原始 STL 装配位姿，不是 TCP\n'+', '.join('%.10g'%v for v in values)+'\n').encode('utf-8-sig'))
                z.writestr('定位结果.json',json.dumps(data,ensure_ascii=False,indent=2).encode('utf8'))
            if selection.get('config'):z.writestr('物体定位配置.json',json.dumps(data.get('input',{}),ensure_ascii=False,indent=2).encode('utf8'))
            for path,name in sources:z.write(path,name)
            z.writestr('导出内容与用法.txt',('使用原始 STL，不要把模型再做一次位姿变换。\n在 Viz 导入模型，按物体位姿表选择对应坐标系与 mm 单位，旋转使用 qw,qx,qy,qz 四元数。\nrobot_base 为机器人基座；world 为 Viz 世界。二者不能在有基座偏移时混用。\n导出选项：'+json.dumps(selection,ensure_ascii=False)+'\n').encode('utf-8-sig'))
        with zipfile.ZipFile(temporary) as z:
            if z.testzip() is not None:raise ValueError('打包校验未通过。')
        temporary.replace(output)
        return dict(type='exported',output=str(output),bytes=output.stat().st_size,files=[name for _,name in sources])
    except Exception:
        temporary.unlink(missing_ok=True);raise


if __name__=='__main__':
    try:print(json.dumps(export(json.loads(Path(sys.argv[1]).read_text('utf-8-sig'))),ensure_ascii=False),flush=True)
    except Exception as ex:print(json.dumps(dict(type='error',message=str(ex)),ensure_ascii=False),flush=True);sys.exit(1)
