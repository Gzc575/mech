"""Locate resources for bundled and standalone Viz installs without guessing versions."""
from pathlib import Path

def viz_directory(suite):
    root=Path(suite)
    if root.is_file():root=root.parent
    for candidate in (root,root/'Mech-Viz'):
        if (candidate/'resource/model_library/cameras').is_dir():return candidate
    raise ValueError('所选 Viz 目录没有相机模型库，请选择实际安装目录。')

def camera_library(suite):return viz_directory(suite)/'resource/model_library/cameras'
