# -*- coding: utf-8 -*-
"""Export a self-contained Mech-Mind solution; standard library only, Python >= 3.8.

Never executes project Python, changes source files, or connects to device services.
CBOR non-text values are retained byte-for-byte. Only verified file references change.
"""
import argparse
import ast
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import struct
import sys
import time
import zipfile
from collections import deque

PRUNE = {'_solution_exports', '_export_repair_backups', 'data', 'vision_records', 'logs', 'log', 'cache',
         'caches', '__pycache__', '.git', '.svn', '.venv', 'venv', 'node_modules',
         'calib_images', 'backup', 'backups'}
CONFIG = {'.vis', '.viz', '.msoln', '.json', '.py', '.ps1', '.bat', '.cmd', '.sh',
          '.lua', '.js', '.ts', '.ini', '.cfg', '.conf', '.properties', '.yaml',
          '.yml', '.toml', '.xml', '.csv', '.txt', '.proto'}
MODELS = {'.dlkpack', '.dlkmo', '.onnx', '.engine', '.trt', '.pt', '.pth', '.ckpt',
          '.weights', '.safetensors'}
GEOMETRY = {'.pcd', '.ply', '.stl', '.obj', '.mtl', '.dae', '.3ds', '.fbx', '.gltf',
            '.glb', '.stp', '.step', '.igs', '.iges', '.off', '.vtk', '.vtp', '.mesh',
            '.binvox', '.cloud', '.bin', '.mrob'}
IMAGES = {'.png', '.jpg', '.jpeg', '.bmp', '.tif', '.tiff', '.exr'}
ASSETS = CONFIG | MODELS | GEOMETRY | IMAGES | {'.pyd', '.dll', '.npz', '.npy', '.dat'}
IMPORTANT = {'procedurefilepath', 'scriptfilepath', 'modelpackagepath', 'posevecfile',
             'stlfilepath', 'configfilepath', 'configfile', 'labelfile', 'labelconfigpath',
             'jsonfilepath', 'jsonpath', 'modelfile', 'modelpath', 'modeldirectory',
             'modeldir', 'promptdir', 'roipath', 'filename', 'folderpath', 'filepath'}
OUTPUT_WORDS = ('savedir', 'savepath', 'outputdir', 'outputpath', 'storagepath', 'logpath')


def normal(path):
    return Path(os.path.abspath(os.path.expanduser(str(path).strip().strip('"'))))


def io_path(path):
    """Explicit long paths, including UNC, without changing serialized references."""
    text = str(normal(path))
    if os.name != 'nt' or text.startswith('\\\\?\\'):
        return text
    return '\\\\?\\UNC\\' + text[2:] if text.startswith('\\\\') else '\\\\?\\' + text


def exists(path): return os.path.exists(io_path(path))
def isdir(path): return os.path.isdir(io_path(path))
def read(path):
    with open(io_path(path), 'rb') as stream: return stream.read()
def write(path, data):
    os.makedirs(io_path(Path(path).parent), exist_ok=True)
    with open(io_path(path), 'wb') as stream: stream.write(data)
def identity(path): return os.path.normcase(str(normal(path)))
def inside(path, root):
    try: return os.path.commonpath([identity(path), identity(root)]) == identity(root)
    except ValueError: return False
def relative(path, base): return os.path.relpath(str(path), str(base)).replace('\\', '/')


def publish_move(source, destination):
    # Indexers/anti-virus can briefly hold newly written trees. Never replace an existing target.
    for attempt in range(25):
        if exists(destination): raise ValueError('输出已经存在，拒绝覆盖：'+str(destination))
        try:
            os.rename(io_path(source),io_path(destination))
            return
        except OSError as exc:
            if attempt == 24 or getattr(exc,'winerror',None) not in (5,32,33): raise
            time.sleep(0.25)


def files_under(root, prune=True):
    pending = [normal(root)]
    while pending:
        folder = pending.pop()
        with os.scandir(io_path(folder)) as entries:
            ordered = sorted(entries, key=lambda entry: entry.name.casefold())
        for entry in ordered:
            path = folder / entry.name
            # Do not traverse any reparse point, junction, or symlink.
            stat = entry.stat(follow_symlinks=False)
            if entry.is_symlink() or getattr(stat, 'st_file_attributes', 0) & 0x400:
                raise ValueError('目录中有链接，请先使用真实目录：' + str(path))
            if entry.is_dir(follow_symlinks=False):
                historical = entry.name.startswith('.') and '.previous-' in entry.name
                if not prune or (entry.name.lower() not in PRUNE and not historical):
                    pending.append(path)
            elif entry.is_file(follow_symlinks=False):
                yield path


def cbor_head(major, size):
    if size < 24: return bytes([(major << 5) | size])
    for extra, width in ((24, 1), (25, 2), (26, 4), (27, 8)):
        if size < 1 << (width * 8):
            return bytes([(major << 5) | extra]) + size.to_bytes(width, 'big')
    raise ValueError('CBOR length overflow')


class Node:
    def __init__(self, raw, major, value=None, children=(), prefix=b'', indefinite=False):
        self.raw, self.major, self.value = raw, major, value
        self.children, self.prefix, self.indefinite = children, prefix, indefinite

    def plain(self):
        if self.major == 5:
            return {self.children[i].plain(): self.children[i+1].plain()
                    for i in range(0, len(self.children), 2)}
        if self.major == 4: return [n.plain() for n in self.children]
        if self.major == 6: return self.children[0].plain()
        return self.value

    def rewrite(self, callback, route=(), text_fields=None):
        if self.major == 3:
            value = callback(self.value, route)
            if value == self.value: return self.raw
            encoded = value.encode('utf-8')
            return cbor_head(3, len(encoded)) + encoded
        if self.major not in (4, 5, 6): return self.raw
        changed, chunks, prefix = False, [], self.prefix
        if self.major == 5:
            fields = (text_fields or {}).get(route, {})
            missing = dict(fields)
            def text_value(value):
                encoded = value.encode('utf-8')
                return cbor_head(3, len(encoded)) + encoded
            for i in range(0, len(self.children), 2):
                key, val = self.children[i:i+2]
                chunks.append(key.raw)
                name = key.plain()
                if isinstance(name, str) and name in fields:
                    missing.pop(name, None)
                    result = val.raw if val.major == 3 and val.value == fields[name] else text_value(fields[name])
                else:
                    result = val.rewrite(callback, route + (str(name),), text_fields)
                chunks.append(result)
                changed |= result != val.raw
            if missing:
                for name, value in missing.items():
                    chunks.extend((text_value(name), text_value(value)))
                if not self.indefinite:
                    prefix = cbor_head(5, len(self.children)//2 + len(missing))
                changed = True
        else:
            for i, child in enumerate(self.children):
                result = child.rewrite(callback, route + (() if self.major == 6 else (str(i),)), text_fields)
                chunks.append(result)
                changed |= result != child.raw
        return prefix + b''.join(chunks) + (b'\xff' if self.indefinite else b'') if changed else self.raw


class CBOR:
    def __init__(self, data): self.data, self.pos = data, 0
    def take(self, size):
        start = self.pos
        self.pos += size
        if size < 0 or self.pos > len(self.data): raise ValueError('Truncated CBOR')
        return self.data[start:self.pos]
    def parse(self, depth=0):
        if depth > 256: raise ValueError('CBOR nesting exceeds 256')
        start = self.pos
        head = self.take(1)[0]
        major, info = head >> 5, head & 31
        if info in (28, 29, 30): raise ValueError('Invalid CBOR header')
        size = info if info < 24 else (int.from_bytes(self.take(1 << (info-24)), 'big') if info < 28 else None)
        prefix = self.data[start:self.pos]
        value, children = None, []
        if major in (0, 1):
            if size is None: raise ValueError('Indefinite integer')
            value = size if major == 0 else -1-size
        elif major in (2, 3):
            if size is None:
                while self.data[self.pos] != 255:
                    child = self.parse(depth+1)
                    if child.major != major or child.indefinite: raise ValueError('Invalid string chunk')
                    children.append(child)
                self.take(1)
                value = (b'' if major == 2 else '').join(n.value for n in children)
            else:
                value = self.take(size)
                if major == 3: value = value.decode('utf-8')
        elif major in (4, 5):
            if size is None:
                while self.data[self.pos] != 255: children.append(self.parse(depth+1))
                self.take(1)
                if major == 5 and len(children) % 2: raise ValueError('Odd map size')
            else:
                for _ in range(size * (2 if major == 5 else 1)): children.append(self.parse(depth+1))
        elif major == 6:
            if size is None: raise ValueError('Invalid tag')
            children.append(self.parse(depth+1))
        elif major == 7:
            if info in (20, 21): value = info == 21
            elif info in (22, 23): value = None
            elif info in (25, 26, 27):
                value = struct.unpack({25: '>e', 26: '>f', 27: '>d'}[info], self.data[start+1:self.pos])[0]
            elif info == 31: raise ValueError('Unexpected CBOR break')
            else: value = size
        return Node(self.data[start:self.pos], major, value, children, prefix, size is None and major in (2, 3, 4, 5))


def transform_json(value, callback, route=()):
    if isinstance(value, str): return callback(value, route)
    if isinstance(value, list): return [transform_json(v, callback, route+(str(i),)) for i, v in enumerate(value)]
    if isinstance(value, dict): return {k: transform_json(v, callback, route+(str(k),)) for k, v in value.items()}
    return value


class Document:
    def __init__(self, path):
        self.path, self.raw = path, read(path)
        self.encoding, self.text, self.node = 'utf-8', None, None
        if self.raw.startswith((b'\xff\xfe', b'\xfe\xff')): self.encoding = 'utf-16'
        elif self.raw.startswith(b'\xef\xbb\xbf'): self.encoding = 'utf-8-sig'
        try:
            self.text = self.raw.decode(self.encoding)
            self.obj = json.loads(self.text)
        except (UnicodeError, ValueError):
            parser = CBOR(self.raw)
            self.node = parser.parse()
            if parser.pos != len(self.raw): raise ValueError('Trailing CBOR bytes')
            self.obj = self.node.plain()

    def rewrite(self, callback, text_fields=None):
        if self.node is not None: return self.node.rewrite(callback, text_fields=text_fields)
        # Track each token's exact route, even if identical strings occur in other fields.
        decoder, changes = json.JSONDecoder(), []
        def spaces(pos):
            while pos < len(self.text) and self.text[pos].isspace(): pos += 1
            return pos
        def visit(pos, route):
            pos = spaces(pos)
            character = self.text[pos]
            if character == '{':
                pos = spaces(pos+1)
                fields = (text_fields or {}).get(route, {})
                missing = dict(fields)
                empty = self.text[pos] == '}'
                def finish():
                    if missing:
                        items = [json.dumps(k, ensure_ascii=False)+':'+json.dumps(v, ensure_ascii=False)
                                 for k, v in missing.items()]
                        changes.append((pos, pos, ('' if empty else ',')+','.join(items)))
                    return pos+1
                if empty: return finish()
                while True:
                    key, pos = decoder.raw_decode(self.text,pos)
                    pos = spaces(pos)
                    if self.text[pos] != ':': raise ValueError('Invalid JSON object')
                    if key in fields:
                        start = spaces(pos+1)
                        value, end = decoder.raw_decode(self.text, start)
                        replacement = missing.pop(key, fields[key])
                        if value != replacement:
                            changes.append((start, end, json.dumps(replacement, ensure_ascii=False)))
                        pos = spaces(end)
                    else:
                        pos = spaces(visit(pos+1,route+(str(key),)))
                    if self.text[pos] == '}': return finish()
                    if self.text[pos] != ',': raise ValueError('Invalid JSON separator')
                    pos = spaces(pos+1)
            if character == '[':
                pos, index = spaces(pos+1), 0
                if self.text[pos] == ']': return pos+1
                while True:
                    pos = spaces(visit(pos,route+(str(index),)))
                    if self.text[pos] == ']': return pos+1
                    if self.text[pos] != ',': raise ValueError('Invalid JSON array')
                    pos, index = spaces(pos+1), index+1
            value, end = decoder.raw_decode(self.text,pos)
            if isinstance(value,str):
                revised = callback(value,route)
                if revised != value: changes.append((pos,end,json.dumps(revised,ensure_ascii=False)))
            return end
        visit(0,())
        text = self.text
        for start,end,replacement in reversed(changes): text = text[:start]+replacement+text[end:]
        return text.encode(self.encoding) if changes else self.raw


class Exporter:
    def __init__(self, source, overrides=None, tolerate_manifest_error=False):
        self.source = normal(source)
        if not isdir(self.source) or not exists(self.source/'.msoln'):
            raise ValueError('请选择直接包含 .msoln 的方案目录。')
        self.raw_snapshot = False
        manifest_error = ''
        try:
            self.manifest = json.loads(read(self.source/'.msoln').decode('utf-8-sig'))
            if not isinstance(self.manifest,dict): raise ValueError('方案清单须为 JSON 对象。')
        except (ValueError,UnicodeError) as error:
            if not tolerate_manifest_error: raise
            self.manifest = {};self.raw_snapshot = True;manifest_error = str(error)
        names = list(self.manifest.get('vis_projects', {})) + [self.manifest.get('viz_project', '')]
        self.projects = [self.source/n for n in names if n]
        self.files, self.destinations = {}, {}
        self.queue, self.documents, self.active_scripts = deque(), {}, set()
        self.external_roots, self.script_contents = {}, {}
        self._camera_folders = set()
        self.rewrites, self.references, self.problems, self.notes = [], [], [], []
        self.new_dirs, self.scanned_scripts = set(), set()
        self.resource_rows, self.document_objects = {}, {}
        self.inventory, self.library_index = [], {}
        self.selection_reasons = {}
        self.recipe_files = set()
        if manifest_error:self.problem('.msoln','.msoln','无法解析方案清单；只能按原目录文件快照直接导出：'+manifest_error)
        self.overrides, self.used_overrides = {}, set()
        for item in overrides or []:
            key=(str(item.get('file','')).replace('\\','/').casefold(),str(item.get('field','')),str(item.get('original','')))
            replacement=str(item.get('replacement','')).strip().strip('"')
            if not key[0] or not key[1] or not key[2] or not replacement: raise ValueError('替代来源记录不完整，请重新检查依赖。')
            if key in self.overrides and self.overrides[key]!=replacement: raise ValueError('同一资源有冲突的替代来源。')
            self.overrides[key]=replacement
        for project in self.projects:
            if not isdir(project): self.problem('.msoln', str(project.name), '方案声明的工程目录不存在')

    def problem(self, file, value, reason, kind='invalid_config'):
        record = {'file': str(file), 'value': value, 'reason': reason, 'kind':kind}
        if record not in self.problems: self.problems.append(record)

    def project(self, path):
        for project in self.projects:
            if inside(path, project): return project
        return self.source

    def runtime_base(self, file, key=''):
        if key.endswith('relative_path') and key!='staging_relative_path': return self.source
        # Library paths belong to the individual tool/workobject, not the solution root.
        parts = list(file.parts)
        for index,part in enumerate(parts):
            if part.lower() in {'workobject_library','tool_library'} and index+1 < len(parts):
                return Path(*parts[:index+2])
        if key == 'staging_relative_path': return file.parent
        if file.suffix.lower() == '.py' or not inside(file,self.source): return file.parent
        return self.project(file)

    def add(self, path, reason='', active=False):
        path = normal(path)
        if not exists(path):
            self.problem(reason, str(path), '依赖不存在', 'missing_dependency')
            return None
        if isdir(path):
            self.new_dirs.add(self.target(path))
            # Explicit input/model folders are runtime units, including data subfolders.
            for child in files_under(path, prune=False): self.add(child, reason)
            return self.target(path)
        key = identity(path)
        reasons=self.selection_reasons.setdefault(key,set())
        if reason:reasons.add(str(reason))
        if active and path.suffix.lower() == '.py' and key not in self.active_scripts:
            self.active_scripts.add(key)
            if key in self.files:
                self.scanned_scripts.discard(key)
                self.queue.append(path)
        if key not in self.files:
            destination = self.target(path)
            other = self.destinations.get(str(destination).casefold())
            if other and identity(other) != key: raise ValueError('导出路径冲突：' + str(destination))
            self.destinations[str(destination).casefold()] = path
            self.files[key] = (path, destination)
            self.queue.append(path)
        return self.files[key][1]

    def target(self, path):
        if inside(path, self.source): return Path(os.path.relpath(path, self.source))
        # Register directory mappings before copying children; keep sibling imports intact.
        choices = [(original,destination) for original,destination in self.external_roots.items()
                   if inside(path,original)]
        if choices:
            parent,destination = max(choices,key=lambda pair:len(pair[0]))
            return destination/os.path.relpath(path,parent)
        parent = path if isdir(path) else path.parent
        digest = hashlib.sha256(identity(parent).encode('utf-8')).hexdigest()[:12]
        destination = Path('resource')/'_export_dependencies'/digest/parent.name
        self.external_roots[identity(parent)] = destination
        return destination/os.path.relpath(path,parent)

    @staticmethod
    def runtime_candidate(path):
        parts=[p.casefold() for p in path.parts]
        return not any(p.startswith('.') and '.previous-' in p or
                       p in {'tests','test','__pycache__','state'} or
                       p.endswith(('_backup','_backups','-backup','-backups')) for p in parts) and not (
            '-backup.' in path.name.lower() or '-bkp.' in path.name.lower() or
            path.name.lower()=='backup_task_records.json' or path.suffix.lower() in {'.log','.tmp','.pyc'})

    def add_settings(self, folder, reason):
        if isdir(folder):
            for path in files_under(folder):
                if self.runtime_candidate(path) and path.suffix.lower() in CONFIG|{'.pyd','.dll'}:
                    self.add(path,reason,active=path.suffix.lower()=='.py')

    def baseline(self):
        # Begin at declared projects and shared runtime settings, not every file in the solution.
        self.inventory=[p for p in files_under(self.source) if self.runtime_candidate(p)]
        for p in self.inventory:
            if p.parent.parent==self.source/'resource/workobject_library' and p.name=='config.json':
                try:
                    obj=Document(p).obj
                    for value in (p.parent.name,obj.get('name',''),obj.get('guid','')):
                        if value:self.library_index.setdefault(str(value).strip('{}').casefold(),[]).append(p)
                except (ValueError,UnicodeError,IndexError,TypeError):pass
        self.add(self.source/'.msoln','方案入口')
        for name in ('global_variables.json','resource/workobject_library/config.json','resource/tool_library/tool_config.json',
                     'resource/tool_library/model_affines.json','station/station_type.json'):
            if exists(self.source/name):self.add(self.source/name,'共享运行配置')
        for folder in ('config','io','resource/config','resource/camera','resource/pick_place_config'):
            self.add_settings(self.source/folder,'共享运行配置')
        comm=self.manifest.get('comm_setting',{}).get('interface',{}).get('project_dir','')
        if comm:
            adapter=self.source/'communication'/comm
            if isdir(adapter):self.add_settings(adapter,'方案选择的通信适配器')
            else:self.problem('.msoln',comm,'方案选择的通信适配器不存在','missing_dependency')
        for project in self.projects:
            if not isdir(project):continue
            suffix='.vis' if project.name in self.manifest.get('vis_projects',{}) else '.viz'
            main=project/(project.name+suffix)
            if not exists(main):
                choices=[p for p in self.inventory if p.parent==project and p.suffix.lower()==suffix]
                if len(choices)==1:main=choices[0]
                else:
                    self.problem('.msoln',str(main),'无法确定已登记工程的主文件');continue
            self.add(main,'方案登记工程')
            self.add_settings(project/'config','工程运行配置')
            # Recipes are a project entry point, including recipes not currently selected.
            # Do not reconstruct their IDs/values or load just the current recipe.
            recipe = project/'parameter_recipe_config.json'
            if exists(recipe):
                self.recipe_files.add(identity(recipe))
                self.add(recipe,'工程全部参数配方（保留原编号与当前选择）')
            if suffix=='.vis':self.new_dirs.add(self.target(project/'data'))
        shared_recipe = self.source/'parameter_recipe_config.json'
        if exists(shared_recipe):
            self.recipe_files.add(identity(shared_recipe))
            self.add(shared_recipe,'方案参数配方')

    def implicit_reference(self, path, file, field, value, reason):
        self.add(path,reason)
        record=dict(project=self.project(file).name,file=relative(file,self.source),field=field,
                    original=value,exported=value,dependency=str(self.target(path)).replace('\\','/'),implicit=True)
        if record not in self.references:self.references.append(record)

    def runtime_links(self, file, obj):
        # Native configurations also use library names/GUIDs and resource identifiers without paths.
        def walk(value,route=()):
            if isinstance(value,dict):
                for key,child in value.items():yield from walk(child,route+(str(key),))
            elif isinstance(value,list):
                for i,child in enumerate(value):yield from walk(child,route+(str(i),))
            elif isinstance(value,str):yield route,value
        for route,value in walk(obj):
            if not value or any(w in '.'.join(route).lower() for w in ('history','snapshot','staging_relative_path','original_path','source_path')):continue
            key=route[-1].lower() if route else '';field='.'.join(route)
            if key not in {'description','comment','message','error'}:
                for config in self.library_index.get(value.strip('{}').casefold(),[]):
                    self.implicit_reference(config,file,field,value,'工件库名称或 GUID 引用：'+relative(file,self.source))
            project=self.project(file)
            if key in {'calibgroupname','virtualcalibgroupname'}:
                owner=self.owner_at(file,route)
                if isinstance(owner,dict) and 'virtualMode' in owner:
                    if key=='virtualcalibgroupname' and owner['virtualMode'] is False:continue
                    if key=='calibgroupname' and owner['virtualMode'] is True:continue
                for base in (project/'calibration',project/'Calibration',self.source/'calibration'):
                    folder=base/value
                    if isdir(folder):self.add_settings(folder,'工程选择的标定结果')
            if key in {'modelpackagename','depthroifilename','roiboundarypath','roifile','roifilename','robot_type','robot_name'}:
                candidates=[p for p in self.inventory if (p.stem.casefold()==value.casefold() or p.name.casefold()==value.casefold()) and (
                    inside(p,project/'resource') or inside(p,self.source/'resource/dl_model') or
                    key in {'robot_type','robot_name'} and p.suffix.lower()=='.mrob')]
                for p in candidates:self.implicit_reference(p,file,field,value,'原生资源标识：'+relative(file,self.source))
            if file.suffix.lower() in {'.vis','.json'} and key=='procedurefilepath' and not value.startswith('<resource>'):
                candidates,_=self.candidates(value,file,key)
                selected=next((p for p in candidates if exists(p)),None)
                if selected is not None:
                    self.add_settings(selected.parent,'识别步骤组合的配套配置')
            suffix=Path(value.replace('\\','/')).suffix.lower()
            if suffix in GEOMETRY|IMAGES and key in {'name','model_name','collision_model_name','ee_model_3d_name','ee_collision_model_name','model_file_name'}:
                # Model library names resolve inside native library roots, not arbitrary same-name files.
                roots=(project/'model_library',self.source/'resource/tool_library/models',self.runtime_base(file))
                candidates=[p for p in self.inventory if p.name.casefold()==Path(value.replace('\\','/')).name.casefold() and any(inside(p,r) for r in roots)]
                for p in candidates:self.implicit_reference(p,file,field,value,'原生几何模型引用：'+relative(file,self.source))
                if not candidates:self.problem(relative(file,self.source),value,'原生几何模型文件不存在：'+field,'missing_dependency')

    def candidates(self, value, file, key):
        path = Path(value.replace('/', os.sep).replace('\\', os.sep))
        project = self.project(file)
        absolute = bool(re.match(r'^(?:[A-Za-z]:[\\/]|[\\/]{2})', value)) or path.is_absolute()
        if absolute:
            result = []
            # Relocate an old drive/share alias by the selected solution's exact folder name.
            pieces = re.split(r'[\\/]+', value)
            for index, piece in enumerate(pieces):
                if piece.casefold() == self.source.name.casefold():
                    tail = pieces[index+1:]
                    if tail: result.append(self.source.joinpath(*tail))
            result.append(normal(path))
            return list(dict.fromkeys(result)), True
        bases = [self.runtime_base(file,key),project,self.source,file.parent]
        return list(dict.fromkeys(normal(base/path) for base in bases)), False

    def owner_at(self,file,route):
        node=self.document_objects.get(identity(file))
        for part in route[:-1]:
            if isinstance(node,dict):node=node.get(part)
            elif isinstance(node,list) and str(part).isdigit() and int(part)<len(node):node=node[int(part)]
            else:return None
        return node

    def map_camera_data(self, folder):
        if inside(folder, self.source) or identity(folder) in self.external_roots:
            return
        if not folder.name:
            raise ValueError("虚拟相机数据不能指向磁盘根目录")
        relative = Path("resource") / "data" / folder.name
        if (relative not in self.external_roots.values() and not exists(self.source / relative)
                and not any(inside(folder, root) for root in self.external_roots)):
            self.external_roots[identity(folder)] = relative

    def collect_camera_data(self, folder, file):
        self.map_camera_data(folder)
        destination = self.target(folder)
        if destination in self._camera_folders:
            return destination
        camera_dirs, singles = [], []
        def entries(path):
            with os.scandir(io_path(path)) as listing:
                for item in listing:
                    if item.is_symlink() or getattr(item.stat(follow_symlinks=False), 'st_file_attributes', 0) & 0x400:
                        continue
                    yield path / item.name, item.is_dir(follow_symlinks=False)
        for child, directory in entries(folder):
            name = child.name.casefold()
            if directory and (name in ('properties','depth','color','rgb','point_cloud','pointcloud','intensity')
                              or name.endswith(('-depth','-color','-intensity','-pointcloud','-point-cloud','-normal'))):
                camera_dirs.append(child)
            elif directory:
                for label in ('extri_param.json','intri_param.json'):
                    item=child/label
                    if exists(item) and not isdir(item):
                        if item.is_symlink() or getattr(os.stat(io_path(item), follow_symlinks=False), 'st_file_attributes', 0) & 0x400:
                            raise ValueError('相机标定文件不能是链接：'+str(item))
                        singles.append(item)
            elif name.startswith(('rgb_image_', 'depth_image_', 'property_', 'point_cloud_', 'intensity_image_')) or name in ('extri_param.json','intri_param.json'):
                singles.append(child)
        files = [p for d in camera_dirs for p in files_under(d, prune=False)
                 if p.suffix.casefold() in IMAGES | {'.json','.pcd','.ply','.tiff','.bin','.exr','.npy','.npz'}]
        files.extend(singles)
        if not any(p.suffix.lower() in IMAGES | {'.pcd','.ply','.bin','.npy','.npz'} for p in files):
            self.problem(str(file), str(folder), '未识别到外部虚拟相机数据，请核对 dataPath', 'missing_dependency')
        self.new_dirs.add(destination)
        for item in files:
            # Captured metadata is payload, not a source of further local dependencies.
            queued = len(self.queue)
            self.add(item, relative(file, self.source))
            if len(self.queue) > queued and self.queue[-1] == item:
                self.queue.pop()
        self._camera_folders.add(destination)
        self.notes.append('虚拟相机仅收集采集数据、属性与标定文件：'+str(destination))
        return destination

    def path_string(self, value, route, file):
        if not value or len(value) > 8192 or '\n' in value: return value
        key = route[-1].lower() if route else ''
        if value.startswith(('http:', 'https:', 'qrc:', ':/', '${')): return value
        # Serialized JSON values inside CBOR/string parameters are handled recursively.
        if value.lstrip().startswith(('{','[')):
            try:
                embedded = json.loads(value)
                rewritten = transform_json(embedded, lambda v, r: self.path_string(v, route+r, file))
                return json.dumps(rewritten, ensure_ascii=False) if rewritten != embedded else value
            except ValueError: return value
        historical = any(word in '.'.join(route).lower() for word in ('staging_relative_path','source_path','original_path','history','snapshot'))
        if historical or key in {'project_path','projectpath','import_path','lastdirectory','lastfilepath'}:return value
        output = any(word in key for word in OUTPUT_WORDS)
        if value.startswith('<resource>'):
            local=self.source/'resource'/value[len('<resource>'):].lstrip('/\\')
            if output:self.new_dirs.add(self.target(local))
            elif exists(local):self.implicit_reference(local,file,'.'.join(route),value,'方案内 <resource> 引用')
            return value
        suffix = Path(value.replace('\\', '/')).suffix.lower()
        pathish = ('path' in key or 'file' in key or 'directory' in key or key.endswith('dir'))
        owner=self.owner_at(file,route)
        active_virtual_data=key=='datapath' and isinstance(owner,dict) and owner.get('virtualMode') is True
        if suffix not in ASSETS and not pathish: return value
        if suffix not in ASSETS and not re.search(r'[\\/]', value) and key not in IMPORTANT and not output and not active_virtual_data: return value
        if key in {'description', 'name', 'objectname', 'modelname', 'message', 'error'}: return value
        library = any(part.lower() in {'workobject_library','tool_library'} for part in file.parts)
        library_model = library and (key.endswith('model_path') or key.endswith('cloud_path') or key=='model_file_path')
        owner=self.owner_at(file,route)
        active_virtual_data=key=='datapath' and isinstance(owner,dict) and owner.get('virtualMode') is True
        recipe_reference = identity(file) in self.recipe_files and suffix in ASSETS
        critical = key in IMPORTANT or library_model or active_virtual_data or recipe_reference or key.endswith(('relative_path','_model_path','_cloud_path'))
        original_value=value
        resource_key=(relative(file,self.source).casefold(),'.'.join(route),original_value)
        replacement_source=self.overrides.get(resource_key)
        if replacement_source:
            value=replacement_source;self.used_overrides.add(resource_key)
        candidates, absolute = self.candidates(value, file, key)
        target_source = next((candidate for candidate in candidates if exists(candidate)), None)
        if key == 'roipath' and not suffix and target_source is None and not absolute and not replacement_source:
            sidecar = candidates[0].with_suffix('.json') if candidates and candidates[0].name else None
            if sidecar and inside(sidecar, self.source) and exists(sidecar) and not isdir(sidecar):
                self.implicit_reference(sidecar, file, '.'.join(route), value, 'Vision ROI 配置')
                return original_value
        if critical and not output:
            names=[];node=self.document_objects.get(identity(file))
            for part in route:
                if isinstance(node,dict):
                    if node.get('objectName'):names.append(str(node['objectName']))
                    node=node.get(part)
                elif isinstance(node,list) and str(part).isdigit() and int(part)<len(node):node=node[int(part)]
                else:break
            self.resource_rows[resource_key]=dict(file=relative(file,self.source),field='.'.join(route),original=original_value,
                project=self.project(file).name,step=' / '.join(dict.fromkeys(names)),replacement=replacement_source or '',
                source_path=str(target_source or (candidates[0] if candidates else value)),found=target_source is not None,
                kind='directory' if target_source is not None and isdir(target_source) else 'file',can_replace=file.suffix.lower()!='.py')
        if output:
            target_source=next((p for p in candidates if inside(p,self.source)),None) or (candidates[0] if candidates else None)
            if target_source is None:return original_value
            self.new_dirs.add(self.target(target_source))
        if target_source is None:
            if critical and (suffix in ASSETS or pathish):
                reason = '配置引用的资源不存在：'
                if relative(file,self.source).replace('\\','/').casefold()=='resource/config/station.json':
                    reason = '工作站配置仍保留此资源引用，是否参与当前运行待核实：'
                self.problem(relative(file, self.source), value, reason + '.'.join(route), 'missing_dependency')
            return original_value
        if not output and not critical and (not inside(target_source,self.source) or isdir(target_source)):
            # Do not collect workstation logs, remembered dialogs, install paths, or metadata.
            return value
        camera_folder = (active_virtual_data and not output and isdir(target_source)
                         and not inside(target_source, self.source))
        destination = self.collect_camera_data(target_source, file) if camera_folder else self.target(target_source)
        if not camera_folder and exists(target_source) and not output:
            if key=='library_relative_path' and isdir(target_source):
                selected=target_source/'config.json'
                if exists(selected):self.add(selected,'工件库目录引用：'+relative(file,self.source))
                else:self.problem(relative(file,self.source),value,'工件库目录中缺少 config.json','missing_dependency')
            else:destination = self.add(target_source, relative(file, self.source), active=key=='scriptfilepath')
        if destination is None: return value
        base = self.target(self.runtime_base(file,key))
        # The solution root itself has target '.'.
        if historical or key == 'staging_relative_path': base = self.target(file).parent if key == 'staging_relative_path' else Path('.')
        if not absolute:
            original_path = Path(value.replace('/',os.sep).replace('\\',os.sep))
            # Preserve the original resolver's base when a sidecar uses file-relative paths.
            original_base = next((b for b in (self.runtime_base(file,key),self.project(file),self.source,file.parent)
                                  if identity(normal(b/original_path))==identity(target_source)),None)
            if original_base is not None: base = self.target(original_base)
        replacement = os.path.relpath(str(destination), str(base)).replace('\\', '/')
        record = {'project': self.project(file).name, 'file': relative(file,self.source),
                  'field': '.'.join(route), 'original': original_value, 'exported': replacement,
                  'dependency': str(destination).replace('\\','/')}
        if replacement_source:record['replacement_source']=str(target_source)
        if record not in self.references: self.references.append(record)
        # Keep already valid relative references: resolve using the same base in a moved copy.
        if not absolute and value.replace('\\','/') == replacement: return value
        if record not in self.rewrites: self.rewrites.append(record)
        return replacement

    def scan_python(self, path):
        key = identity(path)
        if key not in self.active_scripts: return
        if key in self.scanned_scripts: return
        self.scanned_scripts.add(key)
        try: tree = ast.parse(read(path).decode('utf-8-sig'), filename=str(path))
        except (UnicodeError, SyntaxError) as exc:
            self.notes.append({'file': str(path), 'note': '脚本未做语法依赖分析：'+str(exc)})
            return
        names = {'__file__': path}
        def evaluate(node):
            if isinstance(node, ast.Constant) and isinstance(node.value, str): return node.value
            if isinstance(node, ast.Name): return names.get(node.id)
            if isinstance(node, ast.Attribute) and node.attr == 'parent':
                val = evaluate(node.value)
                return Path(val).parent if val is not None else None
            if isinstance(node, ast.BinOp) and isinstance(node.op, ast.Div):
                left, right = evaluate(node.left), evaluate(node.right)
                return Path(left)/str(right) if left is not None and right is not None else None
            if isinstance(node, ast.Call):
                if isinstance(node.func, ast.Name) and node.func.id in ('Path','str') and node.args:
                    val = evaluate(node.args[0]); return Path(val) if val is not None and node.func.id=='Path' else val
                if isinstance(node.func, ast.Attribute) and node.func.attr in ('resolve','absolute'):
                    return evaluate(node.func.value)
                if isinstance(node.func, ast.Attribute) and node.func.attr in ('dirname','join'):
                    args = [evaluate(arg) for arg in node.args]
                    if args and all(v is not None for v in args):
                        return Path(args[0]).parent if node.func.attr=='dirname' else Path(args[0]).joinpath(*args[1:])
            return None
        for node in tree.body:
            if isinstance(node, ast.Assign):
                val = evaluate(node.value)
                if val is not None:
                    for target in node.targets:
                        if isinstance(target, ast.Name): names[target.id] = val
        for node in ast.walk(tree):
            if isinstance(node, ast.Call):
                for keyword in node.keywords:
                    if keyword.arg and keyword.arg.lower() in {'model_dir','prompt_dir','roi_path','model_path','config_path'}:
                        asset = evaluate(keyword.value)
                        if asset is not None:
                            asset = normal(asset if Path(asset).is_absolute() else path.parent/asset)
                            if exists(asset):
                                destination = self.add(asset, str(path))
                                self.references.append({'project': self.project(path).name, 'file':relative(path,self.source),
                                                        'field':'python:'+keyword.arg, 'original':str(asset),
                                                        'exported':str(destination), 'dependency':str(destination)})
                            elif key in self.active_scripts:
                                self.problem(relative(path,self.source),str(asset),'运行脚本依赖不存在：'+keyword.arg,'missing_dependency')
            module_names=[];module_base=path.parent
            if isinstance(node,ast.Import):module_names=[item.name for item in node.names]
            elif isinstance(node,ast.ImportFrom):
                for _ in range(max(0,node.level-1)):module_base=module_base.parent
                prefix=node.module or ''
                if prefix:module_names.append(prefix)
                module_names.extend((prefix+'.' if prefix else '')+item.name for item in node.names if item.name!='*')
            for module in module_names:
                parts=module.split('.')
                for n in range(1,len(parts)+1):
                    location=module_base.joinpath(*parts[:n]);local=location.with_suffix('.py')
                    if exists(local):self.add(local,str(path),active=True)
                    if exists(location/'__init__.py'):self.add(location/'__init__.py',str(path),active=True)
                binary_base=module_base.joinpath(*parts[:-1]);binary_name=parts[-1]
                if not isdir(binary_base):continue
                with os.scandir(io_path(binary_base)) as entries:
                    for entry in entries:
                        if entry.name.startswith(binary_name+'.') and entry.name.endswith('.pyd'):
                            self.add(binary_base/entry.name,str(path))
                            for sibling in files_under(binary_base):
                                if sibling.parent==binary_base and sibling.suffix.lower()=='.dll':self.add(sibling,str(path))
        # Hard-coded asset paths become paths based on the copied script, without executing it.
        raw = read(path)
        lines = raw.splitlines(keepends=True)
        offsets, offset = [], 0
        for line in lines: offsets.append(offset); offset += len(line)
        replacements = []
        for node in ast.walk(tree):
            if isinstance(node,ast.Constant) and isinstance(node.value,str) and '\n' not in node.value:
                value = node.value
                if not re.match(r'^(?:[A-Za-z]:[\\/]|[\\/]{2})',value): continue
                if Path(value.replace('\\','/')).suffix.lower() not in ASSETS: continue
                replacement = self.path_string(value,('python','configFile'),path)
                if replacement == value: continue
                expression = "str(__import__('pathlib').Path(__file__).resolve().parent / %r)" % replacement
                start = offsets[node.lineno-1]+node.col_offset
                end = offsets[node.end_lineno-1]+node.end_col_offset
                replacements.append((start,end,expression.encode('utf-8')))
        for start,end,expression in sorted(replacements,reverse=True): raw = raw[:start]+expression+raw[end:]
        if replacements:
            ast.parse(raw.decode('utf-8-sig'))
            self.script_contents[key] = raw
        # Engine caches and sidecar parameters are coupled to the selected model folder.

    def plan(self):
        if self.raw_snapshot:
            for path in files_under(self.source,prune=False):self.add(path,'方案清单无法解析：原目录文件快照')
            self.queue.clear();self.notes.append('方案清单无法解析，大小预估包括原目录所有文件；未分析或修正依赖地址。')
            return self
        self.baseline()
        self.process_queue()
        for key in self.overrides.keys()-self.used_overrides:
            self.problem(key[0],key[2],'替代来源未匹配到当前配置，请重新检查依赖：'+key[1],'override_mismatch')
        return self

    def process_queue(self):
        while self.queue:
            path = self.queue.popleft()
            suffix = path.suffix.lower()
            if suffix in {'.vis','.viz','.json','.msoln'} or path.name == '.msoln':
                if identity(path) in self.documents: continue
                try:
                    doc = Document(path)
                    self.document_objects[identity(path)]=doc.obj
                    self.runtime_links(path,doc.obj)
                    self.documents[identity(path)] = (doc, doc.rewrite(lambda v,r: self.path_string(v,r,path)))
                except (ValueError, UnicodeError, IndexError, TypeError) as exc:
                    self.problem(relative(path,self.source), '', '无法安全解析配置：'+str(exc))
            elif suffix == '.py': self.scan_python(path)

    def resource_project_rows(self):
        """Attribute shared dependencies to concrete consumers, without guessing by filename."""
        def owner(path):
            project=self.project(path)
            return project.name if project!=self.source else ''
        def norm(value):return str(value).replace('\\','/').strip('/').casefold()
        selected={identity(path):(path,dest) for path,dest in self.files.values()}
        dests={norm(dest):key for key,(path,dest) in selected.items()}
        usage={key:({(owner(path),'')} if owner(path) else set()) for key,(path,_) in selected.items()}
        fields={(norm(row['file']),row['field']):row.get('step','') for row in self.resource_rows.values()}
        edges=[]
        for ref in self.references:
            source=identity(self.source/ref['file']);target=norm(ref['dependency'])
            targets=[dests[target]] if target in dests else [key for dest,key in dests.items() if dest.startswith(target+'/')]
            step=fields.get((norm(ref['file']),ref.get('field','')),'')
            for target_key in targets:edges.append((source,target_key,step))
        for _ in range(len(selected)+1):
            changed=False
            for source,target,step in edges:
                incoming={(project,origin_step or step) for project,origin_step in usage.get(source,set())}
                before=len(usage.setdefault(target,set()));usage[target].update(incoming)
                changed=changed or len(usage[target])!=before
            if not changed:break
        station=self.document_objects.get(identity(self.source/'resource/config/station.json'),{})
        setup=station.get('setup',{}) if isinstance(station,dict) else {}
        roles=setup.get('vision_roles',{}) if isinstance(setup,dict) else {}
        known={p.name for p in self.projects};bindings={}
        def scan(node,route=()):
            if isinstance(node,dict):
                templates=node.get('templates',{});runtime=node.get('runtime_bindings',[])
                if isinstance(templates,dict) and isinstance(runtime,list):
                    for binding in runtime:
                        if not isinstance(binding,dict):continue
                        template=templates.get(binding.get('artifact_role'),{})
                        role=roles.get(binding.get('project_role'),{}) if isinstance(roles,dict) else {}
                        if not isinstance(template,dict) or not isinstance(role,dict):continue
                        project=role.get('project_name','');path=template.get('library_relative_path','')
                        if path and project in known:bindings.setdefault(norm(path),set()).add((project,str(binding.get('step_name',''))))
                for key,child in node.items():
                    if str(key).lower() not in {'history','snapshot','last_attempt'}:scan(child,route+(str(key),))
            elif isinstance(node,list):
                for index,child in enumerate(node):scan(child,route+(str(index),))
        scan(setup)
        result=[]
        for original in self.resource_rows.values():
            row=dict(original);path=self.source/row['file'];direct=owner(path)
            uses=set(usage.get(identity(path),set()));basis='工程文件或依赖引用链'
            if direct:uses={item for item in uses if item[0]!=direct}|{(direct,row.get('step',''))}
            if norm(row['file'])=='resource/config/station.json':
                declared=bindings.get(norm(row['original']),set())
                if declared:uses=set(declared);basis='工作站配置声明的工程绑定；不代表当前组合正在使用'
                elif not uses and row.get('field','').startswith('setup.workpieces.'):
                    role=roles.get('setup.workpiece',{}) if isinstance(roles,dict) else {}
                    if isinstance(role,dict) and role.get('project_name') in known:
                        uses.add((role['project_name'],'工件模板登记'));basis='工作站配置中的模板创建工程'
            projects=sorted({project for project,_ in uses})
            row['projects']=projects
            row['project']='\n'.join(projects) if projects else '方案公共配置（未关联具体工程）'
            row['project_attribution']=[dict(project=project,step=step,basis=basis) for project,step in sorted(uses)]
            if not direct and uses:
                row['step']='\n'.join(project+' / '+step if step else project for project,step in sorted(uses))
            row['project_detail']=basis+'\n'+row['step'] if projects else '来源：'+row['file']+'\n没有找到可验证的具体工程引用，不以方案名称代替工程。'
            result.append(row)
        return result

    def review_dependency_issues(self):
        """Separate uncertain registrations from proven runtime dependencies, without deletion.

        An unselected recipe is still a runtime root. Unrecognized sidecar configs are
        NOT declared unused: keep their original files and expose an explicit review.
        """
        station='resource/config/station.json'
        def norm(value):return str(value).replace('\\','/').strip('/').casefold()
        def registration(file,field):
            return norm(file)==station and field.startswith(('setup.workpieces.','setup.combinations.')) and '.templates.' in field and field.endswith('library_relative_path')
        rows=list(self.resource_rows.values())
        def row_for(issue):
            return next((r for r in rows if r['file']==issue['file'] and
                (r['original']==issue['value'] or r['replacement']==issue['value']) and
                issue['reason'].endswith(r['field'])),None)
        # Native project entries and well-known automatic settings are mandatory.
        known={'station.json','station_type.json','plc_io_config.json','global_variables.json',
               'parameter_recipe_config.json','labelmap.json','tool_config.json','model_affines.json'}
        required_sources={identity(p) for p,_ in self.files.values()
            if p.suffix.lower() in {'.vis','.viz','.msoln','.py'} or p.name.lower() in known or p.name=='.msoln'}
        required_sources.update(self.recipe_files)
        edges=[]
        for ref in self.references:
            if registration(ref['file'],ref.get('field','')):continue
            edges.append((identity(self.source/ref['file']),identity(self.source/ref['dependency'])))
        for _ in range(len(edges)+1):
            additions={target for source,target in edges if source in required_sources}
            additions -= required_sources
            if not additions:break
            required_sources.update(additions)
        required,review=[],[]
        for issue in self.problems:
            row=row_for(issue);scope='';reason=''
            if row is not None and registration(row['file'],row['field']):
                candidates,_=self.candidates(row['original'],self.source/row['file'],'library_relative_path')
                explicit=any(identity(candidate) in required_sources for candidate in candidates)
                # A missing reference in any actual recipe/project takes priority, too.
                explicit=explicit or any(r['file']!=row['file'] and
                    identity(self.source/r['file']) in required_sources and
                    norm(r['original'])==norm(row['original']) for r in rows)
                if not explicit:
                    scope='unverified_registration';reason='仅发现工作站模板登记，未找到工程或配方的实际引用；可能残留，尚未证明无用。'
            file=self.source/issue['file']
            if not scope and norm(issue['file'])!='.msoln' and inside(file,self.source) and identity(file) not in required_sources:
                if issue.get('kind') in {'invalid_config','missing_dependency'} and file.suffix.lower()=='.json':
                    scope='unverified_sidecar';reason='配置由目录扫描收集，未找到工程或配方引用链；保留原文件，是否自动加载待核对。'
            if scope:
                review.append(dict(issue,scope=scope,field=row['field'] if row else '',assessment=reason))
            else:required.append(issue)
        return required,review

    def report(self):
        size, groups, selected = 0, {}, []
        for key, (path, destination) in self.files.items():
            length = os.stat(io_path(path)).st_size
            group = destination.parts[0]
            size += length
            groups[group] = groups.get(group, 0) + length
            selected.append(dict(source=str(path), exported=destination.as_posix(), bytes=length,
                                 reasons=sorted(self.selection_reasons.get(key, set()))))
        resource_rows=self.resource_project_rows()
        required, review = self.review_dependency_issues()
        review_fields={(row['file'],row.get('field','')) for row in review}
        for row in resource_rows:
            row['review_only']=(row['file'],row['field']) in review_fields
        grouped = {}
        for problem in required:
            key = (problem['file'], problem['value'], problem.get('kind','invalid_config'))
            item = grouped.setdefault(key,dict(file=key[0],value=key[1],kind=key[2],count=0,reasons=[]))
            item['count'] += 1
            if problem['reason'] not in item['reasons']: item['reasons'].append(problem['reason'])
        return {'source':str(self.source), 'files':len(self.files), 'bytes':size,
                'solution_profile':'full','profile_label':'完整运行包',
                'selection_mode':'raw_snapshot' if self.raw_snapshot else 'runtime_dependencies','selected_files':selected,
                'bytes_by_folder':groups,
                'rewrites':self.rewrites, 'references':self.references,
                'problems':required, 'grouped_problems':list(grouped.values()), 'notes':self.notes, 'resources':resource_rows,
                'review_items':review,
                'recipes':[dict(file=relative(path,self.source),project=self.project(path).name,
                    bytes=os.stat(io_path(path)).st_size) for path,_ in self.files.values() if identity(path) in self.recipe_files],
                'missing_dependencies':[p for p in required if p.get('kind')=='missing_dependency'],
                'blocking_errors':[p for p in required if p.get('kind')!='missing_dependency'],
                'status':'blocked' if required else 'review_needed' if review else 'ready',
                'verification':'文件依赖与路径静态检查；未启动 Vision/Viz 或运行机器人'}

    def export(self, output, make_zip=True, allow_missing=False, force_export=False, include_report=True, progress=None, *, staging=None, checked_report=None):
        required,_ = self.review_dependency_issues()
        if required and not force_export and (not allow_missing or any(p.get('kind')!='missing_dependency' for p in required)):
            raise ValueError('依赖检查未通过，详见检查报告。')
        output = normal(output)
        if exists(output): raise ValueError('输出已经存在，拒绝覆盖：'+str(output))
        if inside(self.source, output): raise ValueError('输出目录不能是原方案的父目录。')
        if staging is None:
            partial = Path(str(output)+'.partial')
            if exists(partial): raise ValueError('临时输出已经存在：'+str(partial))
            os.makedirs(io_path(partial))
        else:
            partial = normal(staging)
            if (partial.parent != output.parent or partial.resolve() != partial
                    or any(partial.iterdir()) or inside(partial, self.source)):
                raise ValueError('副本暂存目录无效')
        made = {partial}
        total = len(self.files)
        for index, (path, destination) in enumerate(self.files.values(),1):
            if progress:
                progress("复制与更新路径", str(destination), index-1, total)
            to = partial/destination
            if to.parent not in made:
                os.makedirs(io_path(to.parent), exist_ok=True)
                made.add(to.parent)
            if identity(path) in self.documents:
                doc, content = self.documents[identity(path)]
                if read(path) != doc.raw: raise ValueError('导出期间原工程被更改，请保存并停止编辑后重试：'+str(path))
                write(to,content)
            elif identity(path) in self.script_contents:
                write(to,self.script_contents[identity(path)])
            else:
                before = os.stat(io_path(path))
                shutil.copy2(io_path(path),io_path(to))
                after = os.stat(io_path(path))
                if (before.st_size,before.st_mtime_ns)!=(after.st_size,after.st_mtime_ns):
                    raise ValueError('导出期间资源发生变化：'+str(path))
            if index % 100 == 0 or index == total:
                print('已复制 %d / %d' % (index,total),flush=True)
        if progress:
            progress("校验副本", "", total, total)
        for directory in self.new_dirs: os.makedirs(io_path(partial/directory),exist_ok=True)
        # Parse every rewritten document again, then verify copied dependencies before publishing.
        for path,destination in self.files.values():
            if identity(path) in self.documents:
                if progress:
                    progress("校验副本", str(destination), total, total)
                Document(partial/destination)
        for ref in self.references:
            if not exists(partial/Path(ref['dependency'])):
                if progress:
                    progress("校验副本", ref['dependency'], total, total)
                raise ValueError('复制后依赖丢失：'+ref['dependency'])
        if progress:
            progress("写入转移报告", "", total, total)
        report = dict(checked_report) if checked_report is not None else self.report()
        report['export'] = str(output)
        report['status']='incomplete' if required else 'review_needed' if report['review_items'] else 'ready'
        report['allow_missing_dependencies']=bool(allow_missing)
        report['force_export']=bool(force_export)
        if include_report:
            from export_notes import write_notes
            write_notes(partial,report)
        self.finalize_export(partial)
        if staging is not None:
            if progress:
                progress("生成正式目录", "", total, total)
            if inside(output.resolve(strict=False), self.source):
                raise ValueError("目标路径已变化，请重新选择")
            self.before_publish(partial)
        publish_move(partial,output)
        if make_zip:
            archive_path = Path(str(output)+'.zip')
            if exists(archive_path): raise ValueError('压缩包已存在，拒绝覆盖。')
            temporary_zip = Path(str(archive_path)+'.partial')
            with zipfile.ZipFile(io_path(temporary_zip),'x',compression=zipfile.ZIP_DEFLATED,compresslevel=1,allowZip64=True,strict_timestamps=False) as archive:
                for directory in sorted(self.new_dirs,key=str):
                    archive.writestr(output.name+'/'+str(directory).replace('\\','/').rstrip('/')+'/',b'')
                for path in files_under(output, prune=False):
                    arcname = output.name+'/'+relative(path,output)
                    # Already compressed weights are expensive to recompress and rarely shrink.
                    method = zipfile.ZIP_STORED if path.suffix.lower() in MODELS else zipfile.ZIP_DEFLATED
                    archive.write(io_path(path),arcname,compress_type=method)
            publish_move(temporary_zip,archive_path)
        return output

    def before_publish(self, folder):
        pass

    def finalize_export(self, folder):
        pass


class BasicExporter(Exporter):
    """BAT-compatible selected-model scope. It is deliberately not a full runtime bundle."""
    def select_basic(self):
        pending=[(self.source,False,False)];selected={};directories=set()
        configs={'station.json','station_type.json','parameter_recipe_config.json','global_variables.json',
                 'calib_setting.json','calib_data.json','intri_param.json','extri_param.json','cam2d_param.json'}
        prune=PRUNE|{'state','results'}
        geometry=GEOMETRY-{'.mrob'}
        while pending:
            folder,copy_all,keep_models=pending.pop()
            with os.scandir(io_path(folder)) as scan:entries=sorted(scan,key=lambda x:x.name.casefold())
            names={e.name.casefold() for e in entries if e.is_file(follow_symlinks=False)}
            has_viz=any(n.endswith('.viz') for n in names)
            viz_project=has_viz or any(n.endswith('.mrob') for n in names)
            project=folder==self.source or viz_project or any(n.endswith(('.vis','.msoln')) for n in names)
            python=any(n.endswith('.py') for n in names)
            for entry in entries:
                path=folder/entry.name;name=entry.name.casefold();rel=relative(path,self.source).casefold();is_dir=entry.is_dir(follow_symlinks=False)
                if is_dir and name=='_solution_exports':continue
                if is_dir and not copy_all and (name in prune or re.search(r'(^|/)communication/[^/]+_backup$',rel)):continue
                model_dir=is_dir and (name in {'tool_library','workobject_library'} or has_viz and name in {'model_library','models','end_effectors'})
                selected_dir=model_dir or is_dir and (name in {'resource','config','model_library'} or re.search(r'(^|/)station/models$',rel) or viz_project and name in {'models','end_effectors'} or project and name=='templates' or python and name=='prompt')
                selected_file=not is_dir and (re.search(r'\.(vis|viz|msoln|mrob|py|ps1|bat|cmd|sh|lua|js|ts)$',name) or name in configs or name.endswith('.json') and name!='backup_task_records.json' and (project or python or re.search(r'(^|/)(station|io|calibration|templates)/',rel)) or rel.startswith('communication/') and re.search(r'\.(json|proto|md|txt|ini|cfg|yaml|yml|toml|xml|csv|bat|ps1)$',name) or python and (name=='requirements.txt' or re.search(r'\.(ini|cfg|yaml|yml|toml)$',name)))
                take_all=copy_all or selected_dir;keep=keep_models or model_dir
                if entry.is_symlink() or getattr(entry.stat(follow_symlinks=False),'st_file_attributes',0)&0x400:
                    if take_all or selected_file:raise ValueError('基础导出遇到链接，未跟随：'+str(path))
                    continue
                if is_dir:
                    if take_all:directories.add(Path(relative(path,self.source)))
                    pending.append((path,take_all,keep));continue
                if not (take_all or selected_file):continue
                if '/workobject_library/' in '/'+rel and name in {'original_surface.ply','original_edge.ply'}:continue
                suffix=path.suffix.casefold();keep_geometry=keep and suffix in geometry
                is_model=suffix in GEOMETRY|MODELS or bool(re.search(r'(^|/)2d_matching_v2/[^/]+/(field\.bin|index\.bin|matchmodel\.json)$',rel) or re.search(r'(^|/)binpath/model\.bin$',rel))
                if is_model and not keep_geometry:continue
                if not keep_geometry and not re.search(r'\.(vis|viz|msoln|json|ini|cfg|conf|properties|yaml|yml|toml|xml|csv|txt|proto|py|ps1|bat|cmd|sh|lua|js|ts)$',name):continue
                selected[identity(path)]=path
        return selected,directories

    def plan(self):
        if self.raw_snapshot:raise ValueError('基础精简包需要可解析的 .msoln；请改用完整运行包并选择直接导出原文件。')
        self.baseline()
        allowed,dirs=self.select_basic()
        for path in allowed.values():self.add(path,'基础精简范围：工程、配置、脚本与指定模型库',active=path.suffix.lower()=='.py')
        self.process_queue()
        for key in self.overrides.keys()-self.used_overrides:
            self.problem(key[0],key[2],'替代来源未匹配到当前配置，请重新检查依赖：'+key[1],'override_mismatch')
        self.profile_omissions=[dict(source=str(path),exported=str(dest).replace('\\','/'),bytes=os.stat(io_path(path)).st_size,
            reason='按基础精简范围省略；该文件曾被依赖分析收集，相关工程功能可能需要它') for key,(path,dest) in self.files.items() if key not in allowed]
        self.files={key:pair for key,pair in self.files.items() if key in allowed}
        self.destinations={str(dest).casefold():path for path,dest in self.files.values()}
        dests={str(dest).replace('\\','/').casefold() for path,dest in self.files.values()}
        self.profile_omitted_references=[];references=[]
        for ref in self.references:
            dep=ref['dependency'].replace('\\','/').strip('/').casefold()
            if dep in dests or any(p.startswith(dep+'/') for p in dests):references.append(ref)
            else:self.profile_omitted_references.append(ref)
        self.references=references
        self.new_dirs.update(dirs)
        self.notes.append('基础精简范围沿用 export_solution(1).bat 的文件筛选方式；省略资源单独列出，不承诺独立运行所有功能。')
        return self

    def report(self):
        report=super().report();report.update(solution_profile='basic',selection_mode='basic_selected_models',
            profile_label='基础精简包',profile_omissions=getattr(self,'profile_omissions',[]),
            profile_omitted_references=getattr(self,'profile_omitted_references',[]),
            full_runtime_dependencies_collected=not bool(getattr(self,'profile_omissions',[])))
        excluded={identity(row['source']) for row in getattr(self,'profile_omissions',[])}
        for row in report['resources']:
            source=row.get('source_path','')
            row['profile_omitted']=bool(source and (identity(source) in excluded or any(inside(Path(path),Path(source)) for path in excluded)))
        return report


def make_exporter(source,profile='full',**kwargs):
    selection=kwargs.pop('selected_projects',None)
    data_selection=kwargs.pop('data_selection',None)
    if profile=='virtual':
        from virtual_project_export import VirtualProjectExporter
        return VirtualProjectExporter(source,selected_projects=selection,**kwargs)
    if profile == 'runtime_no_data':
        from solution_data_selection import RuntimeWithoutReplay
        return RuntimeWithoutReplay(source, **kwargs)
    if profile not in ('basic','full'):raise ValueError('请选择有效的方案导出范围。')
    exporter_type=BasicExporter if profile=='basic' else Exporter
    if data_selection is not None:
        from solution_data_selection import CaptureDataMixin
        exporter_type=type('CaptureDataExporter',(CaptureDataMixin,exporter_type),{})
        return exporter_type(source,data_selection=data_selection,**kwargs)
    return exporter_type(source,**kwargs)

def main(argv=None):
    parser = argparse.ArgumentParser(description='提取带依赖、自动修正路径的便携方案')
    parser.add_argument('source', nargs='?')
    parser.add_argument('--output', type=Path)
    parser.add_argument('--report', type=Path)
    parser.add_argument('--check-only', action='store_true')
    parser.add_argument('--no-zip', action='store_true')
    args = parser.parse_args(argv)
    source = args.source or input('请输入直接包含 .msoln 的方案目录：').strip().strip('"')
    exporter = Exporter(source).plan()
    report = exporter.report()
    stamp = time.strftime('%Y%m%d_%H%M%S')+'_'+str(os.getpid())
    output = args.output or exporter.source/'_solution_exports'/(exporter.source.name+'_portable_'+stamp)
    report_path = args.report.with_suffix('.txt') if args.report else (Path(__file__).parent/('方案检查_'+stamp+'.txt') if args.check_only or report['problems'] else None)
    if report_path:
        from export_notes import render_notes
        write(report_path,render_notes(report).encode('utf-8-sig'))
    print('已检查 %d 个文件，需修正 %d 处路径，约 %.1f MiB。' %
          (report['files'],len(report['rewrites']),report['bytes']/1024**2),flush=True)
    if report['problems']:
        for problem in report['problems'][:15]: print('需处理：'+json.dumps(problem,ensure_ascii=False),flush=True)
        print('未生成可用方案，未修改原工程。检查报告：'+str(report_path),flush=True)
        return 2
    if not args.check_only:
        exporter.export(output,not args.no_zip,include_report=report_path is None)
        print('导出完成：'+str(output),flush=True)
        if not args.no_zip: print('压缩包：'+str(output)+'.zip',flush=True)
    if report_path:print('检查说明：'+str(report_path),flush=True)
    return 0


if __name__ == '__main__':
    try:
        if hasattr(sys.stdout,'reconfigure'): sys.stdout.reconfigure(encoding='utf-8',errors='replace')
        if hasattr(sys.stderr,'reconfigure'): sys.stderr.reconfigure(encoding='utf-8',errors='replace')
        sys.exit(main())
    except Exception as error:
        print('导出失败：'+str(error),file=sys.stderr)
        print('未修改任何原方案文件；不完整输出会保留为 .partial，不能当成完成包。',file=sys.stderr)
        sys.exit(1)
