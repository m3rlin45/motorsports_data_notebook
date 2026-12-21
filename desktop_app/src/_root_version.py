"""Build-time helper: exposes the project version from the root pyproject.toml."""

from __future__ import annotations

import pathlib
import tomllib

_ROOT_PYPROJECT = pathlib.Path(__file__).resolve().parents[2] / "pyproject.toml"
VERSION: str = tomllib.loads(_ROOT_PYPROJECT.read_text())["project"]["version"]
