"""Run the strict pressure holdout and conditional motion replay in a fresh workspace."""

from __future__ import annotations

import argparse
import json
import os
import shlex
import shutil
import subprocess
import time
from pathlib import Path
from typing import Any

from motorsports_data_notebook.telemetry_evaluation import digest
from motorsports_data_notebook.tire_etl.telemetry import MODE_ENV, TelemetryReader

REPO = Path(__file__).resolve().parents[1]
EVALUATOR = REPO / "src/motorsports_data_notebook/telemetry_evaluate.py"
UV = ["uv", "run", "--extra", "tire-model", "--extra", "tire-etl", "python"]


def copy_ground(source: Path, output: Path) -> dict[str, str]:
    """The strict gate reads tiles offline. Never reuse experimental caches."""
    if output.exists():
        raise ValueError(f"output must be a new directory: {output}")
    if not source.is_dir() or output.is_relative_to(source):
        raise ValueError("provide a GSI cache outside the new output directory")
    output.mkdir(parents=True)
    ground = output / "workspace" / "gsi"
    shutil.copytree(source, ground)
    return {
        p.relative_to(ground).as_posix(): digest(p)
        for p in sorted(ground.rglob("*"))
        if p.is_file()
    }


def consumer_env(mode: str) -> dict[str, str]:
    if mode not in ("legacy", "refined"):
        raise ValueError(f"unsupported workflow mode: {mode}")
    env = os.environ.copy()
    requested = env.get(MODE_ENV)
    if requested and requested != "refined":
        raise ValueError(f"{MODE_ENV}={requested!r} is no longer supported; unset {MODE_ENV}")
    # uv must select the requested checkout's own environment and imports.
    for name in ("VIRTUAL_ENV", "UV_PROJECT_ENVIRONMENT", "PYTHONPATH", MODE_ENV):
        env.pop(name, None)
    if mode == "refined":
        env[MODE_ENV] = "refined"
    return env


def select_input(args, revision: str, env: dict[str, str]) -> str:
    """Verify the physical release, or the native pinned pre-reader checkout."""
    if args.release_id.startswith("legacy-"):
        prefix = args.release_id.removeprefix("legacy-")
        if (
            args.mode != "legacy"
            or not prefix
            or not revision.startswith(prefix)
            or args.dataset != (args.checkout / "data/tire_dataset").resolve()
        ):
            raise ValueError(
                "legacy release ID must pin the native pre-reader checkout and dataset"
            )
        modified = subprocess.check_output(
            ["sl", "status", "-mard", "data/tire_dataset"], cwd=args.checkout, text=True
        )
        if modified.strip():
            raise ValueError("the native baseline dataset has local changes")
    else:
        if args.dataset.name != "dataset" or not (args.dataset.parent / "manifest.json").is_file():
            raise ValueError("select the dataset directory inside a pinned release")
        reader = TelemetryReader(args.dataset)
        if reader.release_id != args.release_id:
            raise ValueError(f"expected release {args.release_id}, selected {reader.release_id}")

    if args.mode == "legacy":
        # Probe inside the old environment before doing the expensive holdout.
        code = (
            "from importlib.util import find_spec\n"
            "assert find_spec('motorsports_data_notebook.tire_etl.telemetry') is None, "
            "'legacy mode requires a pre-reader checkout'\n"
            "from motorsports_data_notebook.tire_etl import EXTRACTOR_VERSION\n"
            "print(EXTRACTOR_VERSION)"
        )
        version = subprocess.check_output(
            UV + ["-c", code], cwd=args.checkout, env=env, text=True
        ).strip()
        return f"legacy-{version}"
    return reader.calibration_id


def capture_command(args, revision: str, calibration: str, kind: str) -> list[str]:
    # Running the later file directly lets Python import the actual consumers
    # from the old checkout via its own uv environment.
    return UV + [
        str(EVALUATOR),
        f"capture-{kind}",
        "--dataset",
        str(args.dataset),
        "--output",
        str(args.output / kind),
        "--release-id",
        args.release_id,
        "--calibration-id",
        calibration,
        "--model-revision",
        revision,
        "--selection-version",
        f"m0-{kind}-v1",
        "--reader-mode",
        args.mode,
    ]


def run(args) -> int:
    for path in (args.dataset, args.checkout / "data", args.gsi_dir, args.before):
        if path is not None and args.output.is_relative_to(path):
            raise ValueError(f"output would change an input directory: {path}")
    if args.output.exists():
        raise ValueError(f"output must be a new directory: {args.output}")
    if args.before is not None:
        for kind in ("pressure", "motion"):
            if not (args.before / kind / "run.json").is_file():
                raise ValueError(f"missing preceding {kind} bundle in {args.before}")
    env = consumer_env(args.mode)
    revision = subprocess.check_output(
        ["sl", "log", "-r", ".", "-T", "{node}"], cwd=args.checkout, text=True
    ).strip()
    calibration = select_input(args, revision, env)
    ground_inputs = copy_ground(args.gsi_dir, args.output)
    workspace = args.output / "workspace"
    cache = workspace / "cache"
    tracks = args.checkout / "data/lapsim/tracks"
    cars = args.checkout / "data/lapsim/cars"
    manifest_path = args.output / "workflow.json"
    manifest: dict[str, Any] = {
        "release_id": args.release_id,
        "calibration_id": calibration,
        "reader_mode": args.mode,
        "model_revision": revision,
        "dataset": str(args.dataset),
        "gsi_source": str(args.gsi_dir),
        "gsi_sha256": ground_inputs,
        "commands": [],
    }

    def save() -> None:
        manifest_path.write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n")

    def execute(name: str, command: list[str], cwd: Path, *, check: bool = True) -> dict:
        record: dict[str, Any] = {"command": command, "cwd": str(cwd), "log": f"{name}.log"}
        manifest["commands"].append(record)
        save()
        print(f"{name}: {shlex.join(command)}", flush=True)
        started = time.monotonic()
        with (args.output / record["log"]).open("w") as stream:
            completed = subprocess.run(
                command, cwd=cwd, env=env, stdout=stream, stderr=subprocess.STDOUT
            )
        record.update(runtime_s=time.monotonic() - started, returncode=completed.returncode)
        save()
        if check and completed.returncode:
            raise RuntimeError(f"{name} failed; see {args.output / record['log']}")
        return record

    holdout = execute(
        "holdout",
        UV
        + [
            "-m",
            "motorsports_data_notebook.tire_model.lapsim.cli",
            "--dataset-root",
            str(args.dataset),
            "--workspace",
            str(workspace),
            "--tracks-dir",
            str(tracks),
            "check-pressure-holdout",
            "--workers",
            str(args.workers),
            "--n-folds",
            str(args.n_folds),
            *(["--draws", str(args.draws)] if args.draws > 1 else []),
        ],
        args.checkout,
    )
    rows = list((cache / "pressure_rows").glob("holdout_rows*.parquet"))
    if len(rows) != 1:
        raise ValueError("strict gate did not produce exactly one set of holdout rows")
    notes = rows[0].with_name(rows[0].name.replace("holdout_rows", "holdout_sessions", 1))
    pressure = capture_command(args, revision, calibration, "pressure") + [
        "--rows",
        str(rows[0]),
        "--sessions",
        str(notes),
        "--gsi-dir",
        str(workspace / "gsi"),
        "--runtime-s",
        str(holdout["runtime_s"]),
        "--command-record",
        shlex.join(holdout["command"]),
    ]
    execute("capture-pressure", pressure, args.checkout)
    motion = capture_command(args, revision, calibration, "motion") + [
        "--cache-dir",
        str(cache),
        "--tracks-dir",
        str(tracks),
        "--cars-dir",
        str(cars),
    ]
    execute("capture-motion", motion + ["--command-record", shlex.join(motion)], args.checkout)

    results = []
    if args.before is not None:
        for kind in ("pressure", "motion"):
            compare = UV + [
                str(EVALUATOR),
                "compare",
                "--before",
                str(args.before / kind),
                "--after",
                str(args.output / kind),
                "--output",
                str(args.output / f"{kind}_comparison"),
            ]
            results.append(execute(f"compare-{kind}", compare, REPO, check=False)["returncode"])
    return int(any(results))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    for flag in ("dataset", "gsi-dir", "output"):
        parser.add_argument(f"--{flag}", type=Path, required=True)
    parser.add_argument("--release-id", required=True)
    parser.add_argument("--mode", choices=("legacy", "refined"), required=True)
    parser.add_argument("--checkout", type=Path, default=REPO)
    parser.add_argument("--before", type=Path)
    parser.add_argument("--workers", type=int, default=12)
    parser.add_argument("--n-folds", type=int, default=20)
    parser.add_argument(
        "--draws", type=int, default=1, help="Number of paired fold draws from seed 0"
    )
    args = parser.parse_args()
    if args.draws < 1:
        parser.error("--draws must be positive")
    for name in ("dataset", "gsi_dir", "output", "checkout", "before"):
        if getattr(args, name) is not None:
            setattr(args, name, getattr(args, name).resolve())
    try:
        return run(args)
    except (ValueError, RuntimeError, subprocess.CalledProcessError) as exc:
        parser.exit(1, f"{exc}\n")


if __name__ == "__main__":
    raise SystemExit(main())
