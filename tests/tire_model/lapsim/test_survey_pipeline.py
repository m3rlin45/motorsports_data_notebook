from dataclasses import replace
from types import SimpleNamespace

import pytest

from motorsports_data_notebook.tire_model.lapsim import cli
from motorsports_data_notebook.tire_model.lapsim import survey_map as smap
from motorsports_data_notebook.tire_model.lapsim import survey_map3d as smap3d
from motorsports_data_notebook.tire_model.lapsim import survey_pipeline as pipeline
from motorsports_data_notebook.tire_model.lapsim.gates import GateItem, GateReport


@pytest.mark.parametrize("layout", sorted(smap.CIRCUITS))
def test_offline_map_build_matches_committed_assets(layout, tmp_path):
    report = pipeline.run_survey_build(
        layout, tmp_path, tracks_dir=cli.default_tracks(), fetch=False
    )
    assert report.passed
    assert any(item.name.startswith("2D: ") for item in report.items)
    assert any(item.name.startswith("3D: ") for item in report.items)
    output = tmp_path / "survey-build" / layout
    assert (output / f"{layout}.json").read_bytes() == smap.default_asset_path(layout).read_bytes()
    assert (output / "3d" / f"{layout}.json").read_bytes() == smap3d.default_asset_path(
        layout
    ).read_bytes()
    assert not (output / f"{layout}.csv").exists()
    assert not (output / "3d" / f"{layout}_terrain.npz").exists()


@pytest.mark.parametrize("layout", sorted(smap.CIRCUITS))
def test_source_build_uses_new_pair_and_propagates_options(layout, tmp_path, monkeypatch):
    circ = smap.circuit(layout)
    output = tmp_path / "result"
    workspace = tmp_path / "cache"
    tracks = tmp_path / "b2"
    table = output / circ.table
    pit_table = smap.pit_path(table)
    root = workspace / smap3d.terrain_cache(layout)
    calls = []
    # A previous build must not leak its road or pit into the maps.
    output.mkdir()
    table.write_text("old road")
    pit_table.write_text("old pit")

    def write(survey, path):
        path.write_text(survey)
        return path

    if isinstance(circ.source, smap.CombinedSource):

        def source_build(ws, *, table_path, fetch, figures, **kwargs):
            assert ws == workspace and table_path == table
            assert not fetch and not figures
            assert kwargs == ({"tracks_dir": tracks} if layout == "fuji_gp" else {})
            calls.append("combined")
            write("new road", table_path)
            write("new pit", smap.pit_path(table_path))
            return GateReport(
                "SV", "source", [GateItem("accepted", False, "measurement", known_miss=True)]
            )

        source = replace(circ.source, build=source_build)
        expected_calls = ["combined"]
    else:

        def road_build(*args, fetch):
            expected = (
                (root,) if layout in ("autopolis", "sugo") else (root, tracks / f"{layout}.json")
            )
            assert args == expected and not fetch
            calls.append("road")
            return "new road", None

        def pit_build(track, cache, *, fetch):
            assert track == table and track.read_text() == "new road"
            assert cache == root and not fetch
            calls.append("pit")
            return SimpleNamespace(meta={"joins": [], "mouth_dz": []}), None

        source = replace(
            circ.source,
            build_track=road_build,
            write_track=write,
            build_pit=pit_build,
            write_pit=lambda survey, path: write("new pit", path),
        )
        expected_calls = ["road", "pit"]

    def map2(track, path, layout_arg):
        assert track == table and path == output / f"{layout}.json" and layout_arg == layout
        assert track.read_text() == "new road" and pit_table.read_text() == "new pit"
        calls.append("2D")
        return GateReport("SM", "map", [GateItem("simplification", True, "ok")])

    def map3(track, path, *, terrain, raster_root, terrain_out, layout, fetch):
        assert track == table and path == output / "3d" / f"{layout}.json"
        assert track.read_text() == "new road" and pit_table.read_text() == "new pit"
        assert terrain and not fetch and raster_root == root
        assert terrain_out == output / "3d" / f"{layout}_terrain.npz"
        calls.append("3D")
        return GateReport("SM3", "3D", [GateItem("terrain coverage", False, "gap")])

    monkeypatch.setitem(smap.CIRCUITS, layout, replace(circ, source=source))
    monkeypatch.setattr(smap, "run_survey_map", map2)
    monkeypatch.setattr(smap3d, "run_survey_map3d", map3)
    report = pipeline.run_survey_build(
        layout,
        workspace,
        tracks_dir=tracks,
        out_dir=output,
        from_source=True,
        terrain=True,
        fetch=False,
    )
    assert calls == [*expected_calls, "2D", "3D"]
    assert not report.passed
    assert report.items[-1].name == "3D: terrain coverage"
    if isinstance(source, smap.CombinedSource):
        assert report.items[0].name == "Source: accepted" and report.items[0].known_miss


def test_cli_build_writes_combined_report(tmp_path):
    assert cli.main(["--workspace", str(tmp_path), "survey-build", "sugo", "--offline"]) == 0
    report = tmp_path / "reports" / "SB_survey_build_sugo.md"
    assert "2D: simplification" in report.read_text()
    assert "3D: pit lane stations" in report.read_text()


@pytest.mark.parametrize("command", ["survey-map", "survey-map-3d", "survey-build"])
def test_all_survey_commands_validate_layout_from_registry(command, capsys):
    with pytest.raises(SystemExit) as exc:
        cli.main([command, "missing"])
    assert exc.value.code == 2
    error = capsys.readouterr().err
    assert "unknown surveyed circuit" in error
    assert all(layout in error for layout in smap.CIRCUITS)
