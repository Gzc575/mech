"""Local solution/log bundle worker. No third-party dependencies; never runs a project."""
import argparse
import contextlib
import datetime as dt
import hashlib
import io
import json
import os
from pathlib import Path
import stat
import sys
import time
import uuid
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from solution_export import Exporter, make_exporter, io_path, inside, publish_move, MODELS

COMPONENTS = {
    'viz': ('Mech-Viz', 'Mech-Viz'),
    'vision': ('Mech-Vision', 'Mech-Vision'),
    'center': ('Center', 'Communication Component'),
}


def emit(kind, message='', **fields):
    print(json.dumps(dict(type=kind, message=message, **fields), ensure_ascii=False), flush=True)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def signature(path):
    s = os.stat(io_path(path), follow_symlinks=False)
    return s.st_size, s.st_mtime_ns


def check_cancel(cancel_file):
    if cancel_file and Path(cancel_file).exists():
        raise InterruptedError('已取消；未完成的文件保留为 .partial，不会标记为完成。')


def regular(path):
    s = os.stat(io_path(path), follow_symlinks=False)
    if stat.S_ISLNK(s.st_mode) or getattr(s, 'st_file_attributes', 0) & 0x400:
        raise ValueError('日志中包含链接或重解析点，请先确认：' + str(path))
    return s


def enumerate_logs(root, day=None, through=None):
    regular(root)
    paths, directories = [], []
    for folder, dirs, names in os.walk(io_path(root), followlinks=False):
        folder = Path(folder)
        for name in dirs:
            regular(folder / name)
            directories.append(folder / name)
        for name in names:
            path = folder / name
            s = regular(path)
            if not stat.S_ISREG(s.st_mode):
                raise ValueError('日志中存在非常规文件：' + str(path))
            if day is None or day <= dt.datetime.fromtimestamp(s.st_mtime).date() <= (through or day):
                paths.append((path, s.st_size, s.st_mtime_ns))
    return paths, directories


def html_baseline(folder):
    return {str(p): signature(p) for p in folder.glob('*.html') if p.is_file()}


def cleanup_baseline(folders,day=None,through=None):
    result = []
    for component, folder in folders.items():
        paths, _ = enumerate_logs(folder,day,through)
        for path, size, mtime in paths:
            if path.suffix.lower() not in ('.html', '.htm'):
                continue
            before = os.stat(io_path(path), follow_symlinks=False)
            data = Path(io_path(path)).read_bytes()
            after = os.stat(io_path(path), follow_symlinks=False)
            if (before.st_size, before.st_mtime_ns, before.st_ino) != (after.st_size, after.st_mtime_ns, after.st_ino):
                continue  # Already being updated: do not nominate it for deletion.
            result.append(dict(component=component, path=str(path), root=str(folder), size=size,
                               mtime=mtime, inode=before.st_ino, sha256=digest(data)))
    return result


def delete_unchanged_html(item):
    path = Path(item['path'])
    if path.suffix.lower() not in ('.html', '.htm') or not inside(path, Path(io_path(item['root']))):
        raise ValueError('清理目标不在所选软件的 logs 内。')
    regular(path)
    # On Windows deny concurrent writers and delete using this same verified file handle.
    if os.name == 'nt':
        import ctypes
        from ctypes import wintypes
        import msvcrt
        kernel = ctypes.WinDLL('kernel32', use_last_error=True)
        create = kernel.CreateFileW
        create.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID,
                           wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
        create.restype = wintypes.HANDLE
        handle = create(io_path(path), 0x80000000 | 0x10000, 1, None, 3, 0x00200000, None)
        if handle == wintypes.HANDLE(-1).value:
            raise ctypes.WinError(ctypes.get_last_error())
        fd = msvcrt.open_osfhandle(handle, os.O_RDONLY)
        with os.fdopen(fd, 'rb') as stream:
            s = os.fstat(stream.fileno())
            if (s.st_size, s.st_mtime_ns, s.st_ino) != (item['size'], item['mtime'], item['inode']):
                return False
            if digest(stream.read()) != item['sha256']:
                return False
            class Disposition(ctypes.Structure):
                _fields_ = [('DeleteFile', ctypes.c_ubyte)]
            disposition = Disposition(True)
            set_info = kernel.SetFileInformationByHandle
            set_info.argtypes = [wintypes.HANDLE, ctypes.c_int, wintypes.LPVOID, wintypes.DWORD]
            set_info.restype = wintypes.BOOL
            if not set_info(handle, 4, ctypes.byref(disposition), ctypes.sizeof(disposition)):
                raise ctypes.WinError(ctypes.get_last_error())
        return True
    s = path.stat()
    if (s.st_size, s.st_mtime_ns, s.st_ino) != (item['size'], item['mtime'], item['inode']):
        return False
    if digest(path.read_bytes()) != item['sha256']:
        return False
    path.unlink()
    return True


def cleanup_old_html(baseline):
    deleted, preserved, skipped = [], [], []
    for item in baseline:
        try:
            if delete_unchanged_html(item): deleted.append(item['path'])
            else: preserved.append(item['path'])
        except FileNotFoundError:
            preserved.append(item['path'])
        except Exception as error:
            skipped.append(dict(path=item['path'], reason=str(error)))
    return dict(deleted=deleted, preserved=preserved, skipped=skipped)


def native_html(path):
    """Accept Qt's native rich-text export, not a generated replacement page."""
    before = signature(path)
    data = Path(io_path(path)).read_bytes()
    if before != signature(path) or len(data) != before[0]:
        raise OSError('HTML 仍在写入')
    probe = data[:16384].lower()
    if b'<html' not in probe or b'qrichtext' not in probe or b'</html>' not in data[-4096:].lower():
        raise ValueError('不是完整的软件原生 HTML：' + str(path))
    return data


def wait_native(folders, cancel_file=None, timeout=900, interval=0.4, stable_for=1.2):
    # Take all baselines before announcing readiness; pre-existing HTML cannot satisfy this run.
    baseline = {key: html_baseline(path) for key, path in folders.items()}
    emit('ready', '请在所选软件的“日志”面板点击“导出”；新 HTML 被检测到后自动继续。',
         components=list(folders), folders={k: str(v) for k, v in folders.items()})
    captured, seen = {}, {}
    deadline = time.monotonic() + timeout
    while len(captured) != len(folders):
        check_cancel(cancel_file)
        if time.monotonic() >= deadline:
            missing = '、'.join(COMPONENTS[k][0] for k in folders if k not in captured)
            raise TimeoutError('等待软件内导出超过 15 分钟：' + missing + '。请重新开始，再点击软件的“导出”。')
        for key, folder in folders.items():
            if key in captured:
                continue
            candidates = []
            for path in folder.glob('*.html'):
                try:
                    regular(path)
                    sig = signature(path)
                    if baseline[key].get(str(path)) != sig and sig[0]:
                        candidates.append((sig[1], path, sig))
                except FileNotFoundError:
                    continue
            for _, path, sig in sorted(candidates, reverse=True):
                identity = (key, str(path))
                if identity not in seen or seen[identity][0] != sig:
                    seen[identity] = (sig, time.monotonic())
                    continue
                if time.monotonic() - seen[identity][1] < stable_for:
                    continue
                try:
                    data = native_html(path)
                except (OSError, ValueError):
                    continue
                captured[key] = dict(path=str(path), data=data, sha256=digest(data),
                                     generated_at=dt.datetime.now().isoformat(timespec='seconds'))
                emit('native', COMPONENTS[key][0] + '：已收到本次原生 HTML', component=key, path=str(path))
                break
        time.sleep(interval)
    return captured


def copy_snapshot(source, target, size, mtime_ns, cancel_file):
    regular(source)
    current = signature(source)
    changed_before = current != (size, mtime_ns)
    if changed_before:
        if current[0] <= size:
            raise OSError('日志在开始复制前被截断或替换，请重新导出：' + str(source))
        # Start this file's snapshot at the current length, including intervening appends.
        size, mtime_ns = current
    target.parent.mkdir(parents=True, exist_ok=True)
    h = hashlib.sha256()
    with open(io_path(source), 'rb') as src, open(io_path(target), 'xb') as dst:
        remaining = size
        while remaining:
            check_cancel(cancel_file)
            block = src.read(min(1024 * 1024, remaining))
            if not block:
                raise OSError('日志在复制中被截断或轮转，请重新导出：' + str(source))
            dst.write(block)
            h.update(block)
            remaining -= len(block)
    after = signature(source)
    # Appending logs is supported: only the length observed at snapshot time is copied.
    changed = after != (size, mtime_ns)
    if changed and after[0] <= size:
        raise OSError('日志在复制中被替换或改写，请重新导出：' + str(source))
    if changed:
        # Size growth alone cannot distinguish append from a replacement with a larger file.
        prefix = hashlib.sha256()
        with open(io_path(source), 'rb') as stream:
            remaining = size
            while remaining:
                check_cancel(cancel_file)
                block = stream.read(min(1024 * 1024, remaining))
                if not block:
                    raise OSError('日志在校验中被截断：' + str(source))
                prefix.update(block)
                remaining -= len(block)
        if prefix.digest() != h.digest():
            raise OSError('日志在复制中被改写，请重新导出：' + str(source))
    return dict(bytes=size, sha256=h.hexdigest(), changed_before_copy=changed_before, changed_during_copy=changed,
                source_bytes_after_copy=after[0])


def validate_config(config):
    selected = config.get('components', [])
    if len(selected) != len(set(selected)) or any(k not in COMPONENTS for k in selected):
        raise ValueError('无效的软件选择。')
    if config.get('log_mode', 'all') not in ('all', 'html', 'today', 'range'):
        raise ValueError('请选择有效的日志范围。')
    solution = config.get('solution', '').strip()
    if not selected and not solution:
        raise ValueError('至少选择一种导出内容。')
    suite = Path(config.get('suite', '')).resolve() if selected else None
    if not str(config.get('output', '')).strip():
        raise ValueError('请选择导出位置。')
    output = Path(config['output']).resolve()
    if suite and (not config.get('suite') or not suite.is_dir()):
        raise ValueError('请选择正确的软件安装目录。')
    folders = {key: suite / COMPONENTS[key][1] / 'logs' for key in selected}
    for key, folder in folders.items():
        if not folder.is_dir():
            raise ValueError(COMPONENTS[key][0] + ' 日志目录不存在：' + str(folder))
        regular(folder)
    if suite and inside(output, suite):
        raise ValueError('导出位置请选择软件安装目录以外的文件夹。')
    if solution and inside(output, Path(solution).resolve()):
        raise ValueError('导出位置请选择原方案目录以外的文件夹。')
    return selected, solution, suite, output, folders


def failure_summary(review):
    groups = review.get('grouped_problems')
    if groups is None:
        groups = [dict(p,count=1,reasons=[p['reason']]) for p in review.get('problems', [])]
    lines = []
    for item in groups:
        prefix = '缺失资源' if item.get('kind') == 'missing_dependency' else '配置问题'
        lines.append('%s：%s\n来源：%s（%d 处引用）\n%s' % (
            prefix, item.get('value') or '请查看原因', item['file'], item.get('count',1), '\n'.join(item.get('reasons',[])[:2])))
    return '\n\n'.join(lines)


def estimate_bundle(exporter, folders, log_mode, cancel_file=None, day=None, through=None, *, report=None):
    if log_mode=='today' and day is None:day=dt.datetime.now().date()
    review = report if report is not None else exporter.report() if exporter else {}
    groups = [dict(name='方案 / ' + name, bytes=size) for name,size in review.get('bytes_by_folder',{}).items()]
    logs_bytes = logs_count = 0
    fresh = []
    for key, folder in folders.items():
        check_cancel(cancel_file)
        if log_mode == 'html' and key in ('viz','vision'):
            fresh.append(COMPONENTS[key][0]);continue
        paths,_ = enumerate_logs(folder,day,through)
        if log_mode == 'html':
            paths = [item for item in paths if item[0].suffix.lower() in ('.html','.htm')]
            if not paths: raise ValueError('Center 的 logs 目录中没有 HTML 文件。')
        size = sum(item[1] for item in paths)
        logs_bytes += size;logs_count += len(paths)
        groups.append(dict(name=('日志 '+str(day)+' 至 '+str(through)+' / ' if through else '当日日志 '+str(day)+' / ' if day else '日志 / ') + COMPONENTS[key][0], bytes=size))
    size = review.get('bytes',0) + logs_bytes
    return dict(source_bytes=size, file_count=review.get('files',0)+logs_count,
                solution_bytes=review.get('bytes',0),log_bytes=logs_bytes,
                fresh_html_pending=fresh, size_by_group=sorted(groups,key=lambda row:row['bytes'],reverse=True),
                largest_files=sorted(review.get('selected_files',[]),key=lambda row:row['bytes'],reverse=True)[:10],
                report=review, failure_reason=failure_summary(review))


def await_export_decision(config, estimate, cancel_file=None):
    decision_file = config.get('decision_file')
    if not decision_file: return
    path = Path(decision_file)
    if path.exists(): raise ValueError('本次预览确认记录已存在，请重新开始。')
    preview_id = uuid.uuid4().hex
    emit('preview','检查与大小预估完成，等待你决定是否生成。',preview=estimate,preview_id=preview_id)
    while True:
        check_cancel(cancel_file)
        if path.exists():
            decision = json.loads(path.read_text(encoding='utf-8-sig'))
            if decision.get('preview_id') != preview_id: raise ValueError('预览确认记录与本次检查不匹配，请重新开始。')
            if decision.get('generate') is not True: raise InterruptedError('已返回修改；未生成导出包。')
            config['allow_missing_dependencies'] = decision.get('allow_missing_dependencies') is True
            config['force_export'] = decision.get('force_export') is True
            review = estimate['report']
            if not config['force_export'] and (review.get('blocking_errors') or review.get('missing_dependencies') and not config['allow_missing_dependencies']):
                raise ValueError('当前检查尚未通过：\n' + estimate['failure_reason'])
            return
        time.sleep(.15)


def run(config, cancel_file=None):
    selected, solution, suite, output, folders = validate_config(config)
    export_day=dt.datetime.now().date()
    log_mode = config.get('log_mode', 'all')
    log_from = export_day if log_mode == 'today' else None
    log_through = None
    if log_mode == 'range':
        try:
            log_from = dt.date.fromisoformat(config.get('log_from') or '')
            log_through = dt.date.fromisoformat(config.get('log_through') or '')
        except ValueError:
            raise ValueError('请选择有效的日志起止日期。') from None
        if log_through < log_from:
            raise ValueError('日志结束日期不能早于起始日期。')
    exporter = None
    review = {}
    incomplete = False
    if solution:
        emit('phase', '正在检查方案的标签、模型、工件库和脚本依赖…', percent=3)
        with contextlib.redirect_stdout(io.StringIO()):
            exporter = make_exporter(solution, config.get('solution_profile','full'), selected_projects=config.get('selected_projects'),data_selection=config.get('data_selection'),overrides=config.get('dependency_overrides'),tolerate_manifest_error=True).plan()
        review = exporter.report()
        if not config.get('decision_file'):
            emit('dependencies','依赖检查已完成。',report=review)
    estimate = estimate_bundle(exporter, folders, log_mode, cancel_file,log_from,log_through,report=review)
    await_export_decision(config, estimate, cancel_file)
    if exporter:
        if review.get('problems'):
            output.mkdir(parents=True, exist_ok=True)
            if not config.get('force_export',False) and (not config.get('allow_missing_dependencies',False) or review['blocking_errors']):
                from export_notes import write_notes
                report=write_notes(output,review)
                raise ValueError('方案依赖检查未通过：\n' + failure_summary(review) + '\n检查说明：' + str(report))
            incomplete = True
            emit('phase','已选择直接导出：结果标记为未通过检查，并附上原因。',percent=6)
    check_cancel(cancel_file)
    old_html = cleanup_baseline(folders,log_from,log_through) if config.get('cleanup_html', False) else []
    native = wait_native({k: p for k, p in folders.items() if k in ('viz', 'vision')}, cancel_file,
                         timeout=float(config.get('wait_seconds', 900))) if log_mode == 'html' and any(k in ('viz', 'vision') for k in selected) else {}
    check_cancel(cancel_file)
    stamp = dt.datetime.now().strftime('%Y%m%d_%H%M%S') + '_' + uuid.uuid4().hex[:6]
    label = '方案与日志' if solution and selected else ('便携方案' if solution else '日志')
    if solution:label += {'runtime_no_data':'_运行包无回放','basic':'_基础精简','virtual':'_指定工程_虚拟数据'}.get(config.get('solution_profile','full'),'_完整运行')
    if log_mode=='today':label += '_当日日志'
    if log_mode=='range':label += '_'+str(log_from)+'_至_'+str(log_through)
    if incomplete: label += '_不完整_未通过检查'
    final = output / ('MECH-GZC_' + label + '_' + stamp)
    partial = Path(str(final) + '.partial')
    archive = Path(str(final) + '.zip')
    if partial.exists() or final.exists() or archive.exists():
        raise ValueError('输出名称已存在，请重试。')
    partial.mkdir(parents=True)
    # Logs-only exports contain exactly the selected log content, without generated index pages.
    log_dest = partial / '日志' if solution else partial
    used_names = set()
    def html_target(key, path):
        name = COMPONENTS[key][0] + '_' + Path(path).name
        if name.casefold() in used_names:
            stem, suffix = os.path.splitext(name)
            token = hashlib.sha256(str(path).encode('utf-8')).hexdigest()[:8]
            name = stem + '_' + token + suffix
            count = 1
            while name.casefold() in used_names:
                name = stem + '_' + token + '_' + str(count) + suffix
                count += 1
        used_names.add(name.casefold())
        return log_dest / name
    copied_files = []
    for key, item in native.items():
        target = html_target(key, item['path'])
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(item['data'])
        copied_files.append(dict(component=key, bundle_path=target.relative_to(partial).as_posix(), sha256=item['sha256']))
    if log_mode in ('all','today','range'):
        snapshots = {key: enumerate_logs(folder,log_from,log_through) for key, folder in folders.items()}
    else:
        snapshots = {}
        if 'center' in folders:
            paths, _ = enumerate_logs(folders['center'])
            paths = [item for item in paths if item[0].suffix.lower() in ('.html', '.htm')]
            if not paths:
                raise ValueError('Center 的 logs 目录中没有 HTML 文件。')
            snapshots['center'] = (paths, [])
    total = sum(size for paths, _ in snapshots.values() for _, size, _ in paths)
    done = 0
    emit('phase', '正在收集所选日志…', percent=15, bytes=total)
    for key, (paths, directories) in snapshots.items():
        root = folders[key]
        dest = log_dest / COMPONENTS[key][0] if log_mode in ('all','today','range') else log_dest
        dest.mkdir(parents=True, exist_ok=True)
        # os.walk uses extended Windows paths; normalize to one representation before relative_to.
        normalized_root = Path(io_path(root))
        for path in directories:
            (dest / path.relative_to(normalized_root)).mkdir(parents=True, exist_ok=True)
        for path, size, mtime_ns in paths:
            check_cancel(cancel_file)
            target = dest / path.relative_to(normalized_root) if log_mode in ('all','today','range') else html_target(key, path)
            info = copy_snapshot(path, target, size, mtime_ns, cancel_file)
            info.update(component=key, source=str(path), bundle_path=target.relative_to(partial).as_posix())
            copied_files.append(info)
            done += info['bytes']
            emit('progress', '正在复制 ' + COMPONENTS[key][0] + ' / ' + path.name,
                 percent=15 + min(30, int(30 * done / max(total, 1))))
    if exporter:
        emit('phase', '正在复制方案和实际依赖，模型较大时请稍候…', percent=48)
        with contextlib.redirect_stdout(io.StringIO()):
            exporter.export(partial / '便携方案', make_zip=False, allow_missing=bool(config.get('allow_missing_dependencies',False)),force_export=bool(config.get('force_export',False)),include_report=False,checked_report=review)
        check_cancel(cancel_file)
    from export_notes import write_notes
    write_notes(partial,review,dict(components=selected,log_mode=log_mode,
        log_day=str(export_day),log_from=log_from,log_through=log_through,log_file_count=len(copied_files)))
    emit('phase', '正在打包 ZIP 并校验完整性…', percent=60)
    zip_partial = Path(str(archive) + '.partial')
    all_files, all_dirs = enumerate_logs(partial)
    byte_total = sum(size for _, size, _ in all_files)
    zipped = 0
    with zipfile.ZipFile(io_path(zip_partial), 'x', compression=zipfile.ZIP_DEFLATED,
                         compresslevel=1, allowZip64=True, strict_timestamps=False) as z:
        norm_partial = Path(io_path(partial))
        for path in all_dirs:
            z.writestr(final.name + '/' + path.relative_to(norm_partial).as_posix() + '/', b'')
        for path, size, _ in all_files:
            check_cancel(cancel_file)
            info = zipfile.ZipInfo.from_file(io_path(path), final.name + '/' + path.relative_to(norm_partial).as_posix(), strict_timestamps=False)
            info.compress_type = zipfile.ZIP_STORED if path.suffix.lower() in MODELS else zipfile.ZIP_DEFLATED
            # ZipFile.open with a ZipInfo does not inherit the archive's compression level.
            if info.compress_type == zipfile.ZIP_DEFLATED:
                if hasattr(info, 'compress_level'):
                    info.compress_level = 1
                else:
                    info._compresslevel = 1
            with open(io_path(path), 'rb') as src, z.open(info, 'w', force_zip64=True) as dest:
                while True:
                    check_cancel(cancel_file)
                    block = src.read(1024 * 1024)
                    if not block:
                        break
                    dest.write(block)
            zipped += size
            emit('progress', '正在压缩 ' + path.name, percent=60 + int(25 * zipped / max(byte_total, 1)))
    # Read every entry to check CRC, with cancellation supported even for large model files.
    with zipfile.ZipFile(io_path(zip_partial)) as z:
        entries = z.infolist()
        for n, item in enumerate(entries):
            with z.open(item) as f:
                while f.read(1024 * 1024):
                    check_cancel(cancel_file)
            if n % 100 == 0 or n == len(entries)-1:
                emit('progress', '正在校验压缩包…', percent=85 + int(14 * (n+1) / max(len(entries), 1)))
    check_cancel(cancel_file)
    publish_move(partial, final)
    publish_move(zip_partial, archive)
    cleanup = cleanup_old_html(old_html) if config.get('cleanup_html', False) else None
    emit('done', '导出完成，ZIP 已通过完整性校验。', percent=100, folder=str(final), zip=str(archive), log_mode=log_mode,log_day=str(export_day) if log_mode=='today' else None,
         components=selected, files=len(copied_files), cleanup=cleanup,incomplete=incomplete,solution_profile=config.get('solution_profile','full'),
         data_bytes=review.get('data_bytes',0),data_file_count=review.get('data_file_count',0),data_excluded_ref_count=len(review.get('data_excluded_references',[])),
         missing_count=len(review['missing_dependencies']) if incomplete else 0,
         problem_count=len(review.get('problems',[])) if incomplete else 0,force_export=bool(config.get('force_export',False)))
    return final, archive


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--config', required=True)
    parser.add_argument('--cancel')
    parser.add_argument('--inspect', action='store_true')
    args = parser.parse_args()
    config = json.loads(Path(args.config).read_text(encoding='utf-8-sig'))
    try:
        if args.inspect:
            with contextlib.redirect_stdout(io.StringIO()):
                exporter=make_exporter(config['solution'],config.get('solution_profile','full'),selected_projects=config.get('selected_projects'),data_selection=config.get('data_selection'),overrides=config.get('dependency_overrides')).plan()
            emit('dependencies','依赖检查完成；未生成导出包、未修改原工程。',report=exporter.report())
            emit('inspection_done','依赖检查完成。')
            return 0
        run(config, args.cancel)
        return 0
    except InterruptedError as e:
        emit('cancelled', str(e))
        return 3
    except Exception as e:
        emit('error', str(e))
        return 1


if __name__ == '__main__':
    if hasattr(sys.stdout, 'reconfigure'):
        sys.stdout.reconfigure(encoding='utf-8', errors='replace')
    sys.exit(main())
