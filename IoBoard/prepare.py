"""Build a fresh Windows x64 IO runtime using only checksum-pinned distributions."""
import hashlib
import io
import json
from pathlib import Path
import shutil
from tempfile import TemporaryDirectory
from urllib.request import urlopen
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
PYTHON = {
    '3.14.10':'90905e64a840557d8c1bc4f5b74db3d7ee85e3ffb217611cac1c7813acea4159',
    '3.12.10':'4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3',
}
WHEELS = {
    'grpcio':'42b3c37780f99d3f4345ed86215877accf5d2e1bba66c2a771ac87fdfb8b08cc',
    'protobuf':'34913c332e903b77d163aa93648243d050ad93687dae8fdd4ea88a0a88911e6f',
    'pycomm3':'88e95c70472154ee32233f76af126526db208830e1e803eb9f621c8bd1d8fcd0',
    'python-snap7':'34ec31fe301ad93518844a911dca66c3cc4b445a84a174325e127327e1d4a571',
    'typing-extensions':'481caa481374e813c1b176ada14e97f1f67a4539ce9cfeb3f350d78d6370c2e8',
}

def unpack(url, sha, folder):
    with urlopen(url,timeout=120) as response:
        raw=response.read()
    if hashlib.sha256(raw).hexdigest()!=sha:
        raise ValueError('Checksum mismatch: '+url)
    with ZipFile(io.BytesIO(raw)) as z:
        z.extractall(folder)

def prepare():
    dest=ROOT/'IO总表'/'runtime'
    dest.parent.mkdir(exist_ok=True)
    if dest.exists():
        raise FileExistsError(dest)
    with TemporaryDirectory(dir=dest.parent) as folder:
        stage=Path(folder)/'runtime'
        for version,sha in PYTHON.items():
            unpack(f'https://www.python.org/ftp/python/{version}/python-{version}-embed-amd64.zip',
                   sha,stage if version=='3.14.10' else stage/'rokae')
        for name,sha in WHEELS.items():
            with urlopen(f'https://pypi.org/pypi/{name}/json',timeout=30) as response:
                releases=json.load(response)['releases']
            wheel=next(a for files in releases.values() for a in files if a['digests']['sha256']==sha)
            unpack(wheel['url'],sha,stage)
        shutil.copy(Path(__file__).with_name('来源与许可说明.txt'),stage)
        stage.rename(dest)

if __name__=='__main__':
    prepare()
