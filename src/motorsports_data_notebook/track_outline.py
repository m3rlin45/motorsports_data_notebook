"""Surveyed track outlines: asphalt edges, paint, kerbs and pit-lane openings.

A track outline is a small JSON asset shipped with the package
(``data/track_outlines/<layout>.json``), made from a surveyed track table
by ``just tire-lapsim survey-map [LAYOUT]``
(:mod:`.tire_model.lapsim.survey_map`). The layouts are Fuji Speedway's GP
course (``fuji_gp``, from Shizuoka Prefecture's VIRTUAL SHIZUOKA 2019
LiDAR, CC BY 4.0), Okayama International Circuit (``okayama_gp``, from
the Okayama iBox orthophoto, CC BY 4.0, and GSI's elevation tiles), and
Sodegaura Forest Raceway (``sodegaura``, from GSI's orthophoto and elevation tiles). Each
asset carries its own sources' attribution and credit: anything drawn
from it shows the asset's :attr:`TrackOutline.credit`, and its ``meta``
says what was measured (Okayama's painted line was not: it has no
``paint``, and its limits rest on an assumed width).

What an outline holds (all in latitude/longitude, JGD2011, which is WGS84
to within the decimetres of crustal motion since the frame's epoch):

- ``edge_left`` / ``edge_right``: the asphalt's edges as driven, closed
  rings, each the inner side of the painted line (or of the kerb, grass or
  wall where there is no line). The asphalt is the area between the two.
- ``limit_left`` / ``limit_right``: the outer side of the paint or of the
  kerb where one is known, else the edge: how far a wheel can be and still
  be on something painted.
- ``paint`` and ``kerbs``: closed polygons, the painted edge line where its
  outer side was measured (none where no width was measured) and the kerbs
  (red in the orthophoto).
- ``openings``: where a pit lane's blend line cuts into the track, with
  that line. It is a marking, not the edge: the asphalt beyond it (the
  merge area) is track, and the edge there is the asphalt's physical edge
  (closed across a lane's mouth by a taper from the separator's tip).
- ``sf_line``: the marked line across the track (the painted control line
  where identified, or the approximate lap gate), and
  ``gate``: the layout registry's lap gate (``tire_etl.layouts``).
- ``pit``: the pit lane (:class:`PitLane`), where the outline has one: its
  two edges from where it leaves the track to where it rejoins (across
  each mouth its left edge is the track's right edge, so the two surfaces
  share that line), the line between the fast lane and the working lane
  along the garages and the lines painted across the lane (the speed-limit
  lines). :func:`surface_labels` says which surface each point is on.

Nothing here needs more than numpy, so it runs in Pyodide. Positions are
compared in a local metric frame round the outline's gate
(:meth:`TrackOutline.to_xy`); the GPS of a logged session sits a metre or
so off the survey, the same for the whole session, and
:func:`fit_shift` finds that rigid translation.
"""

from __future__ import annotations

import json
import math
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import numpy as np

__all__ = [
    "FORMAT",
    "LapFit",
    "PitLane",
    "ShiftFit",
    "TrackOutline",
    "available_outlines",
    "beyond_blend",
    "decode_path",
    "encode_path",
    "find_outline",
    "fit_shift",
    "gate_to_latlon",
    "gate_to_xy",
    "lap_fit",
    "load_outline",
    "surface_labels",
]

#: The asset's format tag; a reader refuses any other.
FORMAT = "motorsports_data_notebook.track_outline/1"
#: Coordinates are stored as integers of this many units per degree,
#: the first absolute and the rest differences (1e-7 degree is 1.1 cm).
COORD_SCALE = 10_000_000

#: WGS84 / GRS80 ellipsoid (the two differ by 0.1 mm in the minor axis).
_A = 6_378_137.0
_E2 = 0.006_694_380_022_90

#: A session is at a layout when its median position is within this of the
#: layout's gate and ``MATCH_SHARE`` of its points are within
#: ``MATCH_CORRIDOR_M`` of the asphalt.
VENUE_RADIUS_M = 5_000.0
MATCH_CORRIDOR_M = 15.0
MATCH_SHARE = 0.7
#: The most points a match or a summary reads (spread evenly over the input),
#: the fit's refinement and its search.
MAX_POINTS = 6_000
FIT_POINTS = 3_000
SEARCH_POINTS = 1_000


def encode_path(lat: np.ndarray, lon: np.ndarray) -> dict[str, list[int]]:
    """``{"lat": [...], "lon": [...]}`` as delta-encoded integers of
    1e-7 degree (:data:`COORD_SCALE`)."""
    out: dict[str, list[int]] = {}
    for key, v in (("lat", lat), ("lon", lon)):
        q = np.round(np.asarray(v, dtype=np.float64) * COORD_SCALE).astype(np.int64)
        out[key] = np.r_[q[:1], np.diff(q)].tolist()
    return out


def decode_path(path: dict[str, list[int]]) -> tuple[np.ndarray, np.ndarray]:
    """Inverse of :func:`encode_path`: ``(lat, lon)`` in degrees."""
    lat = np.cumsum(np.asarray(path["lat"], dtype=np.int64)) / COORD_SCALE
    lon = np.cumsum(np.asarray(path["lon"], dtype=np.int64)) / COORD_SCALE
    return lat, lon


def local_radii(lat0_deg: float) -> tuple[float, float, float]:
    """The ellipsoid's meridional and prime-vertical radii at a latitude,
    and the latitude's cosine."""
    lat0 = math.radians(lat0_deg)
    w = 1.0 - _E2 * math.sin(lat0) ** 2
    return _A * (1.0 - _E2) / w**1.5, _A / math.sqrt(w), math.cos(lat0)


def gate_to_xy(gate: tuple[float, float], lat: Any, lon: Any) -> tuple[np.ndarray, np.ndarray]:
    """Metres east and north of ``gate`` (latitude, longitude):
    equirectangular on the ellipsoid's local radii, within a centimetre over
    a circuit, for the relative positions this is used for."""
    m, n, c = local_radii(gate[0])
    k = math.pi / 180.0
    lat = np.asarray(lat, dtype=np.float64)
    lon = np.asarray(lon, dtype=np.float64)
    return (lon - gate[1]) * k * n * c, (lat - gate[0]) * k * m


def gate_to_latlon(gate: tuple[float, float], x: Any, y: Any) -> tuple[np.ndarray, np.ndarray]:
    """Inverse of :func:`gate_to_xy`."""
    m, n, c = local_radii(gate[0])
    k = math.pi / 180.0
    x = np.asarray(x, dtype=np.float64)
    y = np.asarray(y, dtype=np.float64)
    return gate[0] + y / (k * m), gate[1] + x / (k * n * c)


Path2 = tuple[np.ndarray, np.ndarray]


@dataclass(frozen=True)
class Opening:
    """A one-sided opening: over ``s_from_m``–``s_to_m`` (survey stations)
    a pit lane's blend line cuts into the track on ``side``; ``path`` is that
    line, a marking on the track (the asphalt beyond it is track)."""

    side: str
    s_from_m: float
    s_to_m: float
    path: Path2


@dataclass(frozen=True)
class PitLine:
    """A painted line across the pit lane at its arc length ``s_m``:
    ``kind`` 1 the pit-entry speed-limit line, 2 the control line carried
    across the lane, 3 the pit-exit speed-limit line, 4 another."""

    kind: int
    label: str
    s_m: float
    path: Path2


@dataclass(frozen=True)
class PitLane:
    """A pit lane: ``edge_left`` and ``edge_right`` are open lines in the
    driving direction from the pit entry to the pit exit (they start and end
    on the track's right edge; across each mouth the left one is the
    track's right edge), ``lane_line`` the line between the fast lane and
    the working lane, ``lines`` the lines across it, ``joins`` where it
    meets the track (its own and the track's arc lengths)."""

    edge_left: Path2
    edge_right: Path2
    lane_line: list[Path2] = field(default_factory=list)
    lines: list[PitLine] = field(default_factory=list)
    joins: list[dict[str, Any]] = field(default_factory=list)
    length_m: float = float("nan")

    def path(self) -> Path2:
        """The lane as one closed polygon (left edge, then the right edge
        back), the closing point not repeated."""
        (la, lo), (ra, ro) = self.edge_left, self.edge_right
        return np.r_[la, ra[::-1]], np.r_[lo, ro[::-1]]


@dataclass
class TrackOutline:
    """A surveyed outline (see the module's docstring); every path is
    ``(lat, lon)`` arrays in degrees, rings and polygons without the
    closing point repeated."""

    layout_id: str
    name: str
    credit: str
    attribution: str
    gate: tuple[float, float]
    edge_left: Path2
    edge_right: Path2
    limit_left: Path2
    limit_right: Path2
    paint: list[Path2] = field(default_factory=list)
    kerbs: list[Path2] = field(default_factory=list)
    openings: list[Opening] = field(default_factory=list)
    sf_line: Path2 | None = None
    sf_label: str = ""
    meta: dict[str, Any] = field(default_factory=dict)
    pit: PitLane | None = None
    crossing: dict[str, Any] | None = None
    _indices: dict[str, tuple[Any, Any]] = field(
        default_factory=dict, init=False, repr=False, compare=False
    )
    _pit_xy: Any = field(default=None, init=False, repr=False, compare=False)
    _crossing_indices: dict[str, list[tuple[Any, Any]]] = field(
        default_factory=dict, init=False, repr=False, compare=False
    )

    def pit_polygon_xy(self) -> np.ndarray | None:
        """The pit lane's polygon (:meth:`PitLane.path`) as ``(n, 2)``
        metres in :meth:`to_xy`'s frame, or None without a pit lane."""
        if self.pit is None:
            return None
        if self._pit_xy is None:
            x, y = self.to_xy(*self.pit.path())
            self._pit_xy = np.column_stack([x, y])
        return np.asarray(self._pit_xy)

    def _index(self, which: str) -> tuple[Any, Any]:
        if which not in self._indices:
            left, right = self.rings_xy(which)
            self._indices[which] = (_RingIndex(left), _RingIndex(right))
        return self._indices[which]

    def _crossing_edges(self, which: str) -> list[tuple[Any, Any]]:
        if self.crossing is None:
            return []
        if which not in self._crossing_indices:

            def index(path: dict[str, Any]) -> _RingIndex:
                return _RingIndex(np.column_stack(self.to_xy(*decode_path(path))), closed=False)

            self._crossing_indices[which] = [
                (index(branch[f"{which}_left"]), index(branch[f"{which}_right"]))
                for branch in self.crossing["branches"]
            ]
        return self._crossing_indices[which]

    # ------------------------------------------------------------- frame

    @property
    def aspect(self) -> float:
        """Metres per degree of longitude over metres per degree of
        latitude: the x axis' ``scaleratio`` for a lon/lat plot with equal
        metres both ways."""
        m, n, c = local_radii(self.gate[0])
        return n * c / m

    def to_xy(self, lat: Any, lon: Any) -> tuple[np.ndarray, np.ndarray]:
        """Metres east and north of the gate (:func:`gate_to_xy`)."""
        return gate_to_xy(self.gate, lat, lon)

    def to_latlon(self, x: Any, y: Any) -> tuple[np.ndarray, np.ndarray]:
        """Inverse of :meth:`to_xy`."""
        return gate_to_latlon(self.gate, x, y)

    def shift_latlon(self, lat: Any, lon: Any, shift_m: tuple[float, float]) -> Path2:
        """``(lat, lon)`` moved by ``shift_m`` (metres east, north)."""
        x, y = self.to_xy(lat, lon)
        return self.to_latlon(x + shift_m[0], y + shift_m[1])

    def rings_xy(self, which: str = "edge") -> tuple[np.ndarray, np.ndarray]:
        """The left and right rings (``edge`` or ``limit``) as ``(n, 2)``
        arrays of metres in :meth:`to_xy`'s frame."""
        rings = (
            (self.edge_left, self.edge_right)
            if which == "edge"
            else (self.limit_left, self.limit_right)
        )
        out = []
        for lat, lon in rings:
            x, y = self.to_xy(lat, lon)
            out.append(np.column_stack([x, y]))
        return out[0], out[1]

    def asphalt_path(self) -> Path2:
        """One path that fills the asphalt alone: the left ring, then the
        right ring the other way round, joined at their first points (the
        two rings wind opposite ways across each strip, so the infield is
        a hole under the non-zero winding rule and both strips fill at
        a crossover)."""
        (la, lo), (ra, ro) = self.edge_left, self.edge_right
        return (
            np.r_[la, la[:1], ra[::-1], ra[-1:], la[:1]],
            np.r_[lo, lo[:1], ro[::-1], ro[-1:], lo[:1]],
        )


# ------------------------------------------------------------------ geometry

#: Ring segments are searched in chunks of this many, each chunk's box grown
#: by :data:`NEAR_M`; a point further than that from a ring is far from it.
_CHUNK = 24
NEAR_M = 15.0


class _RingIndex:
    """Nearest-point queries on a closed ring (``(n, 2)`` metres, in the
    driving direction, the closing point not repeated), with the side a
    point is on (+1 left of the ring's direction, -1 right, 0 on it)."""

    def __init__(self, ring: np.ndarray, near_m: float = NEAR_M, *, closed: bool = True):
        a = np.asarray(ring, dtype=np.float64)
        b = np.roll(a, -1, axis=0)
        self.ax, self.ay = a[:, 0], a[:, 1]
        self.dx, self.dy = b[:, 0] - a[:, 0], b[:, 1] - a[:, 1]
        self.ll = np.maximum(self.dx**2 + self.dy**2, 1e-12)
        ln = np.sqrt(self.ll)
        self.nx, self.ny = -self.dy / ln, self.dx / ln  # left normal of each segment
        # a vertex's normal: the mean of its two segments' (the pseudo-normal)
        vx, vy = self.nx + np.roll(self.nx, 1), self.ny + np.roll(self.ny, 1)
        if not closed:
            vx[0], vy[0] = self.nx[0], self.ny[0]
            vx[-1], vy[-1] = self.nx[-2], self.ny[-2]
        vn = np.maximum(np.hypot(vx, vy), 1e-12)
        self.vx, self.vy = vx / vn, vy / vn
        n = len(a) if closed else len(a) - 1
        self.starts = np.arange(0, n, _CHUNK)
        x0, x1, y0, y1 = [], [], [], []
        for c in self.starts:
            sl = slice(c, min(c + _CHUNK, n))
            xs = np.r_[self.ax[sl], self.ax[sl] + self.dx[sl]]
            ys = np.r_[self.ay[sl], self.ay[sl] + self.dy[sl]]
            x0.append(xs.min() - near_m)
            x1.append(xs.max() + near_m)
            y0.append(ys.min() - near_m)
            y1.append(ys.max() + near_m)
        self.box = (np.array(x0), np.array(x1), np.array(y0), np.array(y1))
        self.n = n
        self.closed = closed

    def query(
        self, px: np.ndarray, py: np.ndarray
    ) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
        """``(d, qx, qy, side)``: distance to the ring (inf when far),
        the nearest point and the side."""
        d, seg, tt, side = self.locate(px, py)
        qx = self.ax[seg] + tt * self.dx[seg]
        qy = self.ay[seg] + tt * self.dy[seg]
        return d, qx, qy, side

    def locate(
        self, px: np.ndarray, py: np.ndarray, *, allowed: np.ndarray | None = None
    ) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
        """``(d, seg, t, side)``: distance to the ring (inf when far), the
        nearest segment and the fraction along it, and the side. With
        ``allowed``, only search the selected segments."""
        m = len(px)
        d2 = np.full(m, np.inf)
        seg = np.zeros(m, dtype=np.int64)
        tt = np.zeros(m)
        x0, x1, y0, y1 = self.box
        inb = (px[:, None] >= x0) & (px[:, None] <= x1) & (py[:, None] >= y0) & (py[:, None] <= y1)
        for c in np.flatnonzero(inb.any(axis=0)):
            pts = np.flatnonzero(inb[:, c])
            j0 = int(self.starts[c])
            j1 = min(j0 + _CHUNK, self.n)
            if allowed is not None and not allowed[j0:j1].any():
                continue
            ax, ay = self.ax[j0:j1], self.ay[j0:j1]
            dx, dy, ll = self.dx[j0:j1], self.dy[j0:j1], self.ll[j0:j1]
            x = px[pts, None]
            y = py[pts, None]
            t = np.clip(((x - ax) * dx + (y - ay) * dy) / ll, 0.0, 1.0)
            dd = (x - ax - t * dx) ** 2 + (y - ay - t * dy) ** 2
            if allowed is not None:
                dd[:, ~allowed[j0:j1]] = np.inf
            k = np.argmin(dd, axis=1)
            r = np.arange(len(pts))
            best = dd[r, k]
            better = best < d2[pts]
            hit = pts[better]
            d2[hit] = best[better]
            seg[hit] = j0 + k[better]
            tt[hit] = t[r, k][better]
        d = np.sqrt(d2)
        qx = self.ax[seg] + tt * self.dx[seg]
        qy = self.ay[seg] + tt * self.dy[seg]
        nx, ny = self.nx[seg].copy(), self.ny[seg].copy()
        start = tt <= 1e-9
        nx[start], ny[start] = self.vx[seg[start]], self.vy[seg[start]]
        end = tt >= 1.0 - 1e-9
        nxt = seg[end] + 1
        if self.closed:
            nxt %= self.n
        nx[end], ny[end] = self.vx[nxt], self.vy[nxt]
        side = np.sign((px - qx) * nx + (py - qy) * ny)
        side[~np.isfinite(d)] = 0.0
        return d, seg, tt, side


@dataclass(frozen=True)
class _Where:
    """Points against a pair of rings: on the asphalt side of both, and the
    nearer ring's distance and nearest point."""

    inside: np.ndarray
    d: np.ndarray
    qx: np.ndarray
    qy: np.ndarray


def _where(outline: "TrackOutline", which: str, x: np.ndarray, y: np.ndarray) -> _Where:
    result = _where_edges(*outline._index(which), x, y)
    if outline.crossing is None:
        return result
    cx, cy = outline.to_xy(*outline.crossing["centre"])
    near = np.hypot(x - cx, y - cy) < outline.crossing["radius_m"]
    if near.any():
        # Evaluate each branch against its own edge pair. Use the branch
        # that contains the point most deeply, or the closest one outside.
        a, b = [
            _where_edges(left, right, x[near], y[near])
            for left, right in outline._crossing_edges(which)
        ]
        pick = np.where(a.inside, a.d, -a.d) >= np.where(b.inside, b.d, -b.d)
        for target, first, second in zip(
            (result.inside, result.d, result.qx, result.qy),
            (a.inside, a.d, a.qx, a.qy),
            (b.inside, b.d, b.qx, b.qy),
            strict=True,
        ):
            target[near] = np.where(pick, first, second)
    return result


def _where_edges(left: _RingIndex, right: _RingIndex, x: np.ndarray, y: np.ndarray) -> _Where:
    dl, qlx, qly, sl = left.query(x, y)
    dr, qrx, qry, sr = right.query(x, y)
    ok_l = sl <= 0  # the asphalt is right of the left edge
    ok_r = sr >= 0  # and left of the right edge
    fin_l, fin_r = np.isfinite(dl), np.isfinite(dr)
    inside = np.where(fin_l & fin_r, ok_l & ok_r, np.where(fin_l, ok_l, fin_r & ok_r))
    near_l = dl <= dr
    return _Where(
        inside=inside,
        d=np.where(near_l, dl, dr),
        qx=np.where(near_l, qlx, qrx),
        qy=np.where(near_l, qly, qry),
    )


def inside_polygon(px: np.ndarray, py: np.ndarray, poly: np.ndarray) -> np.ndarray:
    """Whether each point is inside a closed polygon (``(n, 2)``, the
    closing point not repeated; even-odd rule)."""
    px = np.asarray(px, dtype=np.float64)
    py = np.asarray(py, dtype=np.float64)
    inside = np.zeros(len(px), bool)
    ax, ay = poly[:, 0], poly[:, 1]
    bx, by = np.roll(ax, -1), np.roll(ay, -1)
    x0, x1 = min(ax.min(), bx.min()), max(ax.max(), bx.max())
    y0, y1 = min(ay.min(), by.min()), max(ay.max(), by.max())
    box = (px >= x0) & (px <= x1) & (py >= y0) & (py <= y1)
    idx = np.flatnonzero(box)
    for c in range(0, len(idx), 4000):
        k = idx[c : c + 4000]
        qx, qy = px[k, None], py[k, None]
        cond = (ay[None, :] > qy) != (by[None, :] > qy)
        with np.errstate(divide="ignore", invalid="ignore"):
            xc = ax + (qy - ay) * (bx - ax) / (by - ay)
        inside[k] = (cond & (qx < xc)).sum(axis=1) % 2 == 1
    return inside


def _clean(lat: Any, lon: Any) -> tuple[np.ndarray, np.ndarray]:
    lat = np.asarray(lat, dtype=np.float64).ravel()
    lon = np.asarray(lon, dtype=np.float64).ravel()
    ok = np.isfinite(lat) & np.isfinite(lon) & (lat != 0.0) & (lon != 0.0)
    return lat[ok], lon[ok]


def _thin(*arrays: np.ndarray, n: int = MAX_POINTS) -> tuple[np.ndarray, ...]:
    m = len(arrays[0])
    if m <= n:
        return arrays
    idx = np.linspace(0, m - 1, n).round().astype(int)
    return tuple(a[idx] for a in arrays)


# ------------------------------------------------------------------ assets


def _asset_dir() -> Path:
    return Path(__file__).parent / "data" / "track_outlines"


def outline_from_dict(doc: dict[str, Any]) -> TrackOutline:
    """A :class:`TrackOutline` from the asset's JSON document."""
    if doc.get("format") != FORMAT:
        raise ValueError(f"not a track outline ({doc.get('format')!r}, expected {FORMAT!r})")
    f = doc["features"]
    sf = f.get("sf_line")
    pit = f.get("pit_lane")
    return TrackOutline(
        layout_id=doc["layout_id"],
        name=doc["name"],
        credit=doc["credit"],
        attribution=doc["attribution"],
        gate=(float(doc["gate"]["lat"]), float(doc["gate"]["lon"])),
        edge_left=decode_path(f["edge_left"]),
        edge_right=decode_path(f["edge_right"]),
        limit_left=decode_path(f["limit_left"]),
        limit_right=decode_path(f["limit_right"]),
        paint=[decode_path(p) for p in f.get("paint", [])],
        kerbs=[decode_path(p) for p in f.get("kerbs", [])],
        openings=[
            Opening(o["side"], float(o["s_from_m"]), float(o["s_to_m"]), decode_path(o["path"]))
            for o in f.get("openings", [])
        ],
        sf_line=decode_path(sf["path"]) if sf else None,
        sf_label=sf.get("label", "") if sf else "",
        meta=doc.get("meta", {}),
        crossing=f.get("crossing"),
        pit=(
            PitLane(
                edge_left=decode_path(pit["edge_left"]),
                edge_right=decode_path(pit["edge_right"]),
                lane_line=[decode_path(p) for p in pit.get("lane_line", [])],
                lines=[
                    PitLine(int(ln["kind"]), ln["label"], float(ln["s_m"]), decode_path(ln["path"]))
                    for ln in pit.get("lines", [])
                ],
                joins=list(pit.get("joins", [])),
                length_m=float(pit.get("length_m", float("nan"))),
            )
            if pit
            else None
        ),
    )


def available_outlines() -> list[str]:
    """The layout ids that have an outline in the package."""
    d = _asset_dir()
    return sorted(p.stem for p in d.glob("*.json")) if d.is_dir() else []


_CACHE: dict[str, TrackOutline] = {}


def load_outline(layout_id: str | Path) -> TrackOutline:
    """The packaged outline of ``layout_id``, or one read from a file path."""
    if isinstance(layout_id, Path) or str(layout_id).endswith(".json"):
        doc = json.loads(Path(layout_id).read_text(encoding="utf-8"))
        return outline_from_dict(doc)
    key = str(layout_id)
    if key not in _CACHE:
        path = _asset_dir() / f"{key}.json"
        if not path.exists():
            raise KeyError(f"no track outline for {key!r} (have {available_outlines()})")
        _CACHE[key] = outline_from_dict(json.loads(path.read_text(encoding="utf-8")))
    return _CACHE[key]


def find_outline(lat: Any, lon: Any) -> TrackOutline | None:
    """The packaged outline a GPS trace was driven on, or None.

    A layout matches when the trace's median position is within
    :data:`VENUE_RADIUS_M` of its lap gate (the layout registry's, copied
    into the asset) and :data:`MATCH_SHARE` of its points lie on the asphalt
    or within :data:`MATCH_CORRIDOR_M` of an edge: a lap, a few laps or a
    session with its pit stops, but not another layout of the venue (Fuji's
    short course lies apart from the GP course's asphalt)."""
    lat, lon = _clean(lat, lon)
    if len(lat) < 10:
        return None
    lat, lon = _thin(lat, lon, n=2000)
    best: tuple[float, TrackOutline] | None = None
    for layout_id in available_outlines():
        try:
            outline = load_outline(layout_id)
        except (KeyError, ValueError, OSError):
            continue
        x, y = outline.to_xy(lat, lon)
        if math.hypot(float(np.median(x)), float(np.median(y))) > VENUE_RADIUS_M:
            continue
        w = _where(outline, "edge", x, y)
        near = w.inside | (w.d <= MATCH_CORRIDOR_M)
        pit = outline.pit_polygon_xy()
        if pit is not None:
            near |= inside_polygon(x, y, pit)
        share = float(np.mean(near))
        if share >= MATCH_SHARE and (best is None or share > best[0]):
            best = (share, outline)
    return best[1] if best else None


# ------------------------------------------------------------------ fit


def _beyond_blend_xy(outline: TrackOutline, x: np.ndarray, y: np.ndarray) -> np.ndarray:
    if len(x) > _BLEND_CHUNK:
        return np.concatenate(
            [
                _beyond_blend_xy(outline, x[i : i + _BLEND_CHUNK], y[i : i + _BLEND_CHUNK])
                for i in range(0, len(x), _BLEND_CHUNK)
            ]
        )
    out = np.full(len(x), np.nan)
    best = np.full(len(x), np.inf)
    for op in outline.openings:
        px, py = outline.to_xy(*op.path)
        if len(px) < 2:
            continue
        ax, ay = px[:-1], py[:-1]
        dx, dy = np.diff(px), np.diff(py)
        ll = np.maximum(dx**2 + dy**2, 1e-12)
        t = ((x[:, None] - ax) * dx + (y[:, None] - ay) * dy) / ll
        tc = np.clip(t, 0.0, 1.0)
        d2 = (x[:, None] - ax - tc * dx) ** 2 + (y[:, None] - ay - tc * dy) ** 2
        k = np.argmin(d2, axis=1)
        r = np.arange(len(x))
        tk = t[r, k]
        # alongside the line: the foot is not off either end
        along = ~(((k == 0) & (tk < 0)) | ((k == len(ax) - 1) & (tk > 1)))
        cross = (dx[k] * (y - ay[k]) - dy[k] * (x - ax[k])) / np.sqrt(ll[k])  # + left
        signed = cross if op.side == "left" else -cross
        dist = np.sqrt(d2[r, k])
        take = along & (dist < NEAR_M) & (dist < best)
        out[take] = signed[take]
        best[take] = dist[take]
    return out


_BLEND_CHUNK = 20_000


def beyond_blend(
    outline: TrackOutline, lat: Any, lon: Any, shift_m: tuple[float, float] = (0.0, 0.0)
) -> np.ndarray:
    """How far beyond a pit lane's blend line each point is (metres,
    positive on the merge-area side of the line, negative on the track's
    side), one value per point (NaN where no blend line is beside it or
    the point is no position), after moving the points by ``shift_m``.
    The merge area is track (the edge there is the asphalt's physical
    edge); this says which points used it."""
    lat = np.asarray(lat, dtype=np.float64).ravel()
    lon = np.asarray(lon, dtype=np.float64).ravel()
    ok = np.isfinite(lat) & np.isfinite(lon) & (lat != 0.0) & (lon != 0.0)
    out = np.full(len(lat), np.nan)
    if ok.any():
        x, y = outline.to_xy(lat[ok], lon[ok])
        out[ok] = _beyond_blend_xy(outline, x + shift_m[0], y + shift_m[1])
    return out


@dataclass(frozen=True)
class LapFit:
    """How a trace sits on an outline: the share of its points on the
    asphalt (between the edges; where a pit lane's blend line cuts into
    the track the merge area beyond it counts), within the paint or kerb
    (between the limits), how far outside the limits the rest are (metres;
    0 when none is), the share on the asphalt beyond a blend line, and the
    share in the pit lane (between its edges; 0 without one: those points
    are outside the track's limits)."""

    n_points: int
    on_asphalt: float
    within_limits: float
    outside_p95_m: float
    outside_max_m: float
    beyond_blend: float = 0.0
    on_pit_lane: float = 0.0


def _outside_limits(
    outline: TrackOutline, x: np.ndarray, y: np.ndarray
) -> tuple[np.ndarray, np.ndarray]:
    """Distance outside the limit rings (0 inside, inf beyond
    :data:`NEAR_M`) and whether on the asphalt."""
    lim = _where(outline, "limit", x, y)
    out = np.where(lim.inside, 0.0, lim.d)
    return out, _where(outline, "edge", x, y).inside


def lap_fit(
    outline: TrackOutline, lat: Any, lon: Any, shift_m: tuple[float, float] = (0.0, 0.0)
) -> LapFit:
    """:class:`LapFit` of a trace, moved by ``shift_m`` (metres east, north)."""
    lat, lon = _clean(lat, lon)
    x, y = outline.to_xy(lat, lon)
    x, y = _thin(x + shift_m[0], y + shift_m[1])
    if len(x) == 0:
        return LapFit(0, float("nan"), float("nan"), float("nan"), float("nan"), float("nan"))
    out, on = _outside_limits(outline, x, y)
    beyond = _beyond_blend_xy(outline, x, y) > 0
    pit = outline.pit_polygon_xy()
    in_pit = inside_polygon(x, y, pit) & ~on if pit is not None else np.zeros(len(x), bool)
    return LapFit(
        n_points=len(x),
        on_asphalt=float(np.mean(on)),
        within_limits=float(np.mean(out == 0)),
        outside_p95_m=float(np.percentile(out, 95)),
        outside_max_m=float(np.max(out)),
        beyond_blend=float(np.mean(on & beyond)),
        on_pit_lane=float(np.mean(in_pit)),
    )


def surface_labels(
    outline: TrackOutline, lat: Any, lon: Any, shift_m: tuple[float, float] = (0.0, 0.0)
) -> np.ndarray:
    """Which surface each point is on after moving it by ``shift_m``:
    ``"track"`` (between the track's edges), ``"pit"`` (between the pit
    lane's edges) or ``"none"`` (neither, or no position), by containment
    alone; :func:`.track3d.map_lap` adds continuity along a lap. The two
    surfaces share a line at each mouth and do not overlap."""
    lat = np.asarray(lat, dtype=np.float64).ravel()
    lon = np.asarray(lon, dtype=np.float64).ravel()
    ok = np.isfinite(lat) & np.isfinite(lon) & (lat != 0.0) & (lon != 0.0)
    out = np.full(len(lat), "none", dtype="<U5")
    if ok.any():
        x, y = outline.to_xy(lat[ok], lon[ok])
        x, y = x + shift_m[0], y + shift_m[1]
        lab = np.full(len(x), "none", dtype="<U5")
        pit = outline.pit_polygon_xy()
        if pit is not None:
            lab[inside_polygon(x, y, pit)] = "pit"
        lab[_where(outline, "edge", x, y).inside] = "track"
        out[ok] = lab
    return out


def _within(outline: TrackOutline, x: np.ndarray, y: np.ndarray) -> float:
    """Share of the points within the limits."""
    return float(np.mean(_where(outline, "limit", x, y).inside))


def _refine(
    outline: TrackOutline,
    x0: np.ndarray,
    y0: np.ndarray,
    t: np.ndarray,
    margin_m: float,
    trim_m: float,
    max_iter: int,
) -> tuple[np.ndarray, int, int]:
    """Gauss-Newton on the squared pushes from ``t`` (see :func:`fit_shift`)."""
    used = 0
    it = 0
    for it in range(1, max_iter + 1):
        x, y = x0 + t[0], y0 + t[1]
        w = _where(outline, "limit", x, y)
        ux, uy = w.qx - x, w.qy - y
        norm = np.maximum(np.hypot(ux, uy), 1e-9)
        ux, uy = ux / norm, uy / norm
        ux = np.where(w.inside, -ux, ux)
        uy = np.where(w.inside, -uy, uy)
        need = np.where(w.inside, margin_m - w.d, w.d + margin_m)
        push = np.isfinite(w.d) & (need > 0) & (w.inside | (w.d <= trim_m))
        used = int(push.sum())
        if used == 0:
            break
        u = np.column_stack([ux[push], uy[push]])
        jtj = u.T @ u + 1e-6 * np.eye(2)
        # half a step: pushes from both sides of the road overshoot a full one
        step = 0.5 * np.linalg.solve(jtj, u.T @ need[push])
        t = t + step
        if math.hypot(*step) < 1e-3:
            break
    return t, used, it


@dataclass(frozen=True)
class ShiftFit:
    """A rigid translation of a session's GPS onto an outline (metres east
    and north), with how the trace sat before and after it. ``n_used`` is
    the number of points that pushed (inside the margin or outside the
    limits, and not further out than the trim)."""

    east_m: float
    north_m: float
    n_points: int
    n_used: int
    iterations: int
    before: LapFit
    after: LapFit

    @property
    def shift_m(self) -> tuple[float, float]:
        return (self.east_m, self.north_m)

    @property
    def magnitude_m(self) -> float:
        return math.hypot(self.east_m, self.north_m)

    def describe(self) -> str:
        return (
            f"shifted {self.magnitude_m:.1f} m (E {self.east_m:+.2f}, N {self.north_m:+.2f}) "
            "onto the survey"
        )


def fit_shift(
    outline: TrackOutline,
    lat: Any,
    lon: Any,
    *,
    margin_m: float = 0.8,
    search_m: float = 8.0,
    trim_m: float = 3.0,
    max_iter: int = 40,
) -> ShiftFit:
    """A rigid translation that puts a trace inside the track.

    Two steps. First the translation within ``search_m`` (a 1 m grid, then
    0.25 m round the best) that puts the most points within the limits (the
    outer side of the paint or kerb): points that are outside whatever the
    shift (a pit lane, an excursion, a GPS glitch) count for nothing, so
    they cannot pull it. Then the car's GPS antenna is taken to stay
    ``margin_m`` inside the limits (half a car's track: further out, a wheel
    is beyond everything painted): each point that is closer than that, or
    outside by up to ``trim_m``, pushes the trace inward by what it is short,
    and the translation is the Gauss-Newton solution of the squared pushes.
    Where the trace fits several ways it moves no further than it has to:
    the result is a lower bound on the session's GPS offset, not its exact
    value. The refinement is kept only where it keeps as many points within
    the limits as the search found. Pass every lap of a session together:
    the offset is the receiver's and is the same for all of them.
    """
    lat, lon = _clean(lat, lon)
    xa, ya = outline.to_xy(lat, lon)
    x0, y0 = _thin(xa, ya, n=FIT_POINTS)
    xs, ys = _thin(xa, ya, n=SEARCH_POINTS)

    def best_on(grid: np.ndarray, centre: np.ndarray) -> tuple[float, np.ndarray]:
        top = (-1.0, centre)
        for gx in grid:
            for gy in grid:
                t = centre + np.array([gx, gy])
                if math.hypot(*t) > search_m + 1e-9:
                    continue
                share = _within(outline, xs + t[0], ys + t[1])
                if share > top[0] + 1e-9 or (
                    abs(share - top[0]) <= 1e-9 and math.hypot(*t) < math.hypot(*top[1])
                ):
                    top = (share, t)
        return top

    coarse = np.arange(-search_m, search_m + 1e-9, 1.0)
    _, t = best_on(coarse, np.zeros(2))
    _, t = best_on(np.arange(-0.75, 0.76, 0.25), t)
    searched = _within(outline, x0 + t[0], y0 + t[1])
    refined, used, it = _refine(outline, x0, y0, t.copy(), margin_m, trim_m, max_iter)
    if _within(outline, x0 + refined[0], y0 + refined[1]) >= searched - 0.002:
        t = refined
    shift = (float(t[0]), float(t[1]))
    return ShiftFit(
        east_m=shift[0],
        north_m=shift[1],
        n_points=len(x0),
        n_used=used,
        iterations=it,
        before=lap_fit(outline, lat, lon),
        after=lap_fit(outline, lat, lon, shift),
    )
