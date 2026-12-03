"""Load the official Open3D CPU bindings without notebook/ML/UI dependencies.

The desktop viewer is WPF. No changes are made to the vendor binary or to an
installed Open3D package; this private worker only exposes its native modules.
"""
import importlib
import os
import sys
import types
from pathlib import Path


def load():
    root = Path(__file__).resolve().parents[1] / '定位运行环境' / 'packages'
    if not root.exists():
        root = Path(__file__).resolve().parents[1] / 'scene_alignment' / 'deps'
    sys.path.insert(0, str(root))
    package = types.ModuleType('open3d')
    package.__path__ = [str(root / 'open3d')]
    sys.modules['open3d'] = package
    cpu = types.ModuleType('open3d.cpu')
    cpu.__path__ = [str(root / 'open3d' / 'cpu')]
    sys.modules['open3d.cpu'] = cpu
    if os.name == 'nt':
        package._dll_handle = os.add_dll_directory(str(root / 'open3d'))
    native = importlib.import_module('open3d.cpu.pybind')
    for name in ('geometry', 'io', 'utility', 'pipelines', 't', 'core'):
        setattr(package, name, getattr(native, name))
    return package
