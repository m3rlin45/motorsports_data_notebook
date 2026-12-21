#!/usr/bin/env python3
"""Execute all template notebooks to populate their outputs."""

import sys
from concurrent.futures import ProcessPoolExecutor, as_completed
from pathlib import Path

import nbformat
from nbconvert.preprocessors import ClearOutputPreprocessor, ExecutePreprocessor

EXECUTION_TIMEOUT = 300
KERNEL_NAME = "python3"


def execute_notebook(notebook_path: Path) -> tuple[Path, str | None]:
    """Clear outputs and execute a notebook in-place."""
    print(f"Executing: {notebook_path.name}", flush=True)

    try:
        with open(notebook_path, "r", encoding="utf-8") as f:
            nb = nbformat.read(f, as_version=4)

        clear_preprocessor = ClearOutputPreprocessor()
        nb, _ = clear_preprocessor.preprocess(nb, {})

        execute_preprocessor = ExecutePreprocessor(
            timeout=EXECUTION_TIMEOUT,
            kernel_name=KERNEL_NAME,
        )

        # Execute with cwd set to the notebook's directory (for data file access)
        nb, _ = execute_preprocessor.preprocess(
            nb, {"metadata": {"path": str(notebook_path.parent)}}
        )

        with open(notebook_path, "w", encoding="utf-8") as f:
            nbformat.write(nb, f)

        print(f"  ✓ Completed: {notebook_path.name}", flush=True)
        return (notebook_path, None)
    except Exception as e:
        print(f"  ✗ Failed: {notebook_path.name}", flush=True)
        return (notebook_path, str(e))


def main() -> int:
    """Execute all template notebooks in parallel."""
    template_dir = Path.cwd()

    # Find all notebooks (in en/ and ja/ subdirectories)
    notebooks = sorted(template_dir.glob("**/*.ipynb"))

    if not notebooks:
        print(f"No notebooks found in {template_dir}")
        return 1

    print(f"Found {len(notebooks)} notebook(s) to execute in parallel:")
    for nb in notebooks:
        print(f"  - {nb.name}")
    print(flush=True)

    failures: list[tuple[Path, str]] = []

    with ProcessPoolExecutor() as executor:
        futures = {executor.submit(execute_notebook, nb): nb for nb in notebooks}

        for future in as_completed(futures):
            notebook_path, error = future.result()
            if error is not None:
                failures.append((notebook_path, error))

    if failures:
        print(f"\n✗ {len(failures)} notebook(s) failed:")
        for notebook_path, error in failures:
            print(f"  - {notebook_path.name}: {error}")
        return 1

    print(f"\n✓ Successfully executed all {len(notebooks)} notebook(s)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
