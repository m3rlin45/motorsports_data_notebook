"""CLI of the lap simulation's gates (``just tire-lapsim <command>``).

Reports go to ``workspace/lapsim/reports/`` and the lap index cache to
``workspace/lapsim/cache/`` (neither is committed). The driven lines gate
B2 builds are committed: they are read from and written to
``data/lapsim/driven_lines/`` (owner, 2026-11-24). The tracks of gate B3's folds are caches and
stay in ``workspace/lapsim/tracks/folds/``. ``export-entries`` writes the
committed export of the simulated laps and the car models it is made from
(``data/lapsim/exports/``, ``data/lapsim/cars/``); gate C2's cars stay in
``workspace/lapsim/cars/``.
"""

from __future__ import annotations

import argparse
import logging
import sys
from pathlib import Path
from typing import Any

from ...tire_etl.paths import default_dataset_root, repo_root


def default_workspace() -> Path:
    return repo_root() / "workspace" / "lapsim"


def default_tracks() -> Path:
    """Where the committed tracks are (``data/lapsim/driven_lines``)."""
    return repo_root() / "data" / "lapsim" / "driven_lines"


def _survey_layout(value: str) -> str:
    """Validate against the circuit registry when a survey command is parsed."""
    from .survey_map import CIRCUITS

    if value not in CIRCUITS:
        raise argparse.ArgumentTypeError(
            f"unknown surveyed circuit {value!r}; choose from " + ", ".join(sorted(CIRCUITS))
        )
    return value


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="lapsim", description=__doc__)
    parser.add_argument("--dataset-root", type=Path, default=None)
    parser.add_argument(
        "--workspace",
        type=Path,
        default=None,
        help="Where reports and caches go (default: workspace/lapsim).",
    )
    parser.add_argument(
        "--tracks-dir",
        type=Path,
        default=None,
        help="Where the tracks are read from and saved (default: data/lapsim/driven_lines, "
        "which is committed).",
    )
    sub = parser.add_subparsers(dest="cmd", required=True)
    sub.add_parser(
        "check-geometry",
        help="Gate B1: lap geometry on one clock, the clean laps and the build population.",
    )
    sub.add_parser(
        "check-driven-line",
        help="Gate B2: build every layout's driven line and check it against the inertial sensors, "
        "the operators' drawings and the surveyed limits.",
    )
    sub.add_parser(
        "check-track-holdout",
        help="Gate B3: the ladder of holdouts, day against day up to car against car.",
    )
    sub.add_parser(
        "check-frame",
        help="Gate C0: the session frame record carries a ground-frame lap to the logged heat.",
    )
    sub.add_parser(
        "check-envelope-samples",
        help="Gate C1: the car's sample tables (full throttle, coast, braking zones, apexes).",
    )
    sub.add_parser(
        "maneuver-windows",
        help="The shared table of coast, pull, shift and braking windows "
        "(workspace/lapsim/cache/maneuver_windows.parquet), counted by maneuver, layout and car.",
    )
    sub.add_parser(
        "check-car-fit",
        help="Gate C2: the car model from the sample tables, and through the solver.",
    )
    sub.add_parser("check-replay", help="Write held-out speed errors to docs/tire_model.md.")
    turns = sub.add_parser("check-turns", help="Score steering replay on held-out dates.")
    turns.add_argument("--workers", type=int, default=1)
    turns.add_argument(
        "--experiment",
        choices=["stable", "curve"],
        help="Use fixed fit starts for Inferno 86 only.",
    )
    turns.add_argument(
        "--classes",
        choices=["measured"],
        help="Class turns by the measured steering and yaw rate: slides apart and unfitted, "
        "direction changes only with a yaw reversal. The report and fits get their own names.",
    )
    blind = sub.add_parser(
        "check-blind", help="Day-best laps without a supplied time, and with it."
    )
    blind.add_argument("--workers", type=int, default=1)
    sub.add_parser(
        "check-heat-chain",
        help="Gate D1 on logged laps: production's heat chain on a lap against production's "
        "own per-lap heat, holes, the phase of the bins and the 0.5 s smoothing.",
    )
    sub.add_parser(
        "check-pace-table",
        help="Gate D1, the pace table: every model car at every layout with a track, held to "
        "a direct solve at twenty lap times; the tables go to workspace/lapsim/pace/.",
    )
    sub.add_parser(
        "check-wet",
        help="Gate D2: each wet build lap driven on the dry track, with the wet braking term, "
        "on the wet line and with both, against a logged lap of the same wet day.",
    )
    sub.add_parser(
        "check-car-holdout",
        help="Gate C3: the car on held-out days and layouts, against two planted wrong cars.",
    )
    p_pressure = sub.add_parser(
        "check-pressure",
        help="Gate F: the cold pressure a simulated lap leads to at a track the car has not "
        "run, against paired real days; one refit of the pressure model per fold, kept in "
        "workspace/lapsim/cache/pressure_folds/.",
    )
    p_pressure.add_argument(
        "--yardstick",
        action="store_true",
        help="Stop at the yardstick: the folds, the cells, another day against a day, the "
        "ceiling and what the simulation replaces, with no simulated lap.",
    )
    p_pressure.add_argument(
        "--no-dates",
        action="store_true",
        help="Leave the leave-date-out folds out (ten more fits: the reference level on "
        "cells the fit has seen, and pressure against the TPMS with the cell in the fit).",
    )
    p_holdout = sub.add_parser(
        "check-pressure-holdout",
        help="The standing holdout of the shipped model (MAE over folds of held-out sessions, "
        "hot pressure against the TPMS): each fold's fit with the held-out session's cell "
        "served by the shipping rules from the simulated stack and read through the "
        "calculators' one lookup; a session it does not answer is listed with why.",
    )
    p_holdout.add_argument("--n-folds", type=int, default=20)
    p_holdout.add_argument("--n-per-bucket", type=int, default=2)
    p_holdout.add_argument("--min-bucket-size", type=int, default=10)
    p_holdout.add_argument(
        "--draws",
        nargs="+",
        default=[],
        metavar="COUNT[:PER_BUCKET]",
        help="Score the holdout on several draws of its folds in one run and report its noise "
        "floor (the spread of the MAE over the draws, and two draws of the same scheme set "
        "against each other). COUNT is the seeds 0 to COUNT-1 at --n-per-bucket sessions per "
        "bucket; COUNT:PER_BUCKET the same at PER_BUCKET; several items are run in the order "
        "given (e.g. `--draws 16 6:3`: seeds 0-15 at --n-per-bucket, then seeds 0-5 at 3 per "
        "bucket). Seed 0 is the standing, time-sorted folds; another seed shuffles each bucket "
        "before it is sliced. With more than one draw the rows (with `draw`, `seed` and "
        "`n_per_bucket` beside `fold`) go to holdout_rows__draws__<hash>.parquet, the hash "
        "of the options that tell runs apart (the report says the file). Default: the "
        "standing draw alone, as without the option.",
    )
    p_holdout.add_argument(
        "--held-out-leak",
        nargs="+",
        default=[],
        choices=["tracks", "cars", "compounds", "cleaning"],
        help="For measurement only: put back a leak the strict holdout closes, to measure what "
        "it was worth. These exist for nothing else; the holdout is the run without them. "
        "`tracks`: drive the simulated entry on the old fold track, its nodes the committed one's; "
        "`cars`: make the car with the held-out sessions in its lap verdicts, sample tables "
        "and shift points; `compounds`: give a held-out session without a label the compound "
        "the production EM inferred from its own temperatures; `cleaning`: read the threshold "
        "that masks a tyre losing gas over every session's tyres, the held-out ones among them. "
        "The rows go to files of their own (`__leak-<name>`).",
    )
    p_holdout.add_argument(
        "--split",
        nargs="+",
        default=[],
        metavar="CAR",
        help="An experiment: fit these raw cars as a pooled car of their own, named after "
        "the first (e.g. --split KK-F KK-F-V2), on the same folds.",
    )
    p_holdout.add_argument(
        "--fastest",
        type=float,
        default=0.0,
        metavar="FRACTION",
        help="A holdout by pace in place of the folds: per raw car and track the fastest "
        "fraction of the dry sessions (by the lap time typed in) is held out of every model.",
    )
    p_holdout.add_argument(
        "--by-date",
        action="store_true",
        help="M1's ten holdout folds, assigned by the date hash (seed 0).",
    )
    p_holdout.add_argument(
        "--workers",
        type=int,
        default=None,
        help="Folds scored side by side (default: half the CPUs the process may use; a "
        "fold's fit and the solver use about two each).",
    )
    p_margins = sub.add_parser(
        "pressure-pace-margins",
        help="What `check-pressure-holdout --fastest F` would ask for at several fractions "
        "(how far under the training pace the held-out sessions are); no fit is made.",
    )
    p_margins.add_argument("--fractions", type=float, nargs="+", default=[0.25, 0.5, 0.8, 0.9])
    p_export = sub.add_parser(
        "export-entries",
        help="Write the committed export of the simulated laps the pressure model's simulated "
        "entries are made from (data/lapsim/exports; lapsim/sim_export.py), from every raw car's "
        "fit on all its laps on the committed tracks, and the car models it is made from "
        "(data/lapsim/cars).",
    )
    p_export.add_argument(
        "--out-dir",
        type=Path,
        default=None,
        help="Where the export goes (default: data/lapsim/exports, which is committed); the car "
        "models go beside it, in its sibling cars/.",
    )
    p_survey = sub.add_parser(
        "survey-fuji",
        help="#251: Fuji GP's asphalt edges, centre line, width, cross-slope and elevation from "
        "the VIRTUAL SHIZUOKA 2019 LiDAR (tiles fetched once into workspace/lapsim/vshizuoka/); "
        "writes data/lapsim/survey/fuji_gp.csv and the pit lane's fuji_gp_pit.csv beside it (and "
        "each one's surface residual grid, *_residual.npz), and checks them against the "
        "operator's figures and the B2 line.",
    )
    p_survey.add_argument(
        "--offline", action="store_true", help="Use only what is in workspace/lapsim/vshizuoka/."
    )
    p_survey.add_argument(
        "--no-figures", action="store_true", help="Skip the orthophoto and the figures."
    )
    p_survey.add_argument(
        "--table",
        type=Path,
        default=None,
        help="Where the table goes (default: data/lapsim/survey/fuji_gp.csv, which is committed).",
    )
    p_okayama = sub.add_parser(
        "survey-okayama",
        help="#558: Okayama International Circuit's asphalt edges from the Okayama iBox "
        "orthophoto and its heights from GSI's 1 m elevation tiles (the iBox ground model as the "
        "check; all fetched once into workspace/lapsim/okayama_ibox/); writes "
        "data/lapsim/survey/okayama_gp.csv and checks it against the operator's drawing.",
    )
    p_okayama.add_argument(
        "--offline", action="store_true", help="Use only what is in workspace/lapsim/okayama_ibox/."
    )
    p_okayama.add_argument("--no-figures", action="store_true", help="Skip the figures.")
    p_okayama.add_argument(
        "--table",
        type=Path,
        default=None,
        help="Where the table goes (default: data/lapsim/survey/okayama_gp.csv, which is "
        "committed); the pit lane's, okayama_gp_pit.csv, goes beside it.",
    )
    p_map = sub.add_parser(
        "survey-map",
        help="A surveyed circuit's map outline (edges, paint, kerbs, pit-lane openings, the pit "
        "lane where its table is there) from data/lapsim/survey/LAYOUT.csv and LAYOUT_pit.csv, "
        "written to the package's data/track_outlines/LAYOUT.json (committed).",
    )
    p_map.add_argument(
        "layout",
        nargs="?",
        default="fuji_gp",
        type=_survey_layout,
        metavar="LAYOUT",
        help="The circuit (fuji_gp).",
    )
    p_map.add_argument("--table", type=Path, default=None, help="The survey table to read.")
    p_map.add_argument("--out", type=Path, default=None, help="Where the asset goes.")
    p_map3 = sub.add_parser(
        "survey-map-3d",
        help="A surveyed circuit's 3D track (stations with heights, cross-slope, paint and "
        "kerbs; the pit lane where its table is there) from data/lapsim/survey/LAYOUT.csv and "
        "LAYOUT_pit.csv, written to the package's data/track_outlines/3d/LAYOUT.json "
        "(committed); with --terrain also the terrain from the height model: Fuji's cached "
        "ground model (workspace/lapsim/vshizuoka/), or GSI tiles in the circuit's workspace.",
    )
    p_map3.add_argument(
        "layout",
        nargs="?",
        default="fuji_gp",
        type=_survey_layout,
        metavar="LAYOUT",
        help="The circuit (fuji_gp).",
    )
    p_map3.add_argument("--table", type=Path, default=None, help="The survey table to read.")
    p_map3.add_argument("--out", type=Path, default=None, help="Where the track asset goes.")
    p_map3.add_argument(
        "--terrain", action="store_true", help="Also build the terrain (needs the rasters)."
    )
    p_map3.add_argument(
        "--terrain-out", type=Path, default=None, help="Where the terrain asset goes."
    )
    p_map3.add_argument(
        "--offline", action="store_true", help="Read GSI terrain tiles only from the cache."
    )
    p_build = sub.add_parser(
        "survey-build",
        help="Build a circuit's 2D and 3D survey assets, optionally regenerate the road and pit tables and terrain.",
    )
    p_build.add_argument("layout", type=_survey_layout, metavar="LAYOUT")
    p_build.add_argument(
        "--out-dir",
        type=Path,
        default=None,
        help="Output folder (default: workspace/lapsim/survey-build/LAYOUT).",
    )
    p_build.add_argument(
        "--from-source",
        action="store_true",
        help="Regenerate both survey tables from the cached or downloaded source data first.",
    )
    p_build.add_argument(
        "--terrain", action="store_true", help="Also build the terrain (needs the rasters)."
    )
    p_build.add_argument(
        "--offline", action="store_true", help="Use only the existing source and terrain cache."
    )
    p_compare = sub.add_parser(
        "compare-pressure-holdouts",
        help="Two saved runs of check-pressure-holdout on the same folds, row for row, on the "
        "shipped model's (served) rows, with the change session by session and its standard "
        "error by session and by date "
        "(workspace/lapsim/cache/pressure_rows/holdout_rows<tag>.parquet; each run's report "
        "names its tag). A run of several draws pairs only with another of several draws.",
    )
    p_compare.add_argument(
        "--lap", action="store_true", help="Compare saved check-car-holdout lap rows."
    )
    p_compare.add_argument("--a", default="", help="The first run's tag (default: the plain run).")
    p_compare.add_argument(
        "--b",
        help="The second run's tag (default: the plain lap run, or --split KK-F KK-F-V2 for pressure).",
    )
    args = parser.parse_args(argv)
    logging.basicConfig(level=logging.INFO, format="%(levelname)s %(name)s: %(message)s")
    root = args.dataset_root or default_dataset_root()
    workspace = args.workspace or default_workspace()
    tracks = args.tracks_dir or default_tracks()
    folds = workspace / "tracks" / "folds"

    from contextlib import nullcontext

    from ..heat_frame import model_frame, using

    own_frame = args.cmd in (
        "check-pressure-holdout",
        "compare-pressure-holdouts",
        "survey-fuji",
        "survey-okayama",
        "survey-map",
        "survey-map-3d",
        "survey-build",
    )
    frame = None if own_frame else model_frame(root)
    if frame is not None:
        logging.getLogger(__name__).info("heat frame: %s (the committed model's)", frame)
    with nullcontext() if frame is None else using(frame):
        report = _run(args, parser, root, workspace, tracks, folds)
    from . import gates

    path = gates.write_report(report, workspace / "reports")
    print(report.to_markdown())
    print(f"report: {path}")
    return 0 if report.passed else 1


def _run(
    args: argparse.Namespace,
    parser: argparse.ArgumentParser,
    root: Path,
    workspace: Path,
    tracks: Path,
    folds: Path,
) -> Any:
    from . import gates

    if args.cmd == "check-geometry":
        report = gates.check_geometry(root, cache_dir=workspace / "cache")
    elif args.cmd == "check-driven-line":
        from .drawings import DRAWINGS

        report = gates.check_driven_line(
            root,
            cache_dir=workspace / "cache",
            tracks_dir=tracks,
            drawings=DRAWINGS,
        )
    elif args.cmd == "check-track-holdout":
        from . import holdout

        report = holdout.check_track_holdout(root, cache_dir=workspace / "cache", folds_dir=folds)
    elif args.cmd == "check-frame":
        from . import frame

        report = frame.check_frame(root, cache_dir=workspace / "cache")
    elif args.cmd == "check-envelope-samples":
        from . import samples

        report = samples.check_envelope_samples(
            root, cache_dir=workspace / "cache", tracks_dir=tracks
        )
    elif args.cmd == "maneuver-windows":
        from . import maneuvers

        report = maneuvers.report_windows(root, cache_dir=workspace / "cache")
    elif args.cmd == "check-car-fit":
        from . import car_gate

        report = car_gate.check_car_fit(
            root,
            cache_dir=workspace / "cache",
            tracks_dir=tracks,
            cars_dir=workspace / "cars",
        )
    elif args.cmd == "check-car-holdout":
        from . import car_holdout

        report = car_holdout.check_car_holdout(
            root, cache_dir=workspace / "cache", tracks_dir=tracks, folds_dir=folds
        )
    elif args.cmd == "check-replay":
        from . import replay_score

        report = replay_score.check_replay(root, workspace / "cache", tracks)
    elif args.cmd == "check-turns":
        from . import turn_score

        report = turn_score.check_turns(
            root, workspace, tracks, args.workers, args.experiment, args.classes
        )
    elif args.cmd == "check-blind":
        from . import blind

        report = blind.check_blind(root, workspace, tracks, args.workers)
    elif args.cmd == "check-heat-chain":
        from . import heat_gate

        report = heat_gate.check_heat_chain(
            root,
            cache_dir=workspace / "cache",
            tracks_dir=tracks,
            cars_dir=workspace / "cars",
        )
    elif args.cmd == "check-pace-table":
        from . import pace_gate

        report = pace_gate.check_pace_table(
            root,
            tracks_dir=tracks,
            cars_dir=workspace / "cars",
            out_dir=workspace / "pace",
        )
    elif args.cmd == "check-wet":
        from . import wet_gate

        report = wet_gate.check_wet(
            root,
            cache_dir=workspace / "cache",
            tracks_dir=tracks,
            cars_dir=workspace / "cars",
        )
    elif args.cmd == "check-pressure":
        from . import pressure_gate

        report = pressure_gate.check_pressure(
            root,
            cache_dir=workspace / "cache",
            tracks_dir=tracks,
            folds_dir=folds,
            simulate=not args.yardstick,
            dates=not args.no_dates,
        )
    elif args.cmd == "check-pressure-holdout":
        from . import pressure_gate

        report = pressure_gate.check_pressure_holdout(
            root,
            cache_dir=workspace / "cache",
            tracks_dir=tracks,
            folds_dir=folds,
            n_folds=args.n_folds,
            n_per_bucket=args.n_per_bucket,
            min_bucket_size=args.min_bucket_size,
            workers=args.workers,
            split=tuple(args.split),
            fastest=args.fastest,
            by_date=args.by_date,
            draws=tuple(pressure_gate.holdout_draws(args.draws, args.n_per_bucket)),
            leaks=tuple(args.held_out_leak),
        )
    elif args.cmd == "pressure-pace-margins":
        from . import pressure_gate

        report = pressure_gate.check_pace_margins(root, tuple(args.fractions))
    elif args.cmd == "export-entries":
        from . import sim_export

        report = sim_export.export_entries(
            root,
            cache_dir=workspace / "cache",
            tracks_dir=tracks,
            folds_dir=folds,
            out_dir=args.out_dir,
        )
    elif args.cmd == "survey-fuji":
        from . import survey

        report = survey.run_survey(
            workspace,
            tracks_dir=tracks,
            table_path=args.table,
            fetch=not args.offline,
            figures=not args.no_figures,
        )
    elif args.cmd == "survey-okayama":
        from . import survey_okayama

        report = survey_okayama.run_survey_okayama(
            workspace,
            table_path=args.table,
            fetch=not args.offline,
            figures=not args.no_figures,
        )
    elif args.cmd == "survey-map":
        from . import survey_map

        report = survey_map.run_survey_map(args.table, args.out, args.layout)
    elif args.cmd == "survey-map-3d":
        from . import survey_map3d

        report = survey_map3d.run_survey_map3d(
            args.table,
            args.out,
            terrain=args.terrain,
            raster_root=workspace / survey_map3d.terrain_cache(args.layout),
            terrain_out=args.terrain_out,
            layout=args.layout,
            fetch=not args.offline,
        )
    elif args.cmd == "survey-build":
        from .survey_pipeline import run_survey_build

        report = run_survey_build(
            args.layout,
            workspace,
            tracks_dir=tracks,
            out_dir=args.out_dir,
            from_source=args.from_source,
            terrain=args.terrain,
            fetch=not args.offline,
        )
    elif args.cmd == "compare-pressure-holdouts":
        import pandas as pd

        from . import pressure_gate, scorecard

        saved = workspace / "cache" / ("lap_rows" if args.lap else "pressure_rows")
        tag_b = args.b if args.b is not None else ("" if args.lap else "__split-KK-F+KK-F-V2")
        names = (f"holdout_rows{args.a}", f"holdout_rows{tag_b}")
        a, b = (pd.read_parquet(saved / f"{name}.parquet") for name in names)
        report = (
            scorecard.compare(a, b, names, scorecard.LAP_LIMITS)
            if args.lap
            else pressure_gate.compare_holdouts(a, b, names)
        )
        report.tag = "__lap" if args.lap else ""
    else:  # pragma: no cover - argparse rejects unknown commands
        parser.error(f"unknown command {args.cmd}")
    return report


if __name__ == "__main__":
    sys.exit(main())
