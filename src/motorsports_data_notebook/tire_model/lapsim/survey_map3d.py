"""The surveyed tracks' 3D assets (``data/track_outlines/3d/``).

:func:`build_track3d` turns a surveyed table (``data/lapsim/survey/*.csv``;
the circuit's particulars in :class:`.survey_map.Circuit`) into the 3D track
the package ships and
:mod:`motorsports_data_notebook.track3d` reads: stations along the centre
line with the centre, both edges, the height, the cross-slope and the grade,
chosen so that linear interpolation between them is within
:data:`TOLERANCE_M` of every surveyed station in position and in height
(centre and both edges); the painted lines and kerbs as widths outward of an
edge; the pit lanes' blend lines and the painted line across the track. It
reads the table alone, so the asset is remade byte for byte from what is
committed.

:func:`build_terrain` makes the optional terrain from a height model: at
Fuji the survey's ground model (``survey.build_mosaics``, the 0.5 m DEM of
the LiDAR's ground points, cached in ``workspace/lapsim/vshizuoka/``), at
Okayama and Sodegaura GSI's 1 m model (``dem1a_png``, the tiles the tables'
heights come from, cached in ``workspace/lapsim/okayama_ibox/gsi/`` and
``workspace/lapsim/sodegaura/gsi/``): a :data:`GRID_M`
grid within :data:`CROP_M` of the centre line, joined to the road by rings of
vertices along its edges and triangulated, the asphalt itself left to the
track's surface. Where the model has no height (Fuji: no ground points;
GSI: water areas) the gaps are filled as :func:`fill_holes` (Fuji) or
:func:`fill_water` (GSI) says.
``just tire-lapsim survey-map-3d [LAYOUT] [--terrain]``.
"""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import numpy as np

from ...track3d import (
    FORMAT_3D,
    TERRAIN_FORMAT,
    encode_ints,
    load_terrain,
    track3d_from_dict,
    write_npz,
)
from ...track_outline import encode_path
from . import survey as sv
from .gates import GateItem, GateReport
from .survey_map import (
    CROSSING_HALF_M,
    FUJI,
    GSI_KERB_NOTE,
    GSI_PAINT_NOTE,
    LAYOUT_ID,
    MOTEGI,
    SUZUKA,
    TSUKUBA,
    Circuit,
    blend_runs,
    _Frame,
    circuit,
    crossing_stations,
    default_table_path,
    pit_joins,
    pit_lane_runs,
    pit_seed_of,
    pit_seed_sentence,
    read_pit,
    simplify,
    simplify_ring,
    strip_runs,
)
from .survey_pit import LINE_NAMES

#: Largest distance (position, and height of the centre and the edges) of a
#: surveyed station from the stations kept, interpolated linearly.
TOLERANCE_M = 0.05
#: Largest difference of a strip's width from the widths kept.
WIDTH_TOLERANCE_M = 0.01

#: The terrain: grid spacing, how far from the centre line it reaches, the
#: gap kept free of grid vertices outside the paint or kerb, the spacing of
#: the rings along the edges.
GRID_M = 5.0
CROP_M = 150.0
GAP_M = 1.0
RING_M = 2.0
#: A gap in the ground model (no ground points) is filled when there is
#: ground within this on all four sides.
HOLE_M = 60.0
GSI_TERRAIN_SOURCE = (
    "GSI's 1 m elevation model (dem1a_png, zoom 17: the tiles the table's heights come from)"
)
DEM5A_TERRAIN_SOURCE = "GSI's 5 m bare-earth elevation model (DEM5A, zoom 15)"
#: Centres of DEM5A voids checked against Suzuka's orthophoto. The first
#: pond is partly outside the terrain crop; the third is mostly dry in
#: the photo. These points identify connected DEM voids, not waterlines.
SUZUKA_PONDS = (
    (34.837711, 136.543779),
    (34.839847, 136.542778),
    (34.841484, 136.540625),
    (34.845364, 136.523674),
)
MOTEGI_PONDS = ((36.5338236, 140.2287542),)
TSUKUBA_PONDS = ((36.1488647, 139.9245105),)
PHOTO_CHECKED_PONDS = {
    SUZUKA.layout_id: SUZUKA_PONDS,
    MOTEGI.layout_id: MOTEGI_PONDS,
    TSUKUBA.layout_id: TSUKUBA_PONDS,
}
#: Under the road the terrain is this far below the surface (it is hidden
#: there), at the outer side of the paint or kerb this far below it.
UNDER_M = 0.05
LIMIT_UNDER_M = 0.02

CREDIT = FUJI.credit_3d
TERRAIN_CREDIT = FUJI.terrain_credit


def asset_dir() -> Path:
    return Path(__file__).resolve().parents[2] / "data" / "track_outlines" / "3d"


def default_asset_path(layout_id: str = LAYOUT_ID) -> Path:
    return asset_dir() / f"{layout_id}.json"


def default_terrain_path(layout_id: str = LAYOUT_ID) -> Path:
    return asset_dir() / f"{layout_id}_terrain.npz"


# ------------------------------------------------------------------ track


def _interp_error(
    s: np.ndarray, keep: np.ndarray, lap: float, series: list[np.ndarray]
) -> np.ndarray:
    """Per station, the largest difference of each series from its linear
    interpolation in ``s`` between the kept stations (closed)."""
    ks = s[keep]
    err = np.zeros(len(s))
    for v in series:
        err = np.maximum(err, np.abs(np.interp(s, ks, v[keep], period=lap) - v))
    return err


def _xy_error(
    s: np.ndarray, keep: np.ndarray, lap: float, pairs: list[tuple[np.ndarray, np.ndarray]]
) -> np.ndarray:
    ks = s[keep]
    err = np.zeros(len(s))
    for x, y in pairs:
        ex = np.interp(s, ks, x[keep], period=lap) - x
        ey = np.interp(s, ks, y[keep], period=lap) - y
        err = np.maximum(err, np.hypot(ex, ey))
    return err


def _road_slope(t: dict[str, np.ndarray]) -> np.ndarray:
    """The road's cross-slope as the table's plane has it: ``tan(bank_rad)``
    (the fitted bank, which the path function reads), else the measured
    ``cross_slope`` of an older table."""
    if "bank_rad" in t:
        return np.asarray(np.tan(t["bank_rad"]))
    return np.asarray(t["cross_slope"])


def select_stations(
    table: dict[str, np.ndarray], tol: float = TOLERANCE_M
) -> tuple[np.ndarray, float, float]:
    """The stations kept: Douglas-Peucker on each line (the centre and the
    edges in plan, the heights along s), then every station whose
    interpolation from the kept ones is still off by more than ``tol`` added
    until none is. Also the largest departures left, in plan and in
    height."""
    f = _Frame(table)
    t = table
    s = t["s_m"].astype(float)
    lap = f.length
    zl = t["z_m"] + _road_slope(t) * t["left_m"]
    zr = t["z_m"] - _road_slope(t) * t["right_m"]
    plan = [
        (t["x_m"], t["y_m"]),
        (t["left_x_m"], t["left_y_m"]),
        (t["right_x_m"], t["right_y_m"]),
    ]
    heights = [t["z_m"], zl, zr]
    keep = np.zeros(f.n, bool)
    keep[0] = True
    for x, y in plan:
        keep[simplify_ring(x, y, tol)] = True
    for v in heights:
        idx = simplify(np.r_[s, lap], np.r_[v, v[:1]], tol)
        keep[idx[idx < f.n]] = True
    while True:
        k = np.flatnonzero(keep)
        bad = (_xy_error(s, k, lap, plan) > tol) | (_interp_error(s, k, lap, heights) > tol)
        bad &= ~keep
        if not bad.any():
            break
        keep |= bad
    k = np.flatnonzero(keep)
    return (
        k,
        float(_xy_error(s, k, lap, plan).max()),
        float(_interp_error(s, k, lap, heights).max()),
    )


def _unwrapped_s(s: np.ndarray, idx: np.ndarray, lap: float) -> np.ndarray:
    v = s[idx].astype(float)
    return np.asarray(v[0] + np.r_[0.0, np.cumsum(np.mod(np.diff(v), lap))], dtype=np.float64)


def select_pit_stations(
    pit: dict[str, np.ndarray], tol: float = TOLERANCE_M
) -> tuple[np.ndarray, float, float]:
    """:func:`select_stations` for the pit lane's open line (both ends
    kept, and every station where the lane's left edge starts or stops
    being the track's edge)."""
    t = pit
    s = t["s_m"].astype(float)
    n = len(s)
    zl = t["z_m"] + _road_slope(t) * t["left_m"]
    zr = t["z_m"] - _road_slope(t) * t["right_m"]
    plan = [
        (t["x_m"], t["y_m"]),
        (t["left_x_m"], t["left_y_m"]),
        (t["right_x_m"], t["right_y_m"]),
    ]
    heights = [t["z_m"], zl, zr]
    keep = np.zeros(n, bool)
    keep[[0, n - 1]] = True
    join = t["left_join"] > 0
    keep[1:] |= join[1:] != join[:-1]
    keep[:-1] |= join[1:] != join[:-1]

    def err(k: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        ks = s[k]
        e_xy = np.zeros(n)
        for x, y in plan:
            e_xy = np.maximum(
                e_xy, np.hypot(np.interp(s, ks, x[k]) - x, np.interp(s, ks, y[k]) - y)
            )
        e_z = np.zeros(n)
        for v in heights:
            e_z = np.maximum(e_z, np.abs(np.interp(s, ks, v[k]) - v))
        return e_xy, e_z

    for x, y in plan:
        keep[simplify(x, y, tol)] = True
    for v in heights:
        keep[simplify(s, v, tol)] = True
    while True:
        k = np.flatnonzero(keep)
        e_xy, e_z = err(k)
        bad = ((e_xy > tol) | (e_z > tol)) & ~keep
        if not bad.any():
            break
        keep |= bad
    k = np.flatnonzero(keep)
    e_xy, e_z = err(k)
    return k, float(e_xy.max()), float(e_z.max())


def build_pit3d(
    pit: dict[str, np.ndarray],
    *,
    tolerance_m: float = TOLERANCE_M,
    plane: tuple[float, float] = sv.PLANE_VIII,
    source: str = "data/lapsim/survey/fuji_gp_pit.csv",
) -> dict[str, Any]:
    """The pit lane's part of the 3D track: its stations (centre, both
    edges, height, cross-slope, grade and the track's arc length at each),
    the line between the fast lane and the working lane as an offset from
    its centre line, the lines across it and where it joins the track."""
    t = pit
    keep, plan_err, z_err = select_pit_stations(pit, tolerance_m)

    def path(x: np.ndarray, y: np.ndarray) -> dict[str, list[int]]:
        lat, lon = sv.jpc_to_latlon(x[keep], y[keep], plane)
        return encode_path(lat, lon)

    stations = {
        "s_mm": encode_ints(t["s_m"][keep], 1000.0),
        "centre": path(t["x_m"], t["y_m"]),
        "left": path(t["left_x_m"], t["left_y_m"]),
        "right": path(t["right_x_m"], t["right_y_m"]),
        "z_mm": encode_ints(t["z_m"][keep], 1000.0),
        "cross_slope_1e4": np.round(_road_slope(t)[keep] * 1e4).astype(np.int64).tolist(),
        "grade_1e4": np.round(np.nan_to_num(t["grade"][keep]) * 1e4).astype(np.int64).tolist(),
        "track_s_mm": encode_ints(t["track_s_m"][keep], 1000.0),
    }
    lane = []
    width_err = 0.0
    for idx in pit_lane_runs(pit):
        su = t["s_m"][idx].astype(float)
        off = -t["lane_line_m"][idx]
        k = simplify(su, off, WIDTH_TOLERANCE_M)
        width_err = max(width_err, float(np.abs(np.interp(su, su[k], off[k]) - off).max()))
        lane.append({"s_mm": encode_ints(su[k], 1000.0), "offset_mm": encode_ints(off[k], 1000.0)})
    lines = [
        {
            "kind": int(t["line_kind"][i]),
            "label": LINE_NAMES[int(t["line_kind"][i])],
            "s_m": round(float(t["line_s_m"][i]), 2),
        }
        for i in np.flatnonzero(t["line_kind"] > 0)
    ]
    return {
        "stations": stations,
        "lane_line": lane,
        "lines": lines,
        "joins": pit_joins(pit),
        "meta": {
            "source": source,
            "length_m": round(float(t["s_m"][-1]), 3),
            "stations": int(len(keep)),
            "max_departure_m": round(plan_err, 3),
            "max_height_departure_m": round(z_err, 3),
            "max_width_departure_m": round(width_err, 3),
        },
    }


def build_track3d(
    table: dict[str, np.ndarray],
    *,
    tolerance_m: float = TOLERANCE_M,
    pit: dict[str, np.ndarray] | None = None,
    circuit: "str | Circuit" = LAYOUT_ID,
    pit_seed: str | None = None,
) -> dict[str, Any]:
    """The 3D track document (JSON-ready) of a surveyed table (and, with
    ``pit``, of the pit lane's table) of ``circuit`` (a layout id of
    :data:`.survey_map.CIRCUITS`)."""
    from ...tire_etl.layouts import VENUES

    c = _circuit(circuit)
    plane = c.plane
    f = _Frame(table)
    t = table
    n = f.n
    keep, plan_err, z_err = select_stations(table, tolerance_m)

    def path(x: np.ndarray, y: np.ndarray) -> dict[str, list[int]]:
        lat, lon = sv.jpc_to_latlon(x[keep], y[keep], plane)
        return encode_path(lat, lon)

    stations = {
        "s_mm": encode_ints(t["s_m"][keep], 1000.0),
        "centre": path(t["x_m"], t["y_m"]),
        "left": path(t["left_x_m"], t["left_y_m"]),
        "right": path(t["right_x_m"], t["right_y_m"]),
        "z_mm": encode_ints(t["z_m"][keep], 1000.0),
        "cross_slope_1e4": np.round(_road_slope(t)[keep] * 1e4).astype(np.int64).tolist(),
        "grade_1e4": np.round(np.nan_to_num(t["grade"][keep]) * 1e4).astype(np.int64).tolist(),
    }

    strips = []
    width_err = 0.0
    for st in strip_runs(table, f, kerbs_from_gsi=c.kerbs_from_gsi):
        su = _unwrapped_s(t["s_m"], st.idx, f.length)
        k = simplify(su, st.widths, WIDTH_TOLERANCE_M)
        error = np.abs(np.interp(su, su[k], st.widths[k]) - st.widths)
        if c.kerbs_from_gsi and st.kind == "kerb":
            # Douglas-Peucker bounds perpendicular error, while the
            # reconstructed width is interpolated along the station axis.
            while (bad := np.flatnonzero(error > WIDTH_TOLERANCE_M)).size:
                k = np.union1d(k, bad)
                error = np.abs(np.interp(su, su[k], st.widths[k]) - st.widths)
        width_err = max(width_err, float(error.max()))
        strips.append(
            {
                "kind": st.kind,
                "side": st.side,
                "s_mm": encode_ints(su[k], 1000.0),
                "width_mm": encode_ints(st.widths[k], 1000.0),
            }
        )

    # the pit lanes' blend lines, metres left of the centre line (a marking:
    # the asphalt beyond one is track, the edge is its physical edge)
    openings = []
    for side in ("left", "right"):
        for idx, b_off in blend_runs(t, side):
            su = _unwrapped_s(t["s_m"], idx, f.length)
            off = (1.0 if side == "left" else -1.0) * b_off
            k = simplify(su, off, WIDTH_TOLERANCE_M)
            width_err = max(width_err, float(np.abs(np.interp(su, su[k], off[k]) - off).max()))
            openings.append(
                {
                    "side": side,
                    "s_from_m": round(float(t["s_m"][idx[0]]), 1),
                    "s_to_m": round(float(t["s_m"][idx[-1]]), 1),
                    "s_mm": encode_ints(su[k], 1000.0),
                    "offset_mm": encode_ints(off[k], 1000.0),
                }
            )

    venue = VENUES[c.venue]
    gate = venue.gates[venue.layout(c.layout_id).sf_gate]
    pit_source = "data/lapsim/survey/" + c.table.replace(".csv", "_pit.csv")
    meta: dict[str, Any] = {
        "source": f"data/lapsim/survey/{c.table}",
        "survey_flown": c.survey_flown,
        "lap_m": round(f.length, 3),
        "stations": int(len(keep)),
        "tolerance_m": tolerance_m,
        "max_departure_m": round(plan_err, 3),
        "max_height_departure_m": round(z_err, 3),
        "max_width_departure_m": round(width_err, 3),
        "heights": f"{c.heights}; across a station "
        "the road is a plane: z + cross_slope * d, d metres left of the table's reference "
        "line (cross_slope: the tangent of the table's fitted bank)",
        "coordinates": "JGD2011 latitude/longitude, delta-encoded integers of 1e-7 degree",
    }
    if c.paint_note:
        meta["paint"] = c.paint_note
    strip_description = "the painted lines and kerbs as widths outward of the edges"
    if c.paint_note:
        strip_description = (
            "the kerbs as widths outward of the edges (no painted line: its width is not "
            "measured here)"
            if strips
            else "painted edge widths and kerb footprints are unresolved in the imagery"
        )
    if c.kerbs_from_gsi and any(st["kind"] == "kerb" for st in strips):
        meta["kerbs"] = GSI_KERB_NOTE + ". The 3D surface follows the extended road plane"
        meta["paint"] = GSI_PAINT_NOTE
        strip_description = "visible kerb footprints from GSI imagery on the extended road plane"
    doc: dict[str, Any] = {
        "format": FORMAT_3D,
        "layout_id": c.layout_id,
        "name": c.name,
        "credit": c.credit_3d,
        "attribution": c.attribution
        + (pit_seed_sentence(c.pit_seed or pit_seed, "track") if pit is not None else "")
        + " This 3D track: stations of the table's centre line and edges with the height, "
        "cross-slope and grade, kept so that linear interpolation is within "
        f"{tolerance_m:.2f} m of every surveyed station in plan and in height; "
        + strip_description
        + ("; the pit lanes' blend lines as offsets from the centre line" if openings else "")
        + (
            f"; the pit lane ({pit_source}) the same way, its own stations "
            "along its own centre line"
            if pit is not None
            else ""
        )
        + " (src/motorsports_data_notebook/tire_model/lapsim/survey_map3d.py).",
        "gate": {"lat": gate.lat, "lon": gate.lon, "source": "tire_etl.layouts (lap gate)"},
        "meta": meta,
        "stations": stations,
        "strips": strips,
        "openings": openings,
        "sf_line": {"s_m": c.sf_s_m, "label": c.sf_label},
    }
    if pit is not None:
        doc["pit_lane"] = build_pit3d(pit, tolerance_m=tolerance_m, plane=plane, source=pit_source)
    if "height_interpolated" in t:
        meta["height_interpolated"] = [
            [round(float(t["s_m"][a % n]), 3), round(float(t["s_m"][(b - 1) % n]), 3)]
            for a, b in sv.runs(t["height_interpolated"] > 0)
        ]
    if c.layout_id == SUZUKA.layout_id:
        lower, upper = crossing_stations(t)
        doc["crossing"] = {
            "lower_s_m": round(lower, 3),
            "upper_s_m": round(upper, 3),
            "half_m": CROSSING_HALF_M,
        }
        edges = (t["s_m"] + np.r_[t["s_m"][1:], f.length]) / 2
        bounds = np.r_[0.0, edges[:-1], f.length]
        doc["raised"] = [
            [
                round(float(bounds[a % f.n] + (a // f.n) * f.length), 3),
                round(float(bounds[b % f.n] + (b // f.n) * f.length), 3),
            ]
            for a, b in sv.runs(t["raised"] > 0)
        ]
    return doc


_circuit = circuit


def write_track3d(doc: dict[str, Any], path: Path | None = None) -> Path:
    path = Path(path) if path is not None else default_asset_path(doc["layout_id"])
    path.parent.mkdir(parents=True, exist_ok=True)
    text = json.dumps(doc, ensure_ascii=False, separators=(",", ":"))
    path.write_text(text + "\n", encoding="utf-8")
    return path


# ------------------------------------------------------------------ terrain


def fill_holes(z: np.ndarray, reach: int) -> np.ndarray:
    """A grid's NaN cells filled where they are holes: cells with a value
    within ``reach`` cells in each of the four directions along the grid
    (a pond or a building the ground points missed, not the edge of the
    data), by repeated averaging of their neighbours."""
    z = z.copy()
    nan = ~np.isfinite(z)
    if not nan.any():
        return z
    rows, cols = z.shape
    hole = nan.copy()
    for axis in (0, 1):
        for step in (1, -1):
            seen = np.zeros_like(nan)
            for k in range(1, reach + 1):
                seen |= np.roll(~nan, step * k, axis=axis) & (
                    (np.arange(rows)[:, None] - step * k >= 0)
                    & (np.arange(rows)[:, None] - step * k < rows)
                    if axis == 0
                    else (np.arange(cols)[None, :] - step * k >= 0)
                    & (np.arange(cols)[None, :] - step * k < cols)
                )
            hole &= seen
    if not hole.any():
        return z
    filled = np.where(nan, np.nanmean(z), z)
    for _ in range(4 * reach * reach + 50):
        pad = np.pad(filled, 1, mode="edge")
        avg = 0.25 * (pad[:-2, 1:-1] + pad[2:, 1:-1] + pad[1:-1, :-2] + pad[1:-1, 2:])
        filled = np.where(hole, avg, filled)
    return np.where(hole, filled, z)


def fill_water(
    z: np.ndarray, *, seeds: list[tuple[int, int]] | None = None
) -> tuple[np.ndarray, np.ndarray]:
    """A grid's enclosed holes filled flat: each run of NaN cells (joined
    along the grid's rows and columns) that does not reach the grid's border
    takes the lowest height of the cells round it. GSI's model can omit
    heights over water, whose surface is level and no higher than its
    lowest bank. A run that reaches the border (the edge of the data) is left
    NaN. With ``seeds``, fill only components that contain one of those
    (row, column) cells. Returns the grid and the holes' labels (0 where
    nothing was filled, k on hole k)."""
    from scipy import ndimage

    nan = ~np.isfinite(z)
    lab, n = ndimage.label(nan)
    border = set(np.unique(np.r_[lab[0], lab[-1], lab[:, 0], lab[:, -1]]).tolist()) - {0}
    selected = set(lab[row, col] for row, col in seeds) if seeds is not None else range(1, n + 1)
    out = z.copy()
    filled = np.zeros(z.shape, np.int32)
    for k in sorted(selected):
        if k == 0 or k in border:
            continue
        m = lab == k
        rim = ndimage.binary_dilation(m) & ~m
        out[m] = float(np.min(z[rim]))
        filled[m] = k
    return out, filled


def inside_ring(px: np.ndarray, py: np.ndarray, rx: np.ndarray, ry: np.ndarray) -> np.ndarray:
    """Whether each point is inside the closed ring (even-odd)."""
    inside = np.zeros(len(px), bool)
    ax, ay = rx, ry
    bx, by = np.roll(rx, -1), np.roll(ry, -1)
    for c in range(0, len(ax), 200):
        x0, y0, x1, y1 = ax[c : c + 200], ay[c : c + 200], bx[c : c + 200], by[c : c + 200]
        cond = (y0[None, :] > py[:, None]) != (y1[None, :] > py[:, None])
        with np.errstate(divide="ignore", invalid="ignore"):
            xc = x0 + (py[:, None] - y0) * (x1 - x0) / (y1 - y0)
        inside ^= (cond & (px[:, None] < xc)).sum(axis=1) % 2 == 1
    return inside


#: Per layout: the terrain's height model as the attribution names it, how
#: its holes are filled (``fill``: :func:`fill_holes`; ``water``:
#: :func:`fill_water`) and its cache under the workspace.
TERRAIN_SOURCES = {
    "fuji_gp": ("the 0.5 m ground model of the LiDAR's ground points", "fill", "vshizuoka"),
    "okayama_gp": (GSI_TERRAIN_SOURCE, "water", "okayama_ibox"),
    "sodegaura": (GSI_TERRAIN_SOURCE, "water", "sodegaura"),
    "suzuka_full": (DEM5A_TERRAIN_SOURCE, "water", "suzuka"),
    "motegi_full": (DEM5A_TERRAIN_SOURCE, "water", "motegi"),
    "tsukuba_2000": (DEM5A_TERRAIN_SOURCE, "water", "tsukuba"),
}


def build_terrain(
    track_doc: dict[str, Any],
    dem: sv.Surface,
    *,
    grid_m: float = GRID_M,
    crop_m: float = CROP_M,
    circuit: "str | Circuit | None" = None,
) -> dict[str, np.ndarray]:
    """The terrain's arrays: a ``grid_m`` grid of the DEM (read at the
    circuit's plane coordinates) within ``crop_m`` of the centre line, none
    closer than :data:`GAP_M` outside the paint or kerb; rings along both
    edges every :data:`RING_M` (one at the outer side of the paint or kerb on
    the road's plane, one just inside the edge under the road) and the centre
    line; Delaunay triangulated, the triangles under the road and those
    spanning a hole or the crop's edge dropped. The circuit is the track
    document's layout unless given. For GSI terrain the holes filled
    (:func:`fill_water`) are listed in ``meta["holes"]`` and the grid
    points within the crop left without a height counted in
    ``meta["unfilled_points"]``."""
    from scipy.spatial import Delaunay, cKDTree

    circ = _circuit(circuit if circuit is not None else track_doc["layout_id"])
    source, hole_rule, _ = TERRAIN_SOURCES[circ.layout_id]
    track = track3d_from_dict(track_doc)
    lap = track.lap_m

    # the grid, in the track's frame
    # Sample past the crop at Suzuka so the full rim of its southeast
    # pond is available for the water fill.
    margin = crop_m + (100.0 if circ.layout_id == SUZUKA.layout_id else 0.0)
    x0, x1 = track.cx.min() - margin, track.cx.max() + margin
    y0, y1 = track.cy.min() - margin, track.cy.max() + margin
    mx, my = np.meshgrid(
        np.arange(np.floor(x0 / grid_m), np.ceil(x1 / grid_m) + 1) * grid_m,
        np.arange(np.floor(y0 / grid_m), np.ceil(y1 / grid_m) + 1) * grid_m,
    )
    lat, lon = track.to_latlon(mx, my)
    pe, pn = sv.latlon_to_jpc(lat, lon, circ.plane)
    if hole_rule == "water":
        seeds = None
        if circ.layout_id in PHOTO_CHECKED_PONDS:
            seeds = []
            for plat, plon in PHOTO_CHECKED_PONDS[circ.layout_id]:
                px, py = track.to_xy(plat, plon)
                col = int(round(float(px - mx[0, 0]) / grid_m))
                row = int(round(float(py - my[0, 0]) / grid_m))
                if 0 <= row < mx.shape[0] and 0 <= col < mx.shape[1]:
                    seeds.append((row, col))
        mz, hole_id = fill_water(dem.sample(pe, pn), seeds=seeds)
    else:
        mz = fill_holes(dem.sample(pe, pn), int(round(HOLE_M / grid_m)))
        hole_id = np.zeros(mz.shape, np.int32)
    gx, gy, gz, gh = mx.ravel(), my.ravel(), mz.ravel(), hole_id.ravel()
    # crop: within crop_m of the densified centre line, or inside the lap
    ss = np.arange(0.0, lap, 1.0)
    sec = track.section(ss)
    near, _ = cKDTree(np.column_stack((sec["cx"], sec["cy"]))).query(np.column_stack((gx, gy)))
    g = near <= crop_m
    in_box = ~g & (
        (gx >= sec["cx"].min())
        & (gx <= sec["cx"].max())
        & (gy >= sec["cy"].min())
        & (gy <= sec["cy"].max())
    )
    g[in_box] = inside_ring(gx[in_box], gy[in_box], sec["cx"], sec["cy"])
    gx, gy, gz, gh = gx[g], gy[g], gz[g], gh[g]
    pr = track.project(gx, gy, grounded=True)
    reach_l = track.edge_offset("left", np.nan_to_num(pr.s)) + track.strip_extent(
        "left", np.nan_to_num(pr.s)
    )
    reach_r = track.edge_offset("right", np.nan_to_num(pr.s)) - track.strip_extent(
        "right", np.nan_to_num(pr.s)
    )
    corridor = np.isfinite(pr.d) & (pr.d <= reach_l + GAP_M) & (pr.d >= reach_r - GAP_M)
    pit = track.pit
    if pit is not None:
        pp = pit.project(gx, gy)
        sec_p = pit.section(np.nan_to_num(pp.s))
        corridor |= (
            np.isfinite(pp.d) & (pp.d <= sec_p["left"] + GAP_M) & (pp.d >= -sec_p["right"] - GAP_M)
        )
    unfilled = int((~np.isfinite(gz) & ~corridor).sum())
    g = np.isfinite(gz) & ~corridor
    gx, gy, gz, gh = gx[g], gy[g], gz[g], gh[g]
    holes = []
    for k in np.unique(gh[gh > 0]):
        m = gh == k
        holes.append(
            {
                "x_m": round(float(gx[m].mean()), 1),
                "y_m": round(float(gy[m].mean()), 1),
                "points": int(m.sum()),
                "area_m2": round(float(m.sum() * grid_m * grid_m)),
                "level_m": round(float(gz[m][0]), 2),
            }
        )

    # the rings along the road
    rs = np.arange(0.0, lap, RING_M)
    xs, ys, zs, kind = [gx], [gy], [gz], [np.zeros(len(gx), np.int8)]

    def add(s: np.ndarray, d: np.ndarray, lift: float, k: int) -> None:
        grounded = ~track.elevated(s)
        x, y, z = track.point(s[grounded], d[grounded], lift)
        xs.append(x)
        ys.append(y)
        zs.append(z)
        kind.append(np.full(len(x), k, np.int8))

    for side, sign in (("left", 1.0), ("right", -1.0)):
        edge = track.edge_offset(side, rs)
        # Add the fitted kerb's ends and width changes to its outer ring
        # so the terrain meets the footprint at those stations too.
        outer_s = rs
        if circ.kerbs_from_gsi:
            kerb_stations = [st.s for st in track.strips if st.kind == "kerb" and st.side == side]
            if kerb_stations:
                outer_s = np.unique(np.r_[rs, np.mod(np.concatenate(kerb_stations), lap)])
        outer_d = track.edge_offset(side, outer_s) + sign * track.strip_extent(side, outer_s)
        add(outer_s, outer_d, -LIMIT_UNDER_M, 1)
        # just inside the edge, under the road (kind 2)
        add(rs, edge - sign * 0.2, -UNDER_M, 2)
    add(rs, 0.0 * rs, -UNDER_M, 2)
    if pit is not None:
        # the pit lane's edges the same way (its left edge across a mouth is
        # the track's right edge, which has its ring already)
        ps = np.arange(0.0, pit.length_m, RING_M)
        sec_p = pit.section(ps)
        on_join = np.zeros(len(ps), bool)
        for jn in pit.joins:
            on_join |= (ps >= float(jn["s_from_m"])) & (ps <= float(jn["s_to_m"]))
        for d, lift, k, use in (
            (sec_p["left"], -LIMIT_UNDER_M, 1, ~on_join),
            (-sec_p["right"], -LIMIT_UNDER_M, 1, np.ones(len(ps), bool)),
            (sec_p["left"] - 0.2, -UNDER_M, 2, ~on_join),
            (-sec_p["right"] + 0.2, -UNDER_M, 2, np.ones(len(ps), bool)),
            (0.5 * (sec_p["left"] - sec_p["right"]), -UNDER_M, 2, np.ones(len(ps), bool)),
        ):
            x, y, z = pit.point(ps[use], d[use], lift)
            xs.append(x)
            ys.append(y)
            zs.append(z)
            kind.append(np.full(int(use.sum()), k, np.int8))
    vx, vy, vz = np.concatenate(xs), np.concatenate(ys), np.concatenate(zs)
    vk = np.concatenate(kind)

    # stored to 0.1 m in plan and 1 cm in height; triangulate the stored values
    qx = np.round(vx * 10).astype(np.int16)
    qy = np.round(vy * 10).astype(np.int16)
    z_base = float(np.floor(vz.min()))
    qz = np.round((vz - z_base) * 100).astype(np.uint16)
    pts = np.column_stack([qx, qy]).astype(np.float64) / 10
    tri = Delaunay(pts).simplices.astype(np.int64)
    under = (vk[tri] == 2).all(axis=1)
    a, b, c = pts[tri[:, 0]], pts[tri[:, 1]], pts[tri[:, 2]]
    longest = np.maximum.reduce([np.hypot(*(a - b).T), np.hypot(*(b - c).T), np.hypot(*(c - a).T)])
    ok = ~under & (longest <= 1.6 * grid_m * np.sqrt(2))
    tri = tri[ok]
    # counter-clockwise from above, the lowest index first, in a fixed order
    cross = ((b - a)[:, 0] * (c - a)[:, 1] - (b - a)[:, 1] * (c - a)[:, 0])[ok]
    tri[cross < 0] = tri[cross < 0][:, [0, 2, 1]]
    first = np.argmin(tri, axis=1)
    tri = np.take_along_axis(tri, (first[:, None] + np.arange(3)) % 3, axis=1)
    tri = tri[np.lexsort((tri[:, 2], tri[:, 1], tri[:, 0]))]
    # vertices no triangle uses are dropped
    used = np.unique(tri)
    remap = np.full(len(qx), -1, np.int64)
    remap[used] = np.arange(len(used))
    meta: dict[str, Any] = {
        "format": TERRAIN_FORMAT,
        "layout_id": track.layout_id,
        "credit": circ.terrain_credit,
        "attribution": circ.attribution + f" This terrain: {source} sampled on a "
        f"{grid_m:g} m grid within {crop_m:g} m of the centre line and joined to the surveyed "
        "road's edges"
        + (" and the pit lane's" if pit is not None else "")
        + (
            " along ground-level sections; elevated road is above the terrain"
            if track.raised
            else ""
        )
        + (
            (
                "; photo-checked pond gaps are filled flat at the lowest height round each DEM void"
                if circ.layout_id in PHOTO_CHECKED_PONDS
                else "; where the model has no height (water: GSI's model leaves ponds empty), each "
                "enclosed hole is filled flat at the lowest height round it (meta holes)"
            )
            if hole_rule == "water"
            else ""
        )
        + " (src/motorsports_data_notebook/tire_model/lapsim/survey_map3d.py).",
        "grid_m": grid_m,
        "crop_m": crop_m,
        "xy_scale": 10.0,
        "z_scale": 100.0,
        "z_base_m": z_base,
        "frame": "metres east and north of the 3D track's gate",
    }
    if hole_rule == "water":
        meta["holes"] = holes
        meta["holes_rule"] = (
            "a run of grid points with no height that does not reach the grid's border is "
            "water (GSI's 1 m model has none over a pond): filled flat at the lowest height of "
            "the points round it; x_m, y_m: its centre in the frame; level_m: that height"
        )
        meta["unfilled_points"] = unfilled
        if circ.layout_id in PHOTO_CHECKED_PONDS:
            meta["holes_rule"] = (
                "only DEM5A voids connected to pond locations checked in the orthophoto are "
                "filled, flat at the lowest height on the DEM rim"
            )
    return {
        "meta": np.frombuffer(json.dumps(meta, sort_keys=True).encode("utf-8"), dtype=np.uint8),
        "x": qx[used],
        "y": qy[used],
        "z": qz[used],
        "tri": remap[tri].astype(np.int32),
    }


# ------------------------------------------------------------------ run


def terrain_cache(layout: str = LAYOUT_ID) -> str:
    """The folder under the workspace the layout's height model is cached in."""
    return TERRAIN_SOURCES[circuit(layout).layout_id][2]


def terrain_surface(layout: str, root: Path, *, fetch: bool = True) -> Any:
    """The height model the terrain of ``layout`` is sampled on, from its
    cache ``root``: Fuji's ground model (the survey's mosaics, never
    fetched here) or GSI's tiles (missing ones fetched unless ``fetch`` is
    False)."""
    circ = circuit(layout)
    if circ.layout_id == SUZUKA.layout_id:
        from .survey_suzuka import GsiSurface as SuzukaSurface

        return SuzukaSurface(root, fetch=fetch)
    if circ.layout_id == MOTEGI.layout_id:
        from .survey_motegi import GsiSurface as MotegiSurface

        return MotegiSurface(root, fetch=fetch)
    if circ.layout_id == TSUKUBA.layout_id:
        from .survey_tsukuba import GsiSurface as TsukubaSurface

        return TsukubaSurface(root, fetch=fetch)
    if circ.layout_id in ("okayama_gp", "sodegaura"):
        from .dem import GsiPngTiles
        from .survey_okayama import GSI_LAYER, GSI_ZOOM, GsiSurface

        return GsiSurface(GsiPngTiles(root / "gsi", GSI_LAYER, GSI_ZOOM, fetch=fetch), circ.plane)
    from .survey import build_mosaics

    codes = json.loads((root / "mosaic.json").read_text())["key"]["codes"]
    dem, _ = build_mosaics(root, codes, fetch=False)
    return dem


def run_survey_map3d(
    table_path: Path | None = None,
    out: Path | None = None,
    *,
    terrain: bool = False,
    raster_root: Path | None = None,
    terrain_out: Path | None = None,
    layout: str = LAYOUT_ID,
    fetch: bool = True,
) -> GateReport:
    """Build and write the 3D track of ``layout`` (a layout id of
    :data:`.survey_map.CIRCUITS`) from its table and its pit lane's beside it
    (where there is one), and with ``terrain`` the terrain, from the height
    model cached in ``raster_root`` (:func:`terrain_surface`); the report
    lists what is in them."""
    c = circuit(layout)
    table_path = Path(table_path) if table_path else default_table_path(c)
    table = sv.read_table(table_path)
    doc = build_track3d(
        table, pit=read_pit(table_path), circuit=c, pit_seed=pit_seed_of(table_path)
    )
    path = write_track3d(doc, out)
    track = track3d_from_dict(json.loads(path.read_text(encoding="utf-8")))
    rib = track.ribbon()
    m = doc["meta"]
    report = GateReport(gate="SM3" + c.report, title=f"{c.title} 3D track from the survey table")
    report.items.append(
        GateItem(
            name="stations",
            threshold=f"≤ {TOLERANCE_M:.2f} m in plan and height from every surveyed station",
            measured=(
                f"{m['stations']} stations; plan {m['max_departure_m']:.3f} m, height "
                f"{m['max_height_departure_m']:.3f} m"
            ),
            passed=max(m["max_departure_m"], m["max_height_departure_m"]) <= TOLERANCE_M + 1e-9,
        )
    )
    if track.crossing is not None:
        section = track.section(track.crossing)
        delta = section["z"][1] - section["z"][0]
        report.items.append(
            GateItem(
                name="crossover",
                threshold="over 3 m between road centres, with terrain joined only to the lower one",
                measured=f"{delta:.2f} m between road centres",
                passed=bool(
                    delta > 3.0 and track.elevated(track.crossing).tolist() == [False, True]
                ),
            )
        )
    report.items.append(
        GateItem(
            name="track asset",
            threshold="tens of kB",
            measured=(
                f"{path.stat().st_size / 1024:.1f} kB; ribbon {rib.n_triangles} triangles, "
                f"{len(track.strips)} strips"
            ),
            passed=None,
        )
    )
    if track.pit is not None:
        pm = doc["pit_lane"]["meta"]
        report.items.append(
            GateItem(
                name="pit lane stations",
                threshold=f"≤ {TOLERANCE_M:.2f} m in plan and height from every surveyed station",
                measured=(
                    f"{pm['stations']} stations over {pm['length_m']:.0f} m; plan "
                    f"{pm['max_departure_m']:.3f} m, height {pm['max_height_departure_m']:.3f} m; "
                    f"ribbon {track.pit.ribbon().n_triangles} triangles"
                ),
                passed=max(pm["max_departure_m"], pm["max_height_departure_m"])
                <= TOLERANCE_M + 1e-9,
            )
        )
    else:
        report.notes.append("No pit lane: no pit lane's table beside the track's.")
    report.notes.append(f"Written {path}.")
    if terrain:
        from .cli import default_workspace

        root = (
            Path(raster_root) if raster_root else default_workspace() / terrain_cache(c.layout_id)
        )
        surface = terrain_surface(c.layout_id, root, fetch=fetch)
        arrays = build_terrain(doc, surface, circuit=c)
        missing = sorted(
            k
            for k, v in getattr(getattr(surface, "tiles", None), "_tiles", {}).items()
            if v is None
        )
        if missing:
            raise RuntimeError(
                f"GSI has missing tiles at {missing}: the terrain would have a hole "
                "that is not water"
            )
        tpath = write_npz(
            Path(terrain_out) if terrain_out else default_terrain_path(c.layout_id), arrays
        )
        ter = load_terrain(tpath)
        assert ter is not None
        report.items.append(
            GateItem(
                name="terrain asset",
                threshold="a few hundred kB to ~1-2 MB",
                measured=(
                    f"{tpath.stat().st_size / 1024:.0f} kB; {len(ter.x)} vertices, "
                    f"{len(ter.tri)} triangles"
                ),
                passed=None,
            )
        )
        if "holes" in ter.meta:
            holes = ter.meta["holes"]
            report.items.append(
                GateItem(
                    name="terrain holes",
                    threshold="every grid point within the crop has a height (water filled flat)",
                    measured=(
                        f"{len(holes)} holes filled ("
                        + ", ".join(
                            f"{h['area_m2']} m² at ({h['x_m']:.0f}, {h['y_m']:.0f}) level "
                            f"{h['level_m']:.2f} m"
                            for h in holes
                        )
                        + f"); {ter.meta['unfilled_points']} points left without a height"
                    ),
                    passed=ter.meta["unfilled_points"] == 0,
                )
            )
        report.notes.append(f"Written {tpath}.")
    return report
