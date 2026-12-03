"""MECH-GZC owned cache paths; never changes system environment or source projects."""
import os,tempfile
from pathlib import Path

def cache_path(*parts):
    root=Path(os.environ.get('GZC_CACHE_ROOT',r'D:\delete\MECH-GZC\cache'))
    root=root.resolve()
    path=root.joinpath(*parts)
    if root!=path.resolve() and root not in path.resolve().parents:raise ValueError('缓存路径超出MECH-GZC目录')
    path.mkdir(parents=True,exist_ok=True)
    return path

def configure():
    temp=cache_path('temp')
    os.environ['TEMP']=os.environ['TMP']=str(temp)
    tempfile.tempdir=str(temp)
    return temp
