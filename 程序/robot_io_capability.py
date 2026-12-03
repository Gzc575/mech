"""Read installed driver source as data; never import/start a robot driver."""
import ast
import hashlib
from pathlib import Path


def _writes(tree, name):
    return any(isinstance(n, ast.Attribute) and n.attr == name
               and isinstance(n.ctx, ast.Store) for n in ast.walk(tree))


def output_readback(suite, service):
    info = service.get('other_info') or {}
    identity = str(info.get('robot_type') or info.get('vendor') or service.get('name') or '').upper()
    if not identity.startswith('YASKAWA'):
        return None
    root = Path(suite) / 'Communication Component/Robot_Server/src/robot'
    try:
        paths = [root/'yaskawa/yaskawa_monitor.py', root/'yaskawa/yaskawa_robot.py', root/'mech_monitor.py']
        contents = [p.read_bytes() for p in paths]
        monitor, driver, base = [ast.parse(b.decode('utf-8-sig')) for b in contents]
        status = next(n for n in monitor.body if isinstance(n, ast.ClassDef) and n.name == 'YaskawaStatus')
        robot = next(n for n in driver.body if isinstance(n, ast.ClassDef) and n.name == 'YaskawaRobot')
        # Only reject the exact, proven default-only chain. Do not infer an
        # unsupported capability from a zero value, a name alone or missing files.
        if _writes(status, 'go') or any(isinstance(n, (ast.FunctionDef, ast.AsyncFunctionDef))
                and n.name in ('get_digital_out', 'get_do') for n in robot.body):
            return None
        cls = next(n for n in base.body if isinstance(n, ast.ClassDef) and n.name == 'MechStatus')
        defaults = [n for n in ast.walk(cls) if isinstance(n, ast.Assign)
                    and any(isinstance(t, ast.Attribute) and t.attr == 'go' for t in n.targets)]
        methods = [n for n in ast.walk(base) if isinstance(n, ast.FunctionDef) and n.name == 'get_do']
        returns = [n for m in methods for n in ast.walk(m) if isinstance(n, ast.Return)]
        if not defaults or not all(isinstance(n.value, ast.Constant) and n.value.value == 0 for n in defaults):
            return None
        if not returns or not all(isinstance(n.value, ast.Attribute) and n.value.attr == 'go' for n in returns):
            return None
        return dict(supported=False, reason='当前安川原生监视报文未提供 DO 读回；原服务返回的是默认 0，并非设备实值。',
                    evidence=[dict(path=str(p), sha256=hashlib.sha256(b).hexdigest()) for p,b in zip(paths, contents)])
    except (OSError, ValueError, SyntaxError, StopIteration, UnicodeError):
        return None
