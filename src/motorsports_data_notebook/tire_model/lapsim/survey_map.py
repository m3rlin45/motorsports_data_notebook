"""The surveyed tracks' map assets (``data/track_outlines/<layout>.json``).

:func:`build_outline` turns a surveyed table (``data/lapsim/survey/*.csv``)
into the small outline the package ships and
:mod:`motorsports_data_notebook.track_outline` reads: the edges, the outer
side of the paint and the kerbs, the paint and kerb strips, the pit lanes'
blend lines and the painted line across the track, simplified by
Douglas-Peucker to :data:`TOLERANCE_M` and stored as 1e-7 degree integers.
What differs between the circuits (the plane, the sources' attribution and
credit, the line across the track, the texts) is a :class:`Circuit`
(:data:`CIRCUITS`). It reads the table alone (and the pit lane's beside it,
where there is one), so the asset is remade from what is committed:
``just tire-lapsim survey-map [LAYOUT]``.
"""

from __future__ import annotations

import json
import re
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import numpy as np

from ...track_outline import FORMAT, encode_path, outline_from_dict
from . import survey as sv
from .gates import GateItem, GateReport
from .survey_motegi import ATTRIBUTION as MOTEGI_ATTRIBUTION
from .survey_motegi import PLANE as MOTEGI_PLANE
from .survey_okayama import ATTRIBUTION as OKAYAMA_ATTRIBUTION
from .survey_pit import PIT_OSM_WAY, PIT_OSM_WAY_VERSION, open_runs
from .survey_sodegaura import ATTRIBUTION as SODEGAURA_ATTRIBUTION
from .survey_sodegaura import PLANE as SODEGAURA_PLANE
from .survey_suzuka import ATTRIBUTION as SUZUKA_ATTRIBUTION
from .survey_suzuka import PLANE as SUZUKA_PLANE
from .survey_tsukuba import ATTRIBUTION as TSUKUBA_ATTRIBUTION
from .survey_tsukuba import PLANE as TSUKUBA_PLANE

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

#: GSI's credit as the Okayama survey's README words it (its heights).
GSI_CREDIT = (
    "出典：国土地理院ウェブサイト, "
    "地理院タイル（標高タイル（基盤地図情報数値標高モデル））を加工して作成"
)
GSI_KERB_NOTE = "visible kerb footprints traced from GSI seamless imagery with unresolved profile type and height"
GSI_PAINT_NOTE = (
    "painted edge widths are unresolved, with an assumed allowance at limits away from kerbs"
)
_OKAYAMA_IBOX = "Okayama iBox (c) Okayama Prefecture (岡山県), CC BY 4.0, processed"


@dataclass(frozen=True)
class Circuit:
    """What the assets of one surveyed circuit take from it: the layout
    (``tire_etl.layouts``), the table's plane rectangular system, the
    sources' attribution and the figures' credit lines, the painted line
    across the track (its arc length on the table and its label) and the
    texts of the assets' ``meta``. ``pit_seed`` is the pit lane's seed
    as the attribution names it, or None to read it from the pit lane's
    table's first line (:func:`pit_seed_of`)."""

    layout_id: str
    venue: str
    name: str
    title: str
    plane: tuple[float, float]
    table: str
    attribution: str
    credit: str
    credit_3d: str
    terrain_credit: str
    sf_s_m: float
    sf_label: str
    survey_flown: str
    edges: str
    limits: str
    contents: str
    heights: str
    report: str
    pit_seed: str | None = None
    #: What the outline and the 3D track say of the painted edge line's width
    #: where none is measured (None: as Fuji's, no statement).
    paint_note: str | None = None
    kerbs_from_gsi: bool = False


FUJI = Circuit(
    layout_id=LAYOUT_ID,
    venue="fuji",
    name=NAME,
    title="Fuji GP",
    plane=sv.PLANE_VIII,
    table="fuji_gp.csv",
    attribution=sv.ATTRIBUTION,
    credit=CREDIT,
    credit_3d=(
        "Track and terrain: VIRTUAL SHIZUOKA 2019 LiDAR (c) Shizuoka Prefecture, CC BY 4.0, "
        "processed"
    ),
    terrain_credit=(
        "Terrain: VIRTUAL SHIZUOKA 2019 LiDAR ground model (c) Shizuoka Prefecture, CC BY 4.0, "
        "processed"
    ),
    sf_s_m=SF_LINE_S_M,
    sf_label=SF_LABEL,
    survey_flown="2020-01-04/05",
    edges="inner side of the painted line (or kerb, grass, wall base)",
    limits="the table's track limits (left_limit_m, right_limit_m): " + sv.LIMIT_DEFINITION,
    contents="the table's edges, the painted line's outer side where measured, the kerbs and "
    "the pit lanes' blend lines",
    heights="m, JGD2011 vertical (the LiDAR's orthometric heights)",
    report="",
    pit_seed=f"OpenStreetMap way {PIT_OSM_WAY} v{PIT_OSM_WAY_VERSION}, (c) OpenStreetMap "
    "contributors, ODbL",
)

#: Okayama: the painted control line is s = 0 of the table (its README).
OKAYAMA_PAINT = (
    "the painted line's width is not measured at Okayama (the 0.25 m photo does not resolve "
    "it): no painted line is drawn, and the limits take 0.26 m of paint everywhere (Fuji's "
    "median, assumed; *_limit_assumed 1)"
)
OKAYAMA = Circuit(
    layout_id="okayama_gp",
    venue="okayama",
    name="Okayama International Circuit (surveyed)",
    title="Okayama International Circuit",
    plane=sv.PLANE_V,
    table="okayama_gp.csv",
    attribution=OKAYAMA_ATTRIBUTION,
    credit=f"Track outline: {_OKAYAMA_IBOX}; heights: {GSI_CREDIT}",
    credit_3d=f"Track: {_OKAYAMA_IBOX}; heights: {GSI_CREDIT}",
    terrain_credit=f"Terrain: {GSI_CREDIT}",
    sf_s_m=0.0,
    sf_label="control line (painted)",
    survey_flown="unknown (the iBox dataset joins projects of fiscal 2018-2024; GSI's tiles "
    "carry no date per area)",
    edges="inner side of the painted line or kerb, read on the Okayama iBox 0.25 m orthophoto",
    limits="the table's track limits (left_limit_m, right_limit_m): the outer side of the "
    "painted edge line, its width assumed 0.26 m everywhere (not measured here; "
    "*_limit_assumed 1), or, where a kerb borders the line, the kerb's outer side as the photo "
    "shows it (type kerb); in the pit exit's opening the asphalt's physical edge plus the line "
    "(type merge); across the lane's mouth the taper closing the edge (type mouth)",
    contents="the table's edges and limits, the kerbs and the pit exit's blend line (no painted "
    "line: its width is not measured here)",
    heights="m, GSI's heights as served since 2026-03-31 (the 2024 revision: 測地成果2024, "
    "ジオイド2024), from its 1 m model (dem1a)",
    report="O",
    paint_note=OKAYAMA_PAINT,
)

_SODEGAURA_PHOTO = (
    "出典：国土地理院ウェブサイト, 地理院タイル（全国最新写真（シームレス））を加工して作成"
)
SODEGAURA = Circuit(
    layout_id="sodegaura",
    venue="sodegaura",
    name="Sodegaura Forest Raceway (surveyed)",
    title="Sodegaura Forest Raceway",
    plane=SODEGAURA_PLANE,
    table="sodegaura.csv",
    attribution=SODEGAURA_ATTRIBUTION,
    credit=f"Track outline: {_SODEGAURA_PHOTO}; heights: {GSI_CREDIT}",
    credit_3d=f"Track: {_SODEGAURA_PHOTO}; heights: {GSI_CREDIT}",
    terrain_credit=f"Terrain: {GSI_CREDIT}",
    sf_s_m=0.0,
    sf_label="B2 timing gate (approximate)",
    survey_flown="June 2024 (GSI seamless orthophoto); elevation survey date unverified",
    edges="course marking, kerb or asphalt-verge transition traced on GSI's seamless orthophoto "
    "(zoom 18); edges are interpolated at interruptions flagged in the table",
    limits="nominal display limits (left_limit_m, right_limit_m), the edge plus an assumed "
    "0.26 m of paint",
    contents="the table's edges and limits, with a marker across the road at the B2 timing gate",
    heights="m, GSI's 2024 height revision (測地成果2024, ジオイド2024), from its 1 m model (dem1a)",
    report="S",
    paint_note="painted edge widths are unresolved; every displayed limit assumes 0.26 m of paint",
    kerbs_from_gsi=True,
)

SUZUKA = Circuit(
    layout_id="suzuka_full",
    venue="suzuka",
    name="Suzuka Circuit (surveyed)",
    title="Suzuka Circuit",
    plane=SUZUKA_PLANE,
    table="suzuka_full.csv",
    attribution=SUZUKA_ATTRIBUTION,
    credit="Track outline: GSI seamless aerial imagery (October–December 2023), processed",
    credit_3d=f"Track: GSI imagery; heights: {GSI_CREDIT}; elevated road: fitted GPS heights",
    terrain_credit=f"Terrain: {GSI_CREDIT}",
    sf_s_m=0.0,
    sf_label="B2 timing gate (approximate)",
    survey_flown="October–December 2023 (GSI seamless imagery); elevation survey date unverified",
    edges="course marking, kerb or asphalt-verge transition traced on GSI's seamless imagery; "
    "edges obscured by the crossover deck are estimated",
    limits="nominal display limits with an assumed paint allowance",
    contents="the table's edges and limits, with a marker across the road at the B2 timing gate",
    heights="m, GSI's 2024 height revision (測地成果2024, ジオイド2024), from its bare-earth "
    "5 m model (DEM5A); on elevated road, fitted GPS heights with bank interpolated along the lap",
    report="Z",
    paint_note="painted edge widths are unresolved; nominal paint allowance is an estimate",
    kerbs_from_gsi=True,
)

MOTEGI = Circuit(
    layout_id="motegi_full",
    venue="motegi",
    name="Mobility Resort Motegi (surveyed)",
    title="Mobility Resort Motegi",
    plane=MOTEGI_PLANE,
    table="motegi_full.csv",
    attribution=MOTEGI_ATTRIBUTION,
    credit="Track outline: GSI seamless aerial imagery (May–July 2022), processed",
    credit_3d=f"Track: GSI imagery; heights: {GSI_CREDIT}",
    terrain_credit=f"Terrain: {GSI_CREDIT}",
    sf_s_m=0.0,
    sf_label="B2 timing gate (approximate)",
    survey_flown="May–July 2022 (GSI seamless imagery); elevation survey date unverified",
    edges="course marking, kerb or asphalt-verge transition traced on GSI's seamless imagery; "
    "edges obscured at the two oval underpasses are estimated",
    limits="nominal display limits, each edge plus an assumed 0.26 m of paint",
    contents="the full road course's edges and limits, with a marker at the B2 timing gate",
    heights="m, GSI's 2024 height revision (測地成果2024, ジオイド2024), from its bare-earth "
    "5 m model (DEM5A); height and bank are fitted through the two oval underpasses",
    report="M",
    paint_note="painted edge widths are unresolved; every displayed limit assumes 0.26 m of paint",
    kerbs_from_gsi=True,
)

TSUKUBA = Circuit(
    layout_id="tsukuba_2000",
    venue="tsukuba_2000",
    name="Tsukuba Circuit Course 2000 (surveyed)",
    title="Tsukuba Circuit Course 2000",
    plane=TSUKUBA_PLANE,
    table="tsukuba_2000.csv",
    attribution=TSUKUBA_ATTRIBUTION,
    credit="Track outline: GSI seamless aerial imagery (May 2021), processed",
    credit_3d=f"Track: GSI imagery; heights: {GSI_CREDIT}",
    terrain_credit=f"Terrain: {GSI_CREDIT}",
    sf_s_m=0.0,
    sf_label="B2 timing gate (approximate)",
    survey_flown="May 2021 (GSI seamless imagery); elevation survey date unverified",
    edges="course marking, kerb or asphalt-verge transition traced on GSI's seamless imagery; "
    "obscured edges are estimated",
    limits="nominal display limits, each edge plus an assumed 0.26 m of paint",
    contents="the Course 2000 car layout's edges and limits, with a marker at the B2 timing gate",
    heights="m, GSI's 2024 height revision (測地成果2024, ジオイド2024), from its bare-earth "
    "5 m model (DEM5A); height and bank are fitted along the road",
    report="T",
    paint_note="painted edge widths are unresolved; every displayed limit assumes 0.26 m of paint",
    kerbs_from_gsi=True,
)

#: The circuits by layout id; the first is the default.
CIRCUITS = {c.layout_id: c for c in (FUJI, OKAYAMA, SODEGAURA, SUZUKA, MOTEGI, TSUKUBA)}

#: Half-length of each branch used to resolve ambiguous plan positions at the crossover.
CROSSING_HALF_M = 40.0


def crossing_stations(table: dict[str, np.ndarray]) -> tuple[float, float]:
    """Stations of Suzuka's two perpendicular centre-line passes (lower, upper)."""
    s = table["s_m"]
    p = np.column_stack([table["x_m"], table["y_m"]])
    v = np.diff(p, axis=0)
    # Restrict intersection checks to the neighbourhood of each pass.
    i = np.flatnonzero((s[:-1] > 2400) & (s[:-1] < 2650))
    j = np.flatnonzero((s[:-1] > 4750) & (s[:-1] < 5000))
    a, b = v[i, None], v[None, j]
    offset = p[None, j] - p[i, None]
    det = a[..., 0] * b[..., 1] - a[..., 1] * b[..., 0]
    with np.errstate(divide="ignore", invalid="ignore"):
        t = (offset[..., 0] * b[..., 1] - offset[..., 1] * b[..., 0]) / det
        u = (offset[..., 0] * a[..., 1] - offset[..., 1] * a[..., 0]) / det
    r, c = np.where((0 <= t) & (t < 1) & (0 <= u) & (u < 1))
    if r.size != 1:
        raise ValueError(
            f"Expected one centre-line intersection at Suzuka's crossover, got {r.size}"
        )
    k, m = i[r[0]], j[c[0]]
    return (
        float(s[k] + t[r[0], c[0]] * (s[k + 1] - s[k])),
        float(s[m] + u[r[0], c[0]] * (s[m + 1] - s[m])),
    )


def circuit(layout_id: "str | Circuit" = LAYOUT_ID) -> Circuit:
    """The :class:`Circuit` of a layout id."""
    if isinstance(layout_id, Circuit):
        return layout_id
    try:
        return CIRCUITS[str(layout_id)]
    except KeyError:
        raise KeyError(f"no surveyed circuit {layout_id!r} (have {sorted(CIRCUITS)})") from None


_circuit = circuit


def default_table_path(layout_id: "str | Circuit" = LAYOUT_ID) -> Path:
    """The committed survey table of a layout (``data/lapsim/survey/``)."""
    return sv.default_table_path().with_name(circuit(layout_id).table)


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


def strip_runs(
    table: dict[str, np.ndarray],
    frame: "_Frame | None" = None,
    *,
    kerbs_from_gsi: bool = False,
) -> list[Strip]:
    """The painted lines where their outer side was measured (gaps of up to
    :data:`PAINT_JOIN` stations bridged, the width smoothed within the run)
    and the kerbs (from the edge to the visible footprint's outer side),
    each side in turn. Use the fitted GSI footprint widths as supplied.
    The Fuji and Okayama tables are smoothed within each kerb run."""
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
            widths = extra[idx] if kerbs_from_gsi else _running_median(extra[idx], 2)
            out.append(Strip("kerb", side, idx, widths))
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


def _ring_doc(
    x: np.ndarray,
    y: np.ndarray,
    tol: float,
    stats: list[float],
    plane: tuple[float, float] = sv.PLANE_VIII,
) -> dict[str, Any]:
    keep = simplify_ring(x, y, tol)
    stats.append(max_departure(x, y, keep, closed=True))
    lat, lon = sv.jpc_to_latlon(x[keep], y[keep], plane)
    return encode_path(lat, lon)


def _strip_doc(
    inner: tuple[np.ndarray, np.ndarray],
    outer: tuple[np.ndarray, np.ndarray],
    tol: float,
    stats: list[float],
    plane: tuple[float, float] = sv.PLANE_VIII,
) -> dict[str, Any]:
    """A closed strip polygon: ``inner`` forward, ``outer`` back."""
    ki = simplify(*inner, tol)
    ko = simplify(*outer, tol)
    stats.append(max_departure(*inner, ki, closed=False))
    stats.append(max_departure(*outer, ko, closed=False))
    x = np.r_[inner[0][ki], outer[0][ko][::-1]]
    y = np.r_[inner[1][ki], outer[1][ko][::-1]]
    lat, lon = sv.jpc_to_latlon(x, y, plane)
    return encode_path(lat, lon)


def _line_doc(
    x: np.ndarray,
    y: np.ndarray,
    tol: float,
    stats: list[float],
    plane: tuple[float, float] = sv.PLANE_VIII,
) -> dict[str, Any]:
    keep = simplify(x, y, tol)
    stats.append(max_departure(x, y, keep, closed=False))
    lat, lon = sv.jpc_to_latlon(x[keep], y[keep], plane)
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
    pit: dict[str, np.ndarray],
    tolerance_m: float,
    stats: list[float],
    plane: tuple[float, float] = sv.PLANE_VIII,
) -> dict[str, Any]:
    """The pit lane's part of the outline: its edges as open lines in the
    driving direction (they start and end on the track's right edge, the
    left one along it across each mouth), the line between the fast lane
    and the working lane, the lines across the lane and the joins."""
    from .survey_pit import LINE_NAMES

    nx, ny = pit_normals(pit)
    feats: dict[str, Any] = {
        "edge_left": _line_doc(pit["left_x_m"], pit["left_y_m"], tolerance_m, stats, plane),
        "edge_right": _line_doc(pit["right_x_m"], pit["right_y_m"], tolerance_m, stats, plane),
    }
    lane = []
    for idx in pit_lane_runs(pit):
        off = -pit["lane_line_m"][idx]
        lane.append(
            _line_doc(
                pit["x_m"][idx] + nx[idx] * off,
                pit["y_m"][idx] + ny[idx] * off,
                tolerance_m,
                stats,
                plane,
            )
        )
    feats["lane_line"] = lane
    lines = []
    for i in np.flatnonzero(pit["line_kind"] > 0):
        x, y = pit_line_ends(pit, int(i))
        lat, lon = sv.jpc_to_latlon(x, y, plane)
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


def pit_seed_sentence(seed: str | None, what: str) -> str:
    """The attribution's sentence on the pit lane's seed (none without one)."""
    if not seed:
        return ""
    return f" The pit lane's seed: {seed}; no OSM coordinate is in this {what}."


def build_outline(
    table: dict[str, np.ndarray],
    *,
    tolerance_m: float = TOLERANCE_M,
    pit: dict[str, np.ndarray] | None = None,
    circuit: "str | Circuit" = LAYOUT_ID,
    pit_seed: str | None = None,
) -> dict[str, Any]:
    """The outline document (JSON-ready) of a surveyed table (and, with
    ``pit``, of the pit lane's table) of ``circuit`` (a layout id of
    :data:`CIRCUITS`). ``pit_seed`` names the pit lane's seed where the
    circuit does not (:func:`pit_seed_of`)."""
    from ...tire_etl.layouts import VENUES

    c = _circuit(circuit)
    plane = c.plane
    f = _Frame(table)
    t = table
    n = f.n
    stats: list[float] = []
    feats: dict[str, Any] = {}

    for side in ("left", "right"):
        ex, ey = f.edge[side]
        feats[f"edge_{side}"] = _ring_doc(ex, ey, tolerance_m, stats, plane)

    paint: list[dict[str, Any]] = []
    kerbs: list[dict[str, Any]] = []
    extra = {"left": np.zeros(n), "right": np.zeros(n)}
    for strip in strip_runs(table, f, kerbs_from_gsi=c.kerbs_from_gsi):
        w = strip.widths
        doc = _strip_doc(
            f.out(strip.side, strip.idx, 0 * w),
            f.out(strip.side, strip.idx, w),
            tolerance_m,
            stats,
            plane,
        )
        (paint if strip.kind == "paint" else kerbs).append(doc)
        have = extra[strip.side]
        have[strip.idx] = np.maximum(have[strip.idx], w)

    # the limit: the table's (its definition in the table's header), else
    # the outer side of the paint or the kerb, else the edge
    limits = {}
    for side in ("left", "right"):
        if f"{side}_limit_m" in t:
            extra[side] = np.maximum(t[f"{side}_limit_m"] - t[f"{side}_m"], 0.0)
        lx, ly = f.out(side, np.arange(n), extra[side])
        limits[side] = (lx, ly)
        feats[f"limit_{side}"] = _ring_doc(lx, ly, tolerance_m, stats, plane)

    if c.layout_id == SUZUKA.layout_id:
        cross_s = crossing_stations(t)
        s = t["s_m"]
        lat, lon = sv.jpc_to_latlon(
            np.interp(cross_s[0], s, t["x_m"]), np.interp(cross_s[0], s, t["y_m"]), plane
        )
        branches = []
        for st in cross_s:
            local = np.abs(s - st) <= CROSSING_HALF_M
            branch = {}
            for kind, sides in (("edge", f.edge), ("limit", limits)):
                for side, (x, y) in sides.items():
                    branch[f"{kind}_{side}"] = _line_doc(
                        x[local], y[local], tolerance_m, stats, plane
                    )
            branches.append(branch)
        feats["crossing"] = {
            "centre": [float(lat), float(lon)],
            "radius_m": 25.0,
            "branches": branches,
        }

    # the pit lanes' blend lines over a flagged opening (a marking on the
    # track: the asphalt beyond it is track, the edge is outside it)
    openings = []
    for side in ("left", "right"):
        for idx, off in blend_runs(t, side):
            ex, ey = f.out(side, idx, off - t[f"{side}_m"][idx])
            keep = simplify(ex, ey, tolerance_m)
            stats.append(max_departure(ex, ey, keep, closed=False))
            lat, lon = sv.jpc_to_latlon(ex[keep], ey[keep], plane)
            openings.append(
                {
                    "side": side,
                    "s_from_m": round(float(t["s_m"][idx[0]]), 1),
                    "s_to_m": round(float(t["s_m"][idx[-1]]), 1),
                    "path": encode_path(lat, lon),
                }
            )

    # the painted line across the track
    cx, cy, nx, ny, lm, rm = f.at_s(c.sf_s_m)
    sx = np.array([cx - nx * rm, cx + nx * lm])
    sy = np.array([cy - ny * rm, cy + ny * lm])
    slat, slon = sv.jpc_to_latlon(sx, sy, plane)

    feats["paint"] = paint
    feats["kerbs"] = kerbs
    feats["openings"] = openings
    feats["sf_line"] = {"label": c.sf_label, "s_m": c.sf_s_m, "path": encode_path(slat, slon)}
    pit_description = ""
    if pit is not None:
        pit_features = build_pit_features(pit, tolerance_m, stats, plane)
        feats["pit_lane"] = pit_features
        markings = " and lines" if pit_features["lane_line"] or pit_features["lines"] else ""
        pit_name = c.table.replace(".csv", "_pit.csv")
        pit_description = f", and the pit lane's edges{markings} (data/lapsim/survey/{pit_name})"

    venue = VENUES[c.venue]
    gate = venue.gates[venue.layout(c.layout_id).sf_gate]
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
    meta: dict[str, Any] = {
        "source": f"data/lapsim/survey/{c.table}",
        "survey_flown": c.survey_flown,
        "lap_m": round(f.length, 1),
        "tolerance_m": tolerance_m,
        "max_departure_m": round(max(stats), 3),
        "coordinates": "JGD2011 latitude/longitude, delta-encoded integers of 1e-7 degree",
        "edges": c.edges,
        "limits": c.limits,
        "bridged": bridged,
    }
    if c.paint_note:
        meta["paint"] = c.paint_note
    contents = c.contents
    if c.kerbs_from_gsi and kerbs:
        meta["kerbs"] = GSI_KERB_NOTE
        meta["paint"] = GSI_PAINT_NOTE
        meta["limits"] = (
            "the outer kerb edge where mapped, with an assumed paint allowance elsewhere"
        )
        contents += ", and visible kerb footprints traced from GSI seamless imagery"
    return {
        "format": FORMAT,
        "layout_id": c.layout_id,
        "name": c.name,
        "credit": c.credit,
        "attribution": c.attribution
        + (pit_seed_sentence(c.pit_seed or pit_seed, "outline") if pit is not None else "")
        + f" This outline: {contents}"
        + pit_description
        + f", simplified to {tolerance_m:.2f} m "
        "(src/motorsports_data_notebook/tire_model/lapsim/survey_map.py).",
        "gate": {"lat": gate.lat, "lon": gate.lon, "source": "tire_etl.layouts (lap gate)"},
        "meta": meta,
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
    path = pit_path(table_path)
    return sv.read_table(path) if path.exists() else None


def pit_path(table_path: Path | None) -> Path:
    """Where the pit lane's table beside a track's table is."""
    base = Path(table_path) if table_path else sv.default_table_path()
    return base.with_name(base.stem + "_pit.csv")


_SEED = re.compile(r"Seed line for the search only: (.+?); no OSM coordinate is in this table")


def pit_seed_of(table_path: Path | None) -> str | None:
    """The pit lane's seed as its table's attribution (its first line) names
    it, or that whole line where it names none in those words. No separate
    seed credit is needed when the pit lane shares the track's attribution."""
    path = pit_path(table_path)
    if not path.exists():
        return None
    with path.open(encoding="utf-8") as fh:
        first = fh.readline().lstrip("#").strip()
    found = _SEED.search(first)
    if found:
        return found.group(1)
    track_path = Path(table_path) if table_path else sv.default_table_path()
    if track_path.exists():
        with track_path.open(encoding="utf-8") as fh:
            if first == fh.readline().lstrip("#").strip():
                return None
    return f"as its table's attribution says: {first}"


def run_survey_map(
    table_path: Path | None = None, out: Path | None = None, layout: str = LAYOUT_ID
) -> GateReport:
    """Build and write the asset of ``layout`` (a layout id of
    :data:`CIRCUITS`) from its table (and its pit lane's beside it, where
    there is one); the report lists what is in it."""
    c = circuit(layout)
    table_path = Path(table_path) if table_path else default_table_path(c)
    table = sv.read_table(table_path)
    doc = build_outline(
        table, pit=read_pit(table_path), circuit=c, pit_seed=pit_seed_of(table_path)
    )
    path = write_outline(doc, out)
    outline = outline_from_dict(json.loads(path.read_text(encoding="utf-8")))
    size = path.stat().st_size
    f = doc["features"]
    n_pts = sum(len(f[k]["lat"]) for k in ("edge_left", "edge_right", "limit_left", "limit_right"))
    n_pts += sum(len(p["lat"]) for p in f["paint"] + f["kerbs"])
    report = GateReport(gate="SM" + c.report, title=f"{c.title} map outline from the survey table")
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
        f"{len(outline.openings)} openings, the line across the track at s {c.sf_s_m} m"
        + (
            f"; the pit lane ({outline.pit.length_m:.0f} m, {len(outline.pit.lines)} lines "
            "across it)."
            if outline.pit is not None
            else "; no pit lane (no pit lane's table beside the track's)."
        )
    )
    return report
