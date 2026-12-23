from __future__ import annotations

import importlib.util
from pathlib import Path

import nbformat

_SCRIPT = Path(__file__).resolve().parents[1] / "scripts" / "execute_notebooks.py"
_spec = importlib.util.spec_from_file_location("execute_notebooks", _SCRIPT)
assert _spec is not None and _spec.loader is not None
execute_notebooks = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(execute_notebooks)


def test_kernel_channels_are_unix_sockets_and_leave_no_file(tmp_path: Path) -> None:
    """Over TCP, notebooks run at once fail now and then: two kernels can be given one port."""
    source = "import ipykernel\nprint(ipykernel.get_connection_info(unpack=True)['transport'])"
    notebook = tmp_path / "transport.ipynb"
    nbformat.write(
        nbformat.v4.new_notebook(cells=[nbformat.v4.new_code_cell(source)]), str(notebook)
    )

    _, error = execute_notebooks.execute_notebook(notebook)

    assert error is None
    assert nbformat.read(str(notebook), as_version=4).cells[0].outputs[0].text == "ipc\n"
    assert list(tmp_path.iterdir()) == [notebook]
