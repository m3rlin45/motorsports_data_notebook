import json
from types import SimpleNamespace

import pytest

from scripts import m0_consumers as workflow
from motorsports_data_notebook.telemetry_evaluation import digest


def test_legacy_run_uses_old_checkout_and_fresh_caches(tmp_path, monkeypatch):
    checkout = tmp_path / "baseline"
    dataset = checkout / "data/tire_dataset"
    dataset.mkdir(parents=True)
    gsi = tmp_path / "gsi"
    gsi.mkdir()
    (gsi / "tile").write_bytes(b"original elevation")
    output = tmp_path / "run"
    args = SimpleNamespace(
        dataset=dataset,
        checkout=checkout,
        output=output,
        gsi_dir=gsi,
        release_id="legacy-9d3b143",
        mode="legacy",
        before=None,
        n_folds=1,
        draws=2,
        workers=2,
    )
    monkeypatch.setenv("M0_TELEMETRY_MODE", "refined")
    monkeypatch.setenv("PYTHONPATH", "/a/different/checkout")

    def check_output(command, cwd, **kwargs):
        assert cwd == checkout
        if command[:2] == ["sl", "log"]:
            return "9d3b143abcd"
        if command[:2] == ["sl", "status"]:
            return ""
        assert command[: len(workflow.UV)] == workflow.UV
        assert "find_spec" in command[-1]
        return "0.24.0"

    def subprocess_run(command, cwd, env, **kwargs):
        assert cwd == checkout
        assert "M0_TELEMETRY_MODE" not in env and "PYTHONPATH" not in env
        if "check-pressure-holdout" in command:
            assert command[command.index("--draws") + 1] == "2"
            assert command[command.index("--workspace") + 1] == str(output / "workspace")
            copies = output / "workspace" / "gsi"
            assert (copies / "tile").read_bytes() == (gsi / "tile").read_bytes()
            pressure = output / "workspace/cache/pressure_rows"
            pressure.mkdir(parents=True)
            for name in ("holdout_rows", "holdout_sessions"):
                (pressure / f"{name}__tag.parquet").touch()
        else:
            assert str(workflow.EVALUATOR) in command
            assert command[command.index("--release-id") + 1] == "legacy-9d3b143"
            assert command[command.index("--calibration-id") + 1] == "legacy-0.24.0"
            if "capture-pressure" in command:
                assert command[command.index("--rows") + 1].endswith("holdout_rows__tag.parquet")
                assert command[command.index("--sessions") + 1].endswith(
                    "holdout_sessions__tag.parquet"
                )
        return SimpleNamespace(returncode=0)

    monkeypatch.setattr(workflow.subprocess, "check_output", check_output)
    monkeypatch.setattr(workflow.subprocess, "run", subprocess_run)
    assert workflow.run(args) == 0
    manifest = json.loads((output / "workflow.json").read_text())
    assert manifest["model_revision"] == "9d3b143abcd"
    assert manifest["gsi_sha256"] == {"tile": digest(gsi / "tile")}
    assert len(manifest["commands"]) == 3
    assert all(command["returncode"] == 0 for command in manifest["commands"])
    with pytest.raises(ValueError, match="new directory"):
        workflow.run(args)


def test_legacy_release_must_match_native_checkout(tmp_path):
    args = SimpleNamespace(
        dataset=tmp_path / "other_dataset",
        checkout=tmp_path,
        release_id="legacy-9d3b143",
        mode="legacy",
    )
    with pytest.raises(ValueError, match="native pre-reader checkout"):
        workflow.select_input(args, "9d3b143abcd", {})


def test_workflow_refuses_a_different_verified_release(tmp_path, monkeypatch):
    dataset = tmp_path / "release" / "dataset"
    dataset.mkdir(parents=True)
    (dataset.parent / "manifest.json").touch()
    args = SimpleNamespace(dataset=dataset, release_id="requested", mode="refined")

    def reader(path):
        assert path == dataset
        return SimpleNamespace(release_id="actual", calibration_id="calibration")

    monkeypatch.setattr(workflow, "TelemetryReader", reader)
    with pytest.raises(ValueError, match="expected release requested, selected actual"):
        workflow.select_input(args, "revision", {})


@pytest.mark.parametrize("mode", ["legacy", "refined"])
def test_workflow_refuses_inherited_retired_reader_mode(monkeypatch, mode):
    monkeypatch.setenv("M0_TELEMETRY_MODE", "compatibility")
    with pytest.raises(ValueError, match="M0_TELEMETRY_MODE"):
        workflow.consumer_env(mode)


def test_workflow_rejects_retired_mode_even_without_environment(monkeypatch):
    monkeypatch.delenv("M0_TELEMETRY_MODE", raising=False)
    with pytest.raises(ValueError, match="unsupported workflow mode"):
        workflow.consumer_env("compatibility")
    assert workflow.consumer_env("refined")["M0_TELEMETRY_MODE"] == "refined"
