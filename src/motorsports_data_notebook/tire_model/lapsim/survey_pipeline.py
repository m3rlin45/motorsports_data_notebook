"""Build the table pair and map assets of any registered circuit."""

from __future__ import annotations

from dataclasses import replace
from pathlib import Path

from . import survey_map as smap
from . import survey_map3d as smap3d
from .gates import GateReport


def _build_sources(
    circuit: smap.Circuit, workspace: Path, tracks_dir: Path, table: Path, *, fetch: bool
) -> GateReport:
    source = circuit.source
    if isinstance(source, smap.CombinedSource):
        if source.uses_tracks:
            return source.build(
                workspace, tracks_dir=tracks_dir, table_path=table, fetch=fetch, figures=False
            )
        return source.build(workspace, table_path=table, fetch=fetch, figures=False)

    root = workspace / smap3d.terrain_cache(circuit.layout_id)
    if source.seed_from_tracks:
        survey, _ = source.build_track(root, tracks_dir / f"{circuit.layout_id}.json", fetch=fetch)
    else:
        survey, _ = source.build_track(root, fetch=fetch)
    track_path = source.write_track(survey, table)
    pit, _ = source.build_pit(track_path, root, fetch=fetch)
    pit_path = source.write_pit(pit, smap.pit_path(track_path))
    return GateReport(
        gate="SV",
        title=f"{circuit.title} road and pit survey",
        notes=[
            f"Table: {track_path}",
            f"Pit lane table: {pit_path}",
            f"Pit joins: {pit.meta['joins']}",
            f"Pit mouth height differences (m): {pit.meta['mouth_dz']}",
        ],
    )


def _include(report: GateReport, stage: str, component: GateReport) -> None:
    report.items.extend(replace(item, name=f"{stage}: {item.name}") for item in component.items)
    report.notes.extend([f"{stage}: {component.title}", *component.notes])


def run_survey_build(
    layout: str,
    workspace: Path,
    *,
    tracks_dir: Path,
    out_dir: Path | None = None,
    from_source: bool = False,
    terrain: bool = False,
    fetch: bool = True,
) -> GateReport:
    """Rebuild assets from the committed tables or regenerate the pair before reading it.

    All generated outputs go under one directory, in the same 2D/3D layout
    as the packaged assets. The cache location follows the terrain registry.
    Existing gate checks and their accepted misses are included in one report.
    """
    circuit = smap.circuit(layout)
    output = out_dir or workspace / "survey-build" / circuit.layout_id
    report = GateReport(gate="SB", title=f"{circuit.title} survey build", tag=f"_{layout}")
    if from_source:
        output.mkdir(parents=True, exist_ok=True)
        table = output / circuit.table
        _include(
            report, "Source", _build_sources(circuit, workspace, tracks_dir, table, fetch=fetch)
        )
    else:
        table = smap.default_table_path(circuit)
        report.notes.append(f"Survey tables: {table}, {smap.pit_path(table)}")
    if not smap.pit_path(table).is_file():
        raise FileNotFoundError(f"Missing survey pit lane table {smap.pit_path(table)}")
    _include(report, "2D", smap.run_survey_map(table, output / f"{layout}.json", layout))
    _include(
        report,
        "3D",
        smap3d.run_survey_map3d(
            table,
            output / "3d" / f"{layout}.json",
            terrain=terrain,
            raster_root=workspace / smap3d.terrain_cache(layout),
            terrain_out=output / "3d" / f"{layout}_terrain.npz",
            layout=layout,
            fetch=fetch,
        ),
    )
    return report
