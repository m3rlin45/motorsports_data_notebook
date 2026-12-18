"""The committed export of the simulated laps (the cutover; #208's adoption).

The pressure model's simulated entries are made at every retrain from the
laps in ``data/lapsim/exports/`` (:mod:`..sim_entries`): per raw car and
committed track, the pace table of the raw car's latest powertrain as the
heat chain bins it (:class:`~.export.TableExport`), with the raw car's fed
use (the use of a session's median flying lap, :func:`~.car_gate.fed_use`:
the lap an entry stands for). A heat is of one fit's shares, so the export
holds bins and the retrain splits them through its own; nothing in it
moves when the pressure model is refitted.

It is made as the standing holdout's ``served`` arm makes a cell's
(:func:`~.pressure_gate.held_out_drive`, here with nothing held out): the
car fitted on all its laps, its limit, the driver's braking use and the
typical use; the fed use per raw car, the layout's own where the raw car
has run it, else the median over its layouts; and its wet fed use
(``fed.wet``, :func:`~.pressure_gate.fed_uses`: the same of its wet
sessions, the layout's own where it has run the layout in the wet, else
the median over its layouts, else its car model's), which is the lap a
wet entry stands for; and its out-lap use per condition (``fed.outlap``,
:mod:`.outlap`, #377: read from its logged out-laps, the layout's own
where it has them there, else the median over its layouts, else its car
model's), with the out-lap driven at it (``warm_up``), which is the
out-lap an entry is given. ``lapsim export-entries``
writes it, after the gates it rests on (B2's tracks, C2's car fit) on the
same data.

The car models the export is made from are committed with it, in
``data/lapsim/cars/`` (the owner, 2026-12-12: a retrain then shows as a
diff of the cars' parameters, and the simulation in the browser needs a
car that ships): one file per car (a family: the KK-F-V2 is a powertrain
of the KK-F), the model every one of its raw cars' tables is solved with
(:func:`car_json`), and an index of its own. They are written in the same
run as the export and carry its ``made``, so a car file and the export
cannot disagree. Gate C2's cars (``workspace/lapsim/cars/``) are that
gate's own and are not these.

The tracks carry the road's bank from GSI's elevation tiles, so the export
and every simulated entry made from it carry GSI's attribution
(``data/lapsim/README.md``; :data:`ATTRIBUTION`).
"""

from __future__ import annotations

import json
import logging
from datetime import date as _date
from pathlib import Path
from typing import Any

from ...tire_etl.paths import repo_root
from . import car as cm
from . import car_gate as cg
from . import outlap as ol
from . import pace
from .export import TableExport, sig

logger = logging.getLogger(__name__)

#: The attribution GSI's terms ask for, of anything computed from a lap
#: driven on the banked tracks (``data/lapsim/README.md``).
ATTRIBUTION = {
    "ja": (
        "出典：国土地理院ウェブサイト（地理院タイル：https://maps.gsi.go.jp/development/ichiran.html）"
        "「地理院タイル（標高タイル（基盤地図情報数値標高モデル））を加工して作成」"
    ),
    "en": (
        "Source: GSI Tiles (elevation tiles, Fundamental Geospatial Data digital elevation "
        "model), Geospatial Information Authority of Japan; processed by this project."
    ),
}
INDEX = "index.json"
#: What ``fed.outlap`` says of a condition with no out-lap use.
NO_OUT_USE = (
    "none: the car model has no logged out-lap from the pit in this condition; "
    "the out-lap is driven at the flying lap's use"
)
#: The export's numbers are committed to this many significant digits (the
#: lead, 2026-11-27: it halves the files and moves no arm by 0.001 mbar).
DIGITS = 7


def default_exports() -> Path:
    """Where the export is committed (``data/lapsim/exports``)."""
    return repo_root() / "data" / "lapsim" / "exports"


def default_cars() -> Path:
    """Where the car models of the export are committed
    (``data/lapsim/cars``, beside the export)."""
    return default_exports().parent / "cars"


def file_name(raw_car: str, layout_id: str) -> str:
    return f"{raw_car.replace(' ', '_')}__{layout_id}.json"


def car_file_name(car: str) -> str:
    """A car model's file, named as gate C2 names its cars."""
    return f"{car.replace(' ', '_')}.json"


def latest_powertrain(raw_car: str, today: str) -> str:
    """The powertrain a raw car has now (the one an entry is served for:
    the calculators have no date)."""
    return cm.powertrain_of(raw_car, today)


def build_exports(
    sim: Any,
    tracks_dir: Path,
    *,
    today: str | None = None,
    made: dict | None = None,
) -> tuple[dict[tuple[str, str], TableExport], dict[str, cm.CarModel], list[dict]]:
    """Every raw car's export at every committed track (``tracks_dir``'s
    ``<layout>.json``): ``(exports, cars, notes)``. ``cars`` is per car
    (family) the model its raw cars' tables are solved with, for every car
    an export is made from; ``notes`` say per raw car and layout what was
    made or why not. ``sim`` is :func:`~.pressure_gate.load_sim`'s
    bundle."""
    from .pressure_gate import held_out_drive

    today = today or _date.today().isoformat()
    layouts = sorted(k for k in sim.tracks if (Path(tracks_dir) / f"{k}.json").exists())
    out: dict[tuple[str, str], TableExport] = {}
    cars: dict[str, cm.CarModel] = {}
    notes: list[dict] = []
    for family in sorted(sim.full):
        drive, fed, rows = held_out_drive(sim, family, set())
        if drive is None:
            notes.append({"car": family, "why": "no car model"})
            continue
        # the wet laps' range too: the slow end a wet target is flagged against
        ranged = cm.CarModel.from_json(drive.model.to_json())
        ranged.meta = {
            **drive.model.meta,
            "use_range_wet": cg.use_range(drive, sim.tracks, rows, family, basis="wet"),
        }
        model = ranged
        engines = model.power.get("engines") or {}
        outlaps = {car: own.get("outlap") or {} for car, own in fed.items()}
        for raw_car in sorted(fed):
            engine = latest_powertrain(raw_car, today)
            if engines and engine not in engines:
                notes.append({"car": raw_car, "powertrain": engine, "why": "#378: never logged"})
                continue
            own = fed[raw_car]
            for layout in layouts:
                lay = own["layouts"].get(layout)
                table = pace.build_table(
                    model, sim.tracks[layout], powertrain=engine if engines else None
                )
                out_uses = ol.cell_uses(outlaps, raw_car, layout)
                exp = table.laps_export(
                    made=made, warm_up={cond: got["use"] for cond, got in out_uses.items()}
                )
                exp.raw_car = raw_car
                exp.fed = {
                    "use": float((lay or own)["use"]),
                    "from": (
                        "the raw car's sessions at this layout"
                        if lay
                        else "the median over the raw car's layouts (it has not run this one)"
                    ),
                    "sessions": int(lay["sessions"]) if lay else 0,
                    "layouts": sorted(own["layouts"]),
                }
                if "wet" in own:
                    exp.fed["wet"] = wet_fed(own["wet"], layout)
                exp.fed["outlap"] = {
                    cond: out_uses.get(cond) or {"from": NO_OUT_USE} for cond in ("dry", "wet")
                }
                exp.assumes = {**exp.assumes, "powertrain": engine if engines else None}
                out[(raw_car, layout)] = exp.rounded(DIGITS)
                cars[model.car] = model
                notes.append({"car": raw_car, "layout_id": layout, "made": True})
    return out, cars, notes


def _out_columns(exp: TableExport) -> dict[str, Any]:
    """The report's columns of an export's out-lap, per condition: the
    out-lap use, where it is from (``layout``: the raw car's out-laps at
    the layout; ``car``: its other layouts; ``model``: the car model's
    other raw cars; empty where there is none), and the time of the part
    from the join to the line driven at it."""
    out: dict[str, Any] = {}
    for cond in ("dry", "wet"):
        own = (exp.fed.get("outlap") or {}).get(cond) or {}
        use = own.get("use")
        out[f"out_use_{cond}"] = None if use is None else round(float(use), 4)
        out[f"out_from_{cond}"] = "" if use is None else str(own["kind"])
        warm = exp.warm_up.get(cond)
        out[f"out_part_{cond}_s"] = None if warm is None else round(float(warm[1].lap_time_s), 2)
    return out


def wet_fed(wet: dict, layout: str) -> dict:
    """An export's ``fed.wet`` from a raw car's wet fed use
    (:func:`~.pressure_gate.fed_uses`): the use at ``layout``, where it is
    from and the wet sessions and layouts behind it."""
    lay = wet["layouts"].get(layout)
    if lay:
        where = "the raw car's wet sessions at this layout"
    elif wet["layouts"]:
        where = "the median over the raw car's layouts with wet sessions (none at this one)"
    else:
        where = "the car model's raw cars with wet sessions (" + ", ".join(wet["from"]) + ")"
    return {
        "use": float((lay or wet)["use"]),
        "from": where,
        "sessions": int(lay["sessions"]) if lay else 0,
        "layouts": sorted(wet["layouts"]),
    }


def write_exports(
    exports: dict[tuple[str, str], TableExport], out_dir: Path, notes: list[dict], made: dict
) -> Path:
    """Write every export and an index (what is there, when and at which
    commit it was made, GSI's attribution, and the notes); files of an
    earlier export that are not in this one are removed."""
    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    names = set()
    for (raw_car, layout), exp in sorted(exports.items()):
        name = file_name(raw_car, layout)
        exp.save(out_dir / name)
        names.add(name)
    for old in out_dir.glob("*__*.json"):
        if old.name not in names:
            old.unlink()
    index = {
        "made": made,
        "attribution": ATTRIBUTION,
        "files": [
            {"raw_car": raw_car, "layout_id": layout, "file": file_name(raw_car, layout)}
            for raw_car, layout in sorted(exports)
        ],
        "notes": notes,
    }
    path = out_dir / INDEX
    path.write_text(json.dumps(index, indent=1, ensure_ascii=False) + "\n")
    return path


def sig_json(data: Any, digits: int) -> Any:
    """``data`` (parsed JSON) with every float to ``digits`` significant
    digits, through dicts and lists; ints, strings and the rest as they
    are."""
    if isinstance(data, float):
        return sig(data, digits)
    if isinstance(data, dict):
        return {k: sig_json(v, digits) for k, v in data.items()}
    if isinstance(data, (list, tuple)):
        return [sig_json(v, digits) for v in data]
    return data


def car_json(model: cm.CarModel, made: dict, exports: list[str]) -> dict:
    """A committed car file: ``model`` as :meth:`~.car.CarModel.to_json`
    gives it, its numbers to :data:`DIGITS` significant digits, with the
    export run's ``made`` and the ``exports`` (file names) solved with it.
    The fit's own time stamp (``meta.fit_at_utc``) is left out: ``made``
    says when, and the commit and the dataset it was made at.
    :meth:`~.car.CarModel.from_json` reads it (the two added keys are not
    the model's)."""
    data = model.to_json()
    data["meta"] = {k: v for k, v in (data.get("meta") or {}).items() if k != "fit_at_utc"}
    return {**sig_json(data, DIGITS), "made": dict(made), "exports": sorted(exports)}


def write_cars(
    cars: dict[str, cm.CarModel],
    exports: dict[tuple[str, str], TableExport],
    out_dir: Path,
    made: dict,
) -> Path:
    """Write every car model the export is made from (:func:`car_json`,
    keys sorted, so that a retrain's diff is of the parameters) and an
    index (``made``, GSI's attribution, and per car its file, its raw cars
    and its exports); files of an earlier run that are not in this one are
    removed."""
    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    made_from: dict[str, list[tuple[str, str]]] = {car: [] for car in cars}
    for raw_car, layout in sorted(exports):
        made_from.setdefault(exports[(raw_car, layout)].car, []).append((raw_car, layout))
    names = set()
    files = []
    for car, model in sorted(cars.items()):
        name = car_file_name(car)
        own = [file_name(r, k) for r, k in made_from[car]]
        data = car_json(model, made, own)
        (out_dir / name).write_text(
            json.dumps(data, indent=1, sort_keys=True, ensure_ascii=False) + "\n"
        )
        names.add(name)
        files.append(
            {
                "car": car,
                "file": name,
                "raw_cars": sorted({r for r, _ in made_from[car]}),
                "exports": sorted(own),
            }
        )
    for old in out_dir.glob("*.json"):
        if old.name != INDEX and old.name not in names:
            old.unlink()
    index = {"made": made, "attribution": ATTRIBUTION, "files": files}
    path = out_dir / INDEX
    path.write_text(json.dumps(index, indent=1, ensure_ascii=False) + "\n")
    return path


def load_cars(out_dir: Path) -> tuple[dict[str, cm.CarModel], dict]:
    """The committed car models: ``({car: model}, index)``; nothing where
    there is no index."""
    path = Path(out_dir) / INDEX
    if not path.exists():
        return {}, {}
    index = json.loads(path.read_text())
    return {f["car"]: cm.CarModel.load(Path(out_dir) / f["file"]) for f in index["files"]}, index


def load_exports(out_dir: Path) -> tuple[list[TableExport], dict]:
    """The committed export: ``(exports, index)``; nothing where there is
    no index."""
    path = Path(out_dir) / INDEX
    if not path.exists():
        return [], {}
    index = json.loads(path.read_text())
    return [TableExport.load(Path(out_dir) / f["file"]) for f in index["files"]], index


def _made(root: Path) -> dict:
    """When, from which dataset and at which commit the export is made."""
    import subprocess
    from datetime import datetime, timezone

    commit = ""
    try:
        got = subprocess.run(
            ["sl", "log", "-r", ".", "-T", "{node}"],
            cwd=repo_root(),
            capture_output=True,
            text=True,
            check=False,
        )
        commit = got.stdout.strip()
    except OSError:
        commit = ""
    manifest = Path(root) / "MANIFEST.jsonl"
    return {
        "at_utc": datetime.now(timezone.utc).replace(microsecond=0).isoformat(),
        "commit": commit,
        "dataset_sessions": (
            sum(1 for _ in manifest.open()) if manifest.exists() else 0  # one line a recording
        ),
    }


def export_entries(
    root: Path,
    *,
    cache_dir: Path | None,
    tracks_dir: Path,
    folds_dir: Path | None,
    out_dir: Path | None = None,
    cars_dir: Path | None = None,
) -> Any:
    """``lapsim export-entries``: build and write the committed export and
    the car models it is made from (module docstring); the report lists
    what was made, the fed uses, the cars' parameters and the files'
    sizes. ``cars_dir`` is ``out_dir``'s sibling ``cars`` unless given."""
    import pandas as pd

    from .gates import GateItem, GateReport, md_table
    from .pressure_gate import load_sim

    out_dir = Path(out_dir) if out_dir is not None else default_exports()
    cars_dir = Path(cars_dir) if cars_dir is not None else out_dir.parent / "cars"
    rep = GateReport("EX", "the committed export of the simulated laps (`lapsim export-entries`)")
    sim = load_sim(root, cache_dir=cache_dir, tracks_dir=tracks_dir, folds_dir=folds_dir)
    made = _made(root)
    exports, cars, notes = build_exports(sim, tracks_dir, made=made)
    index = write_exports(exports, out_dir, notes, made)
    cars_index = write_cars(cars, exports, cars_dir, made)
    rows: list[dict[str, Any]] = []
    for (raw_car, layout), exp in sorted(exports.items()):
        f = out_dir / file_name(raw_car, layout)
        wet = exp.fed.get("wet") or {}
        wet_use = float(wet.get("use", float("nan")))
        rows.append(
            {
                "raw_car": raw_car,
                "layout_id": layout,
                "powertrain": exp.assumes.get("powertrain"),
                "fed_use": round(float(exp.fed["use"]), 4),
                "fed_lap_s": round(exp.lap_time_at(float(exp.fed["use"])), 2),
                "fed_from": "layout" if exp.fed.get("sessions") else "car",
                "wet_fed_use": round(wet_use, 4),
                "wet_fed_lap_s": round(exp.lap_time_at(wet_use), 2),
                "wet_fed_from": (
                    ""
                    if not wet
                    else "layout" if wet.get("sessions") else "car" if wet["layouts"] else "model"
                ),
                **_out_columns(exp),
                "knots": len(exp.use),
                "kb": round(f.stat().st_size / 1024.0, 1),
            }
        )
    total = sum(float(r["kb"]) for r in rows)
    rep.items.append(
        GateItem(
            "exports written",
            None,
            f"{len(rows)} files, {total:.0f} kB, in {out_dir} (index {index.name})",
            "reported",
        )
    )
    car_rows: list[dict[str, Any]] = []
    for car, model in sorted(cars.items()):
        f = cars_dir / car_file_name(car)
        car_rows.append(
            {
                "car": car,
                "mu_y_limit": model.grip.get("mu_y_limit"),
                "mu_b": model.grip.get("mu_b"),
                "c_drag": model.power.get("c_drag"),
                "p_specific": model.power.get("p_specific"),
                "wet_grip_scale": model.wet.get("grip_scale"),
                "brake_use": model.driver.get("brake_use"),
                "kb": round(f.stat().st_size / 1024.0, 1),
            }
        )
    rep.items.append(
        GateItem(
            "car models written",
            None,
            f"{len(car_rows)} files, in {cars_dir} (index {cars_index.name})",
            "reported",
        )
    )
    missing = [n for n in notes if not n.get("made")]
    rep.notes.append("**Made.**\n\n" + md_table(pd.DataFrame(rows)))
    if car_rows:
        rep.notes.append("**The car models.**\n\n" + md_table(pd.DataFrame(car_rows)))
    if missing:
        rep.notes.append("**Not made.**\n\n" + md_table(pd.DataFrame(missing)))
    return rep
