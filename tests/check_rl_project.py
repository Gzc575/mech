"""Static round-trip check for a board-generated 2.2.2 archive, not an RL compiler."""
import hashlib
import json
from pathlib import Path
import re
import sys
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'程序'))
from rokae_cabinet import VENDOR_222
from vision_sim_points import load_graph


def check(path, viz):
    graph = load_graph(viz)
    with ZipFile(path) as z:
        assert z.testzip() is None
        assert len(z.namelist()) == len(set(z.namelist()))
        for name, expected in VENDOR_222.items():
            if name != 'Variables_List/var.json':
                assert hashlib.sha256(z.read(name)).hexdigest() == expected
        variables = json.loads(z.read('Variables_List/var.json'))['variables']
        socket = next(v for v in variables if v['name'] == 'mechmind_socket')['value']['[0][0][0]']
        project = json.loads(z.read('GZC/project.json'))
        modules = {Path(n).stem:z.read(n).decode('utf8') for n in z.namelist()
                   if n.endswith('.mod') and not n.endswith('MM_Module.mod')}
    assert project['digest'] == graph['digest']
    assert project['vendor'] == '2.2.2'
    cfg = project['cfg']
    assert socket[0] == ('0.0.0.0' if 'Vision IPv4' in project['unresolved'] else cfg['ip'])
    assert socket[1:3] == [cfg['port'], 'MM_Socket']
    main = modules['main'].splitlines()
    assert main[0] == 'GLOBAL PROC main()'
    assert (main[2].strip() == 'RETURN;') == project['locked'] == bool(project['unresolved'])
    assert f"stepId={graph['entry']};" in modules['Startup']
    code = re.sub('//[^\n]*', '', '\n'.join(modules.values()))
    names = re.findall(r'GLOBAL PROC (\w+)\(', code)
    assert len(names) == len(set(names))
    assert not set(re.findall(r'^\s*(Gzc\w+)\(', code, re.M)).difference(names)
    assert 'GOTO ' not in code and 'MM_Start_Viz' not in code
    steps = {s['id']:s for s in project['steps']}
    assert len(steps) == len(graph['points'])
    for n in graph['points']:
        i = n['step']
        s = steps[i]
        assert s['ports'] == n['ports']
        call = main[s['mainLine']-1].strip().split('(')[0]
        assert call.endswith(str(i)) and call in names
        body = code.split('GLOBAL PROC '+call+'()')[1].split('ENDPROC')[0]
        if n['skipped']:
            continue
        if n['motion'] in ('move','relative_move','visual_move'):
            speed = cfg['speed'].get(str(i), 50)
            move = 'MoveL(' if n['motion_type'] == 1 else 'MoveAbsJ('
            assert body.index('GzcCheckPath();') < body.index(move)
            assert f',v{speed},fine,' in body
        if n['motion'] == 'visual_move':
            assert 'GzcFetch' in body and 'GzcGrab();' in body
        if n['motion'] == 'check_look':
            assert 'GzcFetch' in body and 'readOK' in body
        for ex in cfg['extra']:
            if ex['id'] == i:
                assert f"SetDO({ex['name']},{str(ex['value']).lower()});" in body
        if n.get('outer_reset') or '3' in n['ports']:
            assert project['locked']
    for job in re.findall(r'GLOBAL PROC GzcFetch(\d+)\(', code):
        actual = cfg['job'][job]
        assert f'MM_Start_Vis({actual},0,3,axes);' in code
        assert f'MM_Get_VisData({actual});' in code
        assert f'pending{job}=true;' in code
    print(path, 'PASS', len(main), 'main lines,', len(steps), 'nodes,', len(names), 'procedures')


if __name__ == '__main__':
    check(sys.argv[1], sys.argv[2])
