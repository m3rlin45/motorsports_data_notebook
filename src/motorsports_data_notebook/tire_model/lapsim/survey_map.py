"""The surveyed track's map asset (``data/track_outlines/<layout>.json``).

:func:`build_outline` turns the surveyed table (``data/lapsim/survey/
fuji_gp.csv``, :mod:`.survey`) into the small outline the package ships and
:mod:`motorsports_data_notebook.track_outline` reads: the edges, the outer
side of the paint and the kerbs, the paint and kerb strips, the pit lanes'
blend lines and the painted line across the track, simplified by
Douglas-Peucker to :data:`TOLERANCE_M` and stored as 1e-7 degree integers.
It reads the table alone, so the asset is remade from what is committed:
``just tire-lapsim survey-map``.
"""

from __future__ import annotations

import json
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import numpy as np

from ...track_outline import FORMAT, encode_path, outline_from_dict
from . import survey as sv
from .gates import GateItem, GateReport
from .survey_pit import PIT_OSM_WAY, PIT_OSM_WAY_VERSION, open_runs

#: Largest distance of a surveyed point from the simplified line.
TOLERANCE_M = 0.05
#: A painted line whose outer side was measured on fewer stations in a row
#: than this is left out; gaps up to ``PAINT_JOIN`` stations are bridged.
PAINT_MIN = 4
PAINT_JOIN = 6
#: Kerb runs shorter than this many stations are left out.
KERB_MIN = 3
#: The painted line across the track, measured on the LiDAR intensity
#: (``survey.build_mosaics``): the median intensity across the asphalt peaks
#: at s = -4.9 m (half height -5.1 to -4.6 m), 4.9 m before the registry's
#: lap gate; the grid's boxes lie on both sides of it.
SF_LINE_S_M = -4.9
SF_LABEL = "line across the track (painted)"
CREDIT = "Track outline: VIRTUAL SHIZUOKA 2019 LiDAR (c) Shizuoka Prefecture, CC BY 4.0, processed"

LAYOUT_ID = "fuji_gp"
NAME = "Fuji Speedway GP (surveyed)"


def default_asset_path(layout_id: str = LAYOUT_ID) -> Path:
    return Path(__file__).resolve().parents[2] / "data" / "track_outlines" / f"{layout_id}.json"


# ------------------------------------------------------------------ geometry


def simplify(x: np.ndarray, y: np.ndarray, tol: float) -> np.ndarray:
    """Indices kept by Douglas-Peucker on an open polyline (the ends kept)."""
    n = len(x)
    if n <= 2:
        return np.arange(n)
    keep = np.zeros(n, bool)
    keep[0] = keep[-1] = True
    stack = [(0, n - 1)]
    while stack:
        a, b = stack.pop()
        if b - a < 2:
            continue
        dx, dy = x[b] - x[a], y[b] - y[a]
        ll = dx * dx + dy * dy
        px, py = x[a + 1 : b] - x[a], y[a + 1 : b] - y[a]
        if ll < 1e-12:
            d = np.hypot(px, py)
        else:
            t = np.clip((px * dx + py * dy) / ll, 0.0, 1.0)
            d = np.hypot(px - t * dx, py - t * dy)
        k = int(np.argmax(d))
        if d[k] > tol:
            m = a + 1 + k
            keep[m] = True
            stack += [(a, m), (m, b)]
    return np.flatnonzero(keep)


def simplify_ring(x: np.ndarray, y: np.ndarray, tol: float) -> np.ndarray:
    """Indices kept on a closed ring (not repeating its first point): split
    at the first point and the one furthest from it."""
    far = int(np.argmax(np.hypot(x - x[0], y - y[0])))
    a = simplify(x[: far + 1], y[: far + 1], tol)
    xb, yb = np.r_[x[far:], x[:1]], np.r_[y[far:], y[:1]]
    b = simplify(xb, yb, tol) + far
    return np.unique(np.r_[a, b[b < len(x)]])


def max_departure(x: np.ndarray, y: np.ndarray, keep: np.ndarray, closed: bool) -> float:
    """Largest distance of the full line's points from the simplified one."""
    kx, ky = x[keep], y[keep]
    if closed:
        kx, ky = np.r_[kx, kx[:1]], np.r_[ky, ky[:1]]
    ax, ay, bx, by = kx[:-1], ky[:-1], kx[1:], ky[1:]
    dx, dy = bx - ax, by - ay
    ll = np.maximum(dx * dx + dy * dy, 1e-12)
    worst = 0.0
    for j in range(0, len(x), 500):
        px = x[j : j + 500, None]
        py = y[j : j + 500, None]
        t = np.clip(((px - ax) * dx + (py - ay) * dy) / ll, 0.0, 1.0)
        d = np.hypot(px - ax - t * dx, py - ay - t * dy).min(axis=1)
        worst = max(worst, float(d.max()))
    return worst


def _runs(mask: np.ndarray, join: int = 0, min_len: int = 1) -> list[tuple[int, int]]:
    """Runs of True in a closed series, gaps of up to ``join`` bridged,
    shorter than ``min_len`` dropped (stops may pass the length)."""
    mask = np.asarray(mask, bool).copy()
    n = len(mask)
    if join:
        for a, b in sv.runs(~mask):
            if b - a <= join and not (a == 0 and b >= n):
                mask[np.arange(a, b) % n] = True
    return [(a, b) for a, b in sv.runs(mask) if b - a >= min_len]


def _fill_closed(v: np.ndarray) -> np.ndarray:
    """NaNs of a closed series filled by linear interpolation."""
    ok = np.isfinite(v)
    if ok.all() or not ok.any():
        return v.copy()
    n = len(v)
    i = np.arange(n)
    return np.asarray(np.interp(i, i[ok], v[ok], period=n), dtype=np.float64)


def _running_median(v: np.ndarray, half: int) -> np.ndarray:
    out = np.empty_like(v)
    for i in range(len(v)):
        out[i] = np.nanmedian(v[max(0, i - half) : i + half + 1])
    return out


# ------------------------------------------------------------------ build


class _Frame:
    """The table's stations: centre line, edges and the outward normals."""

    def __init__(self, table: dict[str, np.ndarray]):
        self.t = table
        self.n = len(table["s_m"])
        self.length = float(table["s_m"][-1] + np.median(np.diff(table["s_m"])))
        if "heading_rad" in table:  # the reference line's own direction
            te, tn = np.cos(table["heading_rad"]), np.sin(table["heading_rad"])
        else:
            te, tn = sv.tangents_closed(table["x_m"], table["y_m"], 3)
        # outward normals: left of the driving direction, and right
        self.normal = {"left": (-tn, te), "right": (tn, -te)}
        self.edge = {
            "left": (table["left_x_m"], table["left_y_m"]),
            "right": (table["right_x_m"], table["right_y_m"]),
        }

    def out(self, side: str, idx: np.ndarray, extra: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        """Points ``extra`` m outward of ``side``'s edge at stations ``idx``."""
        ex, ey = self.edge[side]
        nx, ny = self.normal[side]
        return ex[idx] + nx[idx] * extra, ey[idx] + ny[idx] * extra

    def at_s(self, s: float) -> tuple[float, float, float, float, float, float]:
        """Centre, left normal and the edge offsets at arc length ``s``."""
        t = self.t
        ss = np.mod(s, self.length)

        def lerp(v: np.ndarray) -> float:
            return float(np.interp(ss, t["s_m"], v, period=self.length))

        nx, ny = self.normal["left"]
        a, b = lerp(nx), lerp(ny)
        k = np.hypot(a, b)
        return lerp(t["x_m"]), lerp(t["y_m"]), a / k, b / k, lerp(t["left_m"]), lerp(t["right_m"])


@dataclass(frozen=True)
class Strip:
    """A painted line (``kind`` "paint") or a kerb along ``side``'s edge:
    the stations ``idx`` (in order, wrapping round the lap) and its width
    outward of the edge there."""

    kind: str
    side: str
    idx: np.ndarray
    widths: np.ndarray


def strip_runs(table: dict[str, np.ndarray], frame: "_Frame | None" = None) -> list[Strip]:
    """The painted lines where their outer side was measured (gaps of up to
    :data:`PAINT_JOIN` stations bridged, the width smoothed within the run)
    and the kerbs (from the edge to the red's outer side), each side in
    turn."""
    f = frame or _Frame(table)
    t = table
    n = f.n
    out: list[Strip] = []
    for side in ("left", "right"):
        w = t[f"{side}_line_m"].astype(float)
        for a, b in _runs(np.isfinite(w), join=PAINT_JOIN, min_len=PAINT_MIN):
            idx = np.arange(a, b) % n
            ws = _running_median(_fill_closed(np.where(np.isfinite(w), w, np.nan))[idx], 3)
            out.append(Strip("paint", side, idx, ws))
    for side in ("left", "right"):
        k = t[f"{side}_kerb_m"].astype(float)
        extra = k - t[f"{side}_m"]
        ok = np.isfinite(extra) & (extra > 0.15)
        for a, b in _runs(ok, min_len=KERB_MIN):
            idx = np.arange(a, b) % n
            out.append(Strip("kerb", side, idx, _running_median(extra[idx], 2)))
    return out


def blend_runs(table: dict[str, np.ndarray], side: str) -> list[tuple[np.ndarray, np.ndarray]]:
    """The pit lanes' blend lines on ``side``: ``(stations, offset)`` per run
    of stations where the table gives the line (``<side>_blend_m``, metres
    from the centre line outward), at least two stations long. A table
    without the column had the line as its edge over each opening."""
    n = len(table["s_m"])
    blend = table.get(f"{side}_blend_m")
    if blend is None:
        return [
            (np.arange(a, b) % n, table[f"{side}_m"][np.arange(a, b) % n])
            for a, b in sv.runs(table[f"{side}_open"] > 0)
        ]
    out = []
    for a, b in sv.runs(np.isfinite(blend)):
        if b - a >= 2:
            idx = np.arange(a, b) % n
            out.append((idx, blend[idx]))
    return out


def _ring_doc(x: np.ndarray, y: np.ndarray, tol: float, stats: list[float]) -> dict[str, Any]:
    keep = simplify_ring(x, y, tol)
    stats.append(max_departure(x, y, keep, closed=True))
    lat, lon = sv.jpc_to_latlon(x[keep], y[keep])
    return encode_path(lat, lon)


def _strip_doc(
    inner: tuple[np.ndarray, np.ndarray],
    outer: tuple[np.ndarray, np.ndarray],
    tol: float,
    stats: list[float],
) -> dict[str, Any]:
    """A closed strip polygon: ``inner`` forward, ``outer`` back."""
    ki = simplify(*inner, tol)
    ko = simplify(*outer, tol)
    stats.append(max_departure(*inner, ki, closed=False))
    stats.append(max_departure(*outer, ko, closed=False))
    x = np.r_[inner[0][ki], outer[0][ko][::-1]]
    y = np.r_[inner[1][ki], outer[1][ko][::-1]]
    lat, lon = sv.jpc_to_latlon(x, y)
    return encode_path(lat, lon)


def _line_doc(x: np.ndarray, y: np.ndarray, tol: float, stats: list[float]) -> dict[str, Any]:
    keep = simplify(x, y, tol)
    stats.append(max_departure(x, y, keep, closed=False))
    lat, lon = sv.jpc_to_latlon(x[keep], y[keep])
    return encode_path(lat, lon)


def pit_lane_runs(pit: dict[str, np.ndarray]) -> list[np.ndarray]:
    """The stations of each run where the pit table gives the line between
    the fast lane and the working lane, at least two stations long."""
    return [np.arange(a, b) for a, b in open_runs(np.isfinite(pit["lane_line_m"])) if b - a >= 2]


def pit_normals(pit: dict[str, np.ndarray]) -> tuple[np.ndarray, np.ndarray]:
    """The pit lane's stations' unit normals, to the left."""
    from .survey_pit import tangents_open

    te, tn = tangents_open(pit["x_m"], pit["y_m"], 3)
    return -tn, te


def pit_line_ends(pit: dict[str, np.ndarray], i: int) -> tuple[np.ndarray, np.ndarray]:
    """A painted line across the pit lane at station ``i`` (``line_s_m``),
    edge to edge: ``(x, y)`` of its two ends, right then left."""
    nx, ny = pit_normals(pit)
    s = float(pit["line_s_m"][i])
    t = pit

    def at(v: np.ndarray) -> float:
        return float(np.interp(s, t["s_m"], v))

    cx, cy, ax, ay = at(t["x_m"]), at(t["y_m"]), at(nx), at(ny)
    k = float(np.hypot(ax, ay))
    ax, ay = ax / k, ay / k
    lm, rm = at(t["left_m"]), at(t["right_m"])
    return np.array([cx - ax * rm, cx + ax * lm]), np.array([cy - ay * rm, cy + ay * lm])


def build_pit_features(
    pit: dict[str, np.ndarray], tolerance_m: float, stats: list[float]
) -> dict[str, Any]:
    """The pit lane's part of the outline: its edges as open lines in the
    driving direction (they start and end on the track's right edge, the
    left one along it across each mouth), the line between the fast lane
    and the working lane, the lines across the lane and the joins."""
    from .survey_pit import LINE_NAMES

    nx, ny = pit_normals(pit)
    feats: dict[str, Any] = {
        "edge_left": _line_doc(pit["left_x_m"], pit["left_y_m"], tolerance_m, stats),
        "edge_right": _line_doc(pit["right_x_m"], pit["right_y_m"], tolerance_m, stats),
    }
    lane = []
    for idx in pit_lane_runs(pit):
        off = -pit["lane_line_m"][idx]
        lane.append(
            _line_doc(
                pit["x_m"][idx] + nx[idx] * off, pit["y_m"][idx] + ny[idx] * off, tolerance_m, stats
            )
        )
    feats["lane_line"] = lane
    lines = []
    for i in np.flatnonzero(pit["line_kind"] > 0):
        x, y = pit_line_ends(pit, int(i))
        lat, lon = sv.jpc_to_latlon(x, y)
        kind = int(pit["line_kind"][i])
        lines.append(
            {
                "kind": kind,
                "label": LINE_NAMES[kind],
                "s_m": round(float(pit["line_s_m"][i]), 2),
                "path": encode_path(lat, lon),
            }
        )
    feats["lines"] = lines
    feats["joins"] = pit_joins(pit)
    feats["length_m"] = round(float(pit["s_m"][-1]), 2)
    return feats


def pit_joins(pit: dict[str, np.ndarray]) -> list[dict[str, Any]]:
    """Where the pit lane meets the track, from its table: per mouth the
    lane's stations whose left edge is the track's right edge and the
    track's arc lengths there."""
    out = []
    names = iter(("entry", "exit"))
    for a, b in open_runs(pit["left_join"] > 0):
        js = pit["join_track_s_m"][a:b]
        out.append(
            {
                "name": next(names, "join"),
                "s_from_m": round(float(pit["s_m"][a]), 2),
                "s_to_m": round(float(pit["s_m"][b - 1]), 2),
                "track_s_from_m": round(float(js[0]), 2),
                "track_s_to_m": round(float(js[-1]), 2),
            }
        )
    return out


def build_outline(
    table: dict[str, np.ndarray],
    *,
    tolerance_m: float = TOLERANCE_M,
    pit: dict[str, np.ndarray] | None = None,
) -> dict[str, Any]:
    """The outline document (JSON-ready) of a surveyed table (and, with
    ``pit``, of the pit lane's table)."""
    from ...tire_etl.layouts import VENUES

    f = _Frame(table)
    t = table
    n = f.n
    stats: list[float] = []
    feats: dict[str, Any] = {}

    for side in ("left", "right"):
        ex, ey = f.edge[side]
        feats[f"edge_{side}"] = _ring_doc(ex, ey, tolerance_m, stats)

    paint: list[dict[str, Any]] = []
    kerbs: list[dict[str, Any]] = []
    extra = {"left": np.zeros(n), "right": np.zeros(n)}
    for strip in strip_runs(table, f):
        w = strip.widths
        doc = _strip_doc(
            f.out(strip.side, strip.idx, 0 * w), f.out(strip.side, strip.idx, w), tolerance_m, stats
        )
        (paint if strip.kind == "paint" else kerbs).append(doc)
        have = extra[strip.side]
        have[strip.idx] = np.maximum(have[strip.idx], w)

    # the limit: the table's (its definition in the table's header), else
    # the outer side of the paint or the kerb, else the edge
    for side in ("left", "right"):
        if f"{side}_limit_m" in t:
            extra[side] = np.maximum(t[f"{side}_limit_m"] - t[f"{side}_m"], 0.0)
        lx, ly = f.out(side, np.arange(n), extra[side])
        feats[f"limit_{side}"] = _ring_doc(lx, ly, tolerance_m, stats)

    # the pit lanes' blend lines over a flagged opening (a marking on the
    # track: the asphalt beyond it is track, the edge is outside it)
    openings = []
    for side in ("left", "right"):
        for idx, off in blend_runs(t, side):
            ex, ey = f.out(side, idx, off - t[f"{side}_m"][idx])
            keep = simplify(ex, ey, tolerance_m)
            stats.append(max_departure(ex, ey, keep, closed=False))
            lat, lon = sv.jpc_to_latlon(ex[keep], ey[keep])
            openings.append(
                {
                    "side": side,
                    "s_from_m": round(float(t["s_m"][idx[0]]), 1),
                    "s_to_m": round(float(t["s_m"][idx[-1]]), 1),
                    "path": encode_path(lat, lon),
                }
            )

    # the painted line across the track
    cx, cy, nx, ny, lm, rm = f.at_s(SF_LINE_S_M)
    sx = np.array([cx - nx * rm, cx + nx * lm])
    sy = np.array([cy - ny * rm, cy + ny * lm])
    slat, slon = sv.jpc_to_latlon(sx, sy)

    feats["paint"] = paint
    feats["kerbs"] = kerbs
    feats["openings"] = openings
    feats["sf_line"] = {"label": SF_LABEL, "s_m": SF_LINE_S_M, "path": encode_path(slat, slon)}
    if pit is not None:
        feats["pit_lane"] = build_pit_features(pit, tolerance_m, stats)

    venue = VENUES["fuji"]
    gate = venue.gates[venue.layout(LAYOUT_ID).sf_gate]
    bridged = []
    for side in ("left", "right"):
        for a, b in sv.runs(t[f"{side}_bridged"] > 0):
            bridged.append(
                {
                    "side": side,
                    "s_from_m": round(float(t["s_m"][a % n]), 1),
                    "s_to_m": round(float(t["s_m"][(b - 1) % n]), 1),
                }
            )
    return {
        "format": FORMAT,
        "layout_id": LAYOUT_ID,
        "name": NAME,
        "credit": CREDIT,
        "attribution": sv.ATTRIBUTION
        + (
            f" The pit lane's seed: OpenStreetMap way {PIT_OSM_WAY} v{PIT_OSM_WAY_VERSION}, "
            "(c) OpenStreetMap contributors, ODbL; no OSM coordinate is in this outline."
            if pit is not None
            else ""
        )
        + " This outline: the table's edges, the painted line's outer side where measured, "
        "the kerbs and the pit lanes' blend lines"
        + (
            ", and the pit lane's edges and lines (data/lapsim/survey/fuji_gp_pit.csv)"
            if pit is not None
            else ""
        )
        + f", simplified to {tolerance_m:.2f} m "
        "(src/motorsports_data_notebook/tire_model/lapsim/survey_map.py).",
        "gate": {"lat": gate.lat, "lon": gate.lon, "source": "tire_etl.layouts (lap gate)"},
        "meta": {
            "source": "data/lapsim/survey/fuji_gp.csv",
            "survey_flown": "2020-01-04/05",
            "lap_m": round(f.length, 1),
            "tolerance_m": tolerance_m,
            "max_departure_m": round(max(stats), 3),
            "coordinates": "JGD2011 latitude/longitude, delta-encoded integers of 1e-7 degree",
            "edges": "inner side of the painted line (or kerb, grass, wall base)",
            "limits": "the table's track limits (left_limit_m, right_limit_m): "
            + sv.LIMIT_DEFINITION,
            "bridged": bridged,
        },
        "features": feats,
    }


def write_outline(doc: dict[str, Any], path: Path | None = None) -> Path:
    path = Path(path) if path is not None else default_asset_path(doc["layout_id"])
    path.parent.mkdir(parents=True, exist_ok=True)
    text = json.dumps(doc, ensure_ascii=False, separators=(",", ":"))
    path.write_text(text + "\n", encoding="utf-8")
    return path


def read_pit(table_path: Path | None) -> dict[str, np.ndarray] | None:
    """The pit lane's table beside the track's (``<table>_pit.csv``), or
    None where there is none."""
    base = Path(table_path) if table_path else sv.default_table_path()
    path = base.with_name(base.stem + "_pit.csv")
    return sv.read_table(path) if path.exists() else None


def run_survey_map(table_path: Path | None = None, out: Path | None = None) -> GateReport:
    """Build and write the asset; the report lists what is in it."""
    table = sv.read_table(Path(table_path) if table_path else sv.default_table_path())
    doc = build_outline(table, pit=read_pit(table_path))
    path = write_outline(doc, out)
    outline = outline_from_dict(json.loads(path.read_text(encoding="utf-8")))
    size = path.stat().st_size
    f = doc["features"]
    n_pts = sum(len(f[k]["lat"]) for k in ("edge_left", "edge_right", "limit_left", "limit_right"))
    n_pts += sum(len(p["lat"]) for p in f["paint"] + f["kerbs"])
    report = GateReport(gate="SM", title="Fuji GP map outline from the survey table")
    report.items.append(
        GateItem(
            name="simplification",
            threshold=f"≤ {TOLERANCE_M:.2f} m from every surveyed point",
            measured=f"{doc['meta']['max_departure_m']:.3f} m; {n_pts} points",
            passed=doc["meta"]["max_departure_m"] <= TOLERANCE_M + 1e-9,
        )
    )
    report.items.append(
        GateItem(
            name="asset size",
            threshold="a few tens of kB",
            measured=f"{size / 1024:.1f} kB",
            passed=None,
        )
    )
    report.notes.append(
        f"Written {path}: {len(outline.paint)} paint strips, {len(outline.kerbs)} kerbs, "
        f"{len(outline.openings)} openings, the line across the track at s {SF_LINE_S_M} m"
        + (
            f"; the pit lane ({outline.pit.length_m:.0f} m, {len(outline.pit.lines)} lines "
            "across it)."
            if outline.pit is not None
            else "."
        )
    )
    return report
