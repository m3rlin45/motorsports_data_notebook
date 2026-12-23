"""The surveyed tracks' map assets (``data/track_outlines/<layout>.json``)."""

from __future__ import annotations

import json
import re
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import numpy as np

from ...track_outline import FORMAT, encode_path, outline_from_dict
from . import survey as sv
from . import (
    survey_autopolis,
    survey_autopolis_pit,
    survey_motegi,
    survey_motegi_pit,
    survey_okayama,
    survey_pit,
    survey_sodegaura,
    survey_sodegaura_pit,
    survey_sugo,
    survey_sugo_pit,
    survey_suzuka,
    survey_suzuka_pit,
    survey_tsukuba,
    survey_tsukuba_pit,
)
from .gates import GateItem, GateReport
from .survey_autopolis import ATTRIBUTION as AUTOPOLIS_ATTRIBUTION
from .survey_autopolis import PHOTO_DATE as AUTOPOLIS_PHOTO_DATE
from .survey_autopolis import PLANE as AUTOPOLIS_PLANE
from .survey_motegi import ATTRIBUTION as MOTEGI_ATTRIBUTION
from .survey_motegi import PLANE as MOTEGI_PLANE
from .survey_okayama import ATTRIBUTION as OKAYAMA_ATTRIBUTION
from .survey_pit import PIT_OSM_WAY, PIT_OSM_WAY_VERSION, open_runs
from .survey_sodegaura import ATTRIBUTION as GSI_ATTRIBUTION
from .survey_sodegaura import PLANE as SODEGAURA_PLANE
from .survey_path import write_circuit
from .survey_sugo import KERB_ATTRIBUTION as SUGO_KERB_ATTRIBUTION
from .survey_sugo import KERB_CREDIT as SUGO_KERB_CREDIT
from .survey_suzuka import ATTRIBUTION as SUZUKA_ATTRIBUTION
from .survey_suzuka import PLANE as SUZUKA_PLANE
from .survey_tsukuba import ATTRIBUTION as TSUKUBA_ATTRIBUTION
from .survey_tsukuba import PLANE as TSUKUBA_PLANE

TOLERANCE_M = 0.05
PAINT_MIN = 4
PAINT_JOIN = 6
#: Kerb runs shorter than this many stations are left out.
KERB_MIN = 3
SF_LINE_S_M = -4.9
SF_LABEL = "line across the track (painted)"
CREDIT = "Track outline: VIRTUAL SHIZUOKA 2019 LiDAR (c) Shizuoka Prefecture, CC BY 4.0, processed"

LAYOUT_ID = "fuji_gp"
NAME = "Fuji Speedway GP (surveyed)"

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
class CombinedSource:
    """A builder that writes both survey tables and returns a gate report."""

    build: Callable[..., GateReport]
    uses_tracks: bool = False


@dataclass(frozen=True)
class PhotoSource:
    """Existing road and pit builders that run separately on the same raster cache."""

    build_track: Callable[..., tuple[sv.Survey, sv.Ortho]]
    write_track: Callable[[sv.Survey, Path], Path]
    build_pit: Callable[..., tuple[survey_pit.PitSurvey, sv.Ortho]]
    write_pit: Callable[[survey_pit.PitSurvey, Path], Path]
    seed_from_tracks: bool = False


@dataclass(frozen=True)
class Circuit:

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
    source: CombinedSource | PhotoSource
    pit_seed: str | None = None
    paint_note: str | None = None
    kerbs_from_gsi: bool = False
    kerb_source: str | None = None

    @property
    def photo_kerbs(self) -> bool:
        """Preserve the sampled widths of footprints measured in photographs."""
        return self.kerbs_from_gsi or self.kerb_source is not None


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
    source=CombinedSource(sv.run_survey, uses_tracks=True),
    pit_seed=f"OpenStreetMap way {PIT_OSM_WAY} v{PIT_OSM_WAY_VERSION}, (c) OpenStreetMap "
    "contributors, ODbL",
)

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
    source=CombinedSource(survey_okayama.run_survey_okayama),
    paint_note=OKAYAMA_PAINT,
    kerb_source="the Okayama iBox orthophoto",
)

_GSI_PHOTO = (
    "出典：国土地理院ウェブサイト, 地理院タイル（全国最新写真（シームレス））を加工して作成"
)
SODEGAURA = Circuit(
    layout_id="sodegaura",
    venue="sodegaura",
    name="Sodegaura Forest Raceway (surveyed)",
    title="Sodegaura Forest Raceway",
    plane=SODEGAURA_PLANE,
    table="sodegaura.csv",
    attribution=GSI_ATTRIBUTION,
    credit=f"Track outline: {_GSI_PHOTO}; heights: {GSI_CREDIT}",
    credit_3d=f"Track: {_GSI_PHOTO}; heights: {GSI_CREDIT}",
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
    source=PhotoSource(
        survey_sodegaura.build_survey,
        survey_sodegaura.write_table,
        survey_sodegaura_pit.build_pit,
        survey_sodegaura_pit.write_pit_table,
        seed_from_tracks=True,
    ),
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
    source=PhotoSource(
        survey_suzuka.build_survey,
        survey_suzuka.write_table,
        survey_suzuka_pit.build_pit,
        survey_suzuka_pit.write_pit_table,
        seed_from_tracks=True,
    ),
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
    source=PhotoSource(
        survey_motegi.build_survey,
        survey_motegi.write_table,
        survey_motegi_pit.build_pit,
        survey_motegi_pit.write_pit_table,
        seed_from_tracks=True,
    ),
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
    source=PhotoSource(
        survey_tsukuba.build_survey,
        survey_tsukuba.write_table,
        survey_tsukuba_pit.build_pit,
        survey_tsukuba_pit.write_pit_table,
        seed_from_tracks=True,
    ),
    paint_note="painted edge widths are unresolved; every displayed limit assumes 0.26 m of paint",
    kerbs_from_gsi=True,
)

_AUTOPOLIS_GROUND = "林野庁 2016 LiDAR ground points, PDL1.0, processed"
AUTOPOLIS = Circuit(
    layout_id="autopolis",
    venue="autopolis",
    name="Autopolis International Racing Course (surveyed)",
    title="Autopolis",
    plane=AUTOPOLIS_PLANE,
    table="autopolis.csv",
    attribution=AUTOPOLIS_ATTRIBUTION,
    credit=f"Track outline: {_GSI_PHOTO}; heights: {_AUTOPOLIS_GROUND}",
    credit_3d=f"Track: {_GSI_PHOTO}; heights: {_AUTOPOLIS_GROUND}",
    terrain_credit=f"Terrain: {_AUTOPOLIS_GROUND}",
    sf_s_m=0.0,
    sf_label="control / finish line (photo estimate)",
    survey_flown=f"{AUTOPOLIS_PHOTO_DATE} (GSI seamless imagery); September–October 2016 (LiDAR)",
    edges="course marking, kerb or asphalt-verge transition traced on GSI's seamless imagery; "
    "obscured edges are estimated",
    limits="nominal display limits with an assumed paint allowance",
    contents="the main racing course's edges and limits, with a control line marker",
    heights="m, as supplied by the Forestry Agency's 2016 airborne LiDAR ground points "
    "(vertical datum unspecified); height and bank fitted along the road",
    report="A",
    source=PhotoSource(
        survey_autopolis.build_survey,
        survey_autopolis.write_table,
        survey_autopolis_pit.build_pit,
        survey_autopolis_pit.write_pit_table,
    ),
    paint_note="painted edge widths are unresolved; nominal paint allowance is an estimate",
    kerbs_from_gsi=True,
)

SUGO = Circuit(
    layout_id="sugo",
    venue="sugo",
    name="Sportsland SUGO International Racing Course (surveyed)",
    title="Sportsland SUGO",
    plane=sv.PLANE_X,
    table="sugo.csv",
    attribution=GSI_ATTRIBUTION + SUGO_KERB_ATTRIBUTION,
    credit=f"Track outline: {_GSI_PHOTO}; kerb widths: {SUGO_KERB_CREDIT}; heights: {GSI_CREDIT}",
    credit_3d=f"Track: {_GSI_PHOTO}; kerb widths: {SUGO_KERB_CREDIT}; heights: {GSI_CREDIT}",
    terrain_credit=f"Terrain: {GSI_CREDIT}; kerb widths: {SUGO_KERB_CREDIT}",
    sf_s_m=0.0,
    sf_label="painted control line (approximate)",
    survey_flown="July 2022 (GSI seamless imagery); elevation survey date unverified",
    edges="course marking, kerb or asphalt-verge transition traced on GSI's seamless imagery; "
    "obscured edges are estimated",
    limits="nominal display limits, each edge plus an assumed 0.26 m of paint, or the kerb's "
    "outer side where resolved",
    contents="the full four-wheel course's edges and limits, with a marker at the painted "
    "control line",
    heights="m, GSI's 2024 height revision (測地成果2024, ジオイド2024), from its 1 m model (dem1a)",
    report="G",
    source=PhotoSource(
        survey_sugo.build_survey,
        survey_sugo.write_table,
        survey_sugo_pit.build_pit,
        survey_sugo_pit.write_pit_table,
    ),
    paint_note="painted edge widths are unresolved; nominal paint allowance is an estimate",
    kerbs_from_gsi=True,
    kerb_source="GSI seamless imagery and Miyagi Prefecture orthophotos",
)

CIRCUITS = {
    c.layout_id: c for c in (FUJI, OKAYAMA, SODEGAURA, SUZUKA, MOTEGI, TSUKUBA, AUTOPOLIS, SUGO)
}

CROSSING_HALF_M = 40.0


def crossing_stations(table: dict[str, np.ndarray]) -> tuple[float, float]:
    """Stations of Suzuka's two perpendicular centre-line passes (lower, upper)."""
    s = table["s_m"]
    p = np.column_stack([table["x_m"], table["y_m"]])
    v = np.diff(p, axis=0)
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


class _Frame:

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
    """The painted lines where their outer side was measured (gaps of up to :data:`PAINT_JOIN`
    stations bridged, the width smoothed within the run) and the kerbs (from the edge to the
    visible footprint's outer side), each side in turn.
    """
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
    driving direction (one edge follows the track's edge across each mouth),
    the line between the fast lane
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


def pit_join_side(pit: dict[str, np.ndarray]) -> str:
    """Side of the pit lane that shares the track edge at each mouth."""
    return "right" if "right_join" in pit else "left"


def pit_joins(pit: dict[str, np.ndarray]) -> list[dict[str, Any]]:
    """Where the pit lane meets the track, from its table: per mouth the
    shared edge's stations and the track's arc lengths there. The original
    asset format omits the side when the lane's left edge joins the track."""
    out = []
    names = iter(("entry", "exit"))
    side = pit_join_side(pit)
    for a, b in open_runs(pit[f"{side}_join"] > 0):
        js = pit["join_track_s_m"][a:b]
        join = {
            "name": next(names, "join"),
            "s_from_m": round(float(pit["s_m"][a]), 2),
            "s_to_m": round(float(pit["s_m"][b - 1]), 2),
            "track_s_from_m": round(float(js[0]), 2),
            "track_s_to_m": round(float(js[-1]), 2),
        }
        if side == "right":
            join["side"] = side
        out.append(join)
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
    """The outline document (JSON-ready) of a surveyed table (and, with ``pit``, of the pit lane's
    table) of ``circuit`` (a layout id of :data:`CIRCUITS`).
    """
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
    for strip in strip_runs(table, f, kerbs_from_gsi=c.photo_kerbs):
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
    if c.photo_kerbs and kerbs:
        source = c.kerb_source or "GSI seamless imagery"
        meta["kerbs"] = GSI_KERB_NOTE.replace("GSI seamless imagery", source)
        if c.kerbs_from_gsi:
            meta["paint"] = GSI_PAINT_NOTE
            meta["limits"] = (
                "the outer kerb edge where mapped, with an assumed paint allowance elsewhere"
            )
        contents += f", and visible kerb footprints traced from {source}"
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
    if out is None:
        write_circuit(table_path, c.plane)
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
