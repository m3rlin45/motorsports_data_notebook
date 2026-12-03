# -*- mode: python ; coding: utf-8 -*-
"""PyInstaller spec file for Inferno Analyzer."""

import sys
from pathlib import Path

sys.setrecursionlimit(5000)

# Get the absolute path to the desktop_app directory
spec_dir = Path(SPECPATH).resolve()
src_dir = spec_dir / "src"
repo_root = spec_dir.parent

# Add src to path for analysis
sys.path.insert(0, str(src_dir))
sys.path.insert(0, str(repo_root / "src"))

# tkinterdnd2 keeps its Tcl 9 libraries in separate "<platform>-tcl9" folders,
# which the PyInstaller hook does not collect.
import tkinterdnd2

tkdnd_dir = Path(tkinterdnd2.__file__).parent / "tkdnd"
tkdnd_tcl9 = [
    (str(d), f"tkinterdnd2/tkdnd/{d.name}")
    for d in tkdnd_dir.glob("*-tcl9")
    if d.name.startswith({"linux": "linux", "win32": "win", "darwin": "osx"}[sys.platform])
]

a = Analysis(
    [str(src_dir / "inferno_analyzer" / "main.py")],
    pathex=[str(src_dir), str(repo_root / "src")],
    binaries=[],
    datas=[
        # Include motorsports_data_notebook package
        (str(repo_root / "src" / "motorsports_data_notebook"), "motorsports_data_notebook"),
        # Include builtin profiles data directory
        (
            str(repo_root / "src" / "motorsports_data_notebook" / "data"),
            "motorsports_data_notebook/data",
        ),
        *tkdnd_tcl9,
    ],
    hiddenimports=[
        # Matplotlib backend
        "matplotlib.backends.backend_tkagg",
        # CustomTkinter
        "customtkinter",
        # tkinterdnd2
        "tkinterdnd2",
        # PIL/Pillow tkinter integration
        "PIL._tkinter_finder",
        # YAML for vehicle profiles
        "yaml",
        # iRacing IBT parser
        "libibt",
    ],
    hookspath=[],
    hooksconfig={},
    runtime_hooks=[],
    excludes=[
        # Exclude unused heavy packages
        "IPython",
        "jupyter",
        "jupyterlab",
        "notebook",
        "ipykernel",
        "ipywidgets",
        "qtpy",
        "PyQt5",
        "PyQt6",
        "pytest",
        "black",
        "mypy",
        "plotly",
        # Build tools (not needed at runtime)
        "Cython",
        "setuptools",
        "pip",
        "pkg_resources",
        "_pyinstaller_hooks_contrib",
        # Unused pyarrow submodules
        "pyarrow.flight",
        "pyarrow.parquet",
        "pyarrow._dataset",
        "pyarrow._acero",
        "pyarrow._substrait",
        "pyarrow._orc",
        "pyarrow._csv",
        "pyarrow._fs",
        "pyarrow._parquet_encryption",
        "pyarrow.dataset",
        "pyarrow.acero",
        "pyarrow.substrait",
    ],
    noarchive=False,
)

pyz = PYZ(a.pure)

exe = EXE(
    pyz,
    a.scripts,
    a.binaries,
    a.datas,
    [],
    name="InfernoAnalyzer",
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=False,
    console=False,  # GUI app, no console
    disable_windowed_traceback=False,
)
