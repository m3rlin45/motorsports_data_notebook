"""Any line on the surveyed track: the path function (#251, numpy only).

The survey's table (``data/lapsim/survey/fuji_gp.csv``) is written along a
smooth reference line (:mod:`.survey_line`) with its heading, curvature,
height, grade, vertical curvature, bank and twist at every station. A line
driven on the track is that reference line and a lateral offset ``d(s)``
(positive to the **left**); :meth:`SurveyTrack.path` gives everything a lap
simulation needs along it, and :meth:`SurveyTrack.locate` is the inverse
(a point's ``s`` and ``d``).

Conventions (those of :class:`.track.TrackModel` and :mod:`.solver`):

* ``s`` is the reference line's arc length from the start/finish gate in the
  direction of travel (clockwise at Fuji); a closed line's stations do not
  repeat the first at the end, and ``s`` wraps at the lap's length.
* ``kappa`` is positive in a **right** turn (the opposite of the
  mathematical sign); ``heading`` is mathematical (rad, counter-clockwise
  from east, unwrapped).
* ``bank`` is positive where the **left** side is higher; ``grade`` is
  ``dz/ds`` (positive uphill); ``kappa_v`` is ``d(grade)/ds`` (positive in a
  sag, negative over a crest).

The road across a station is a plane (its height ``z + d·tan(bank)``), so
the path's height, grade, vertical curvature and bank follow from the
reference's and ``d``. The real surface's departure from that plane (a
crown, a dip, a patch's edge: about 6 mm rms on the asphalt) is an optional
layer beside the table, the residual grid (:class:`ResidualGrid`,
``<table>_residual.npz``): the geometry is complete without it, and
:meth:`SurveyTrack.residual` / ``path(..., surface="residual")`` add it on
top where it is there. The path's curvature is exact for an offset curve (the Frenet form):
with ``q = 1 − κₘ·d`` (``κₘ`` the reference's mathematical curvature) its
heading is ``ψ + atan2(d′, q)`` and its curvature
``(κₘ + (q·d″ − d′·q′)/(q² + d′²)) / √(q² + d′²)``.
"""

from __future__ import annotations

import io
import json
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import numpy as np


def _read_csv(path: Path) -> dict[str, np.ndarray]:
    text = Path(path).read_text(encoding="utf-8")
    rows = [r for r in text.splitlines() if r and not r.startswith("#")]
    names = rows[0].split(",")
    cells = [r.split(",") for r in rows[1:]]
    out: dict[str, np.ndarray] = {}
    for i, k in enumerate(names):
        col = [c[i] for c in cells]
        try:
            out[k] = np.array([float(v) if v != "" else np.nan for v in col])
        except ValueError:
            out[k] = np.array(col, dtype=object)
    return out


def unwrap_s(s: Any, length: float) -> np.ndarray:
    """Arc lengths round a closed line made continuous (no jump of a lap
    between neighbours)."""
    s = np.asarray(s, float)
    return np.asarray(np.unwrap(s * (2 * np.pi / length)) * (length / (2 * np.pi)))


@dataclass
class PathSample:
    """A path along the track at the caller's stations (arrays).

    ``s``, ``d``: as given (``s`` continuous); ``x``, ``y``, ``z``: position
    (EPSG:6676 and orthometric height, m); ``sigma``: the path's own arc
    length from its first sample (m); ``stretch``: ``dσ/ds``; ``heading``
    (rad, mathematical); ``kappa`` (1/m, positive turning right); ``grade``
    (``dz/dσ``); ``kappa_v`` (``d(grade)/dσ``, 1/m); ``bank`` (rad, positive
    left-high, across the path's own direction); ``to_left_edge``,
    ``to_right_edge``: distance to each asphalt edge (m, positive inside);
    ``to_left_limit``, ``to_right_limit``: the same to each track limit
    (:data:`LIMIT_DEFINITION`); ``left_limit_type``, ``right_limit_type``:
    what the limit is at the nearest station."""

    s: np.ndarray
    d: np.ndarray
    x: np.ndarray
    y: np.ndarray
    z: np.ndarray
    sigma: np.ndarray
    stretch: np.ndarray
    heading: np.ndarray
    kappa: np.ndarray
    grade: np.ndarray
    kappa_v: np.ndarray
    bank: np.ndarray
    to_left_edge: np.ndarray
    to_right_edge: np.ndarray
    to_left_limit: np.ndarray
    to_right_limit: np.ndarray
    left_limit_type: np.ndarray
    right_limit_type: np.ndarray
    #: The surface's residual off the plane at each sample (m; NaN where the
    #: grid has none), given only for ``path(..., surface="residual")``.
    residual: np.ndarray | None = None

    def curvature_over(self, window_m: float = 10.0) -> np.ndarray:
        """The path's curvature as :mod:`.track` reads it (``kappa_heat``:
        the heading's change over a centred window of ``window_m`` of the
        path's own length, over that length), positive turning right. The
        point curvature :attr:`kappa` holds every wiggle of ``d``; this is
        the one to set beside a track's. The samples are taken not to wrap:
        the window is cut at the ends."""
        sig, hd = self.sigma, self.heading
        lo = np.interp(sig - window_m / 2, sig, hd)
        hi = np.interp(sig + window_m / 2, sig, hd)
        span = np.clip(sig + window_m / 2, sig[0], sig[-1]) - np.clip(
            sig - window_m / 2, sig[0], sig[-1]
        )
        return np.asarray(-(hi - lo) / np.maximum(span, 1e-9))


#: The track limit's definition, as written in the table's header (the
#: types: ``paint``, ``kerb``, ``island``, ``merge``, ``mouth``).
LIMIT_DEFINITION = (
    "a track limit is the outer side of what borders the asphalt and is still driven: the "
    "painted edge line (its width measured on the points, the median of the run of stations "
    "where it shows; 0.26 m where it was not measured, flagged *_limit_assumed) and, where a "
    "kerb borders the line, the kerb's outer side (type kerb); a painted island between a pit "
    "lane and the track is not driven, so the limit there is the line's outer side (type "
    "island, the island's outer side in *_island_m); in a pit lane's opening the merge area "
    "is track and the limit is the asphalt's physical edge plus the line (type merge); across "
    "a lane's mouth it is the taper closing the edge, with no line (type mouth, assumed)"
)


#: The residual grid's file format (:func:`read_residual`).
RESIDUAL_FORMAT = "motorsports_data_notebook.survey_residual/1"
#: The int16 millimetre value of an empty cell.
RESIDUAL_EMPTY = -32768
#: A cell's kind (by its centre): asphalt inside the edges, the painted
#: edge line, a raised or a flat kerb, a painted island, the merge area
#: beyond a pit lane's blend line (asphalt, track), off the surface.
RESIDUAL_KIND_CODES = {
    "asphalt": 0,
    "paint": 1,
    "kerb_raised": 2,
    "kerb_flat": 3,
    "island": 4,
    "merge": 5,
    "off": 255,
}


def residual_path_for(table_path: Path) -> Path:
    """Where a table's residual grid lies: ``<stem>_residual.npz`` beside it."""
    table_path = Path(table_path)
    return table_path.with_name(f"{table_path.stem}_residual.npz")


@dataclass
class ResidualGrid:
    """The road's surface off the per-station plane (an optional layer).

    Row ``i`` is station ``i`` of the table (the metre centred on it);
    column ``j`` is ``d = d0 + j·dd`` (positive left, the cell ``dd`` wide).
    ``residual_m``: the median height of the LiDAR ground points in the
    cell above the plane ``z_m + d·tan(bank_rad)`` (the height
    :meth:`SurveyTrack.path` gives), after the flight strips were levelled;
    NaN off the surface or with too few points. ``count``: the points;
    ``spread_m``: their robust spread; ``kind``: :data:`RESIDUAL_KIND_CODES`.
    ``meta``: the file's own description (noise, attribution, ...)."""

    residual_m: np.ndarray
    count: np.ndarray
    spread_m: np.ndarray
    kind: np.ndarray
    d0: float
    dd: float
    closed: bool
    meta: dict[str, Any] = field(default_factory=dict)

    @property
    def d(self) -> np.ndarray:
        """The cells' centres across (m, positive left)."""
        return np.asarray(self.d0 + self.dd * np.arange(self.residual_m.shape[1]))

    def kind_mask(self, *names: str) -> np.ndarray:
        """Cells of any of the named kinds (``"asphalt"``, ``"kerb_raised"``, ...)."""
        codes = [RESIDUAL_KIND_CODES[n] for n in names]
        return np.asarray(np.isin(self.kind, codes))

    def at(self, s: Any, d: Any, length_m: float, spacing_m: float) -> np.ndarray:
        """The residual at ``(s, d)`` (m): bilinear between the cells'
        centres over the cells that have a value; NaN where the cell holding
        the point has none or the point is off the grid (a closed line's
        rows wrap)."""
        s = np.asarray(s, float)
        d = np.asarray(d, float)
        s, d = np.broadcast_arrays(s, d)
        n, nd = self.residual_m.shape
        u = (np.mod(s, length_m) if self.closed else s) / spacing_m
        v = (d - self.d0) / self.dd
        iu = np.round(u).astype(np.int64)
        jv = np.round(v).astype(np.int64)
        if self.closed:
            inside = np.isfinite(u)
            iu = iu % n
        else:
            inside = (u >= -0.5) & (u <= n - 0.5)
        inside &= (v >= -0.5) & (v <= nd - 0.5)
        iu = np.clip(iu, 0, n - 1)
        jv = np.clip(jv, 0, nd - 1)
        g = self.residual_m
        out = np.full(s.shape, np.nan)
        ok = inside & np.isfinite(g[iu, jv])
        if not ok.any():
            return out
        uu, vv = u[ok], np.clip(v[ok], 0.0, nd - 1.0)
        i0 = np.floor(uu).astype(np.int64)
        j0 = np.minimum(np.floor(vv).astype(np.int64), nd - 2) if nd > 1 else np.zeros_like(i0)
        tu, tv = uu - i0, vv - j0
        if self.closed:
            i1 = (i0 + 1) % n
            i0 = i0 % n
        else:
            i0c = np.clip(i0, 0, n - 1)
            i1 = np.clip(i0 + 1, 0, n - 1)
            i0 = i0c
            tu = np.clip(tu, 0.0, 1.0)
        j1 = np.minimum(j0 + 1, nd - 1)
        num = np.zeros(len(uu))
        den = np.zeros(len(uu))
        for ii, wi in ((i0, 1.0 - tu), (i1, tu)):
            for jj, wj in ((j0, 1.0 - tv), (j1, tv)):
                val = g[ii, jj]
                w = wi * wj * np.isfinite(val)
                num += w * np.nan_to_num(val)
                den += w
        out[ok] = num / np.maximum(den, 1e-12)
        return out


def read_residual(path: Path) -> ResidualGrid:
    """A residual grid from its ``.npz`` (no pickles; numpy only)."""
    raw = Path(path).read_bytes()
    with np.load(io.BytesIO(raw), allow_pickle=False) as z:
        meta = json.loads(bytes(z["meta"]).decode("utf-8"))
        if meta.get("format") != RESIDUAL_FORMAT:
            raise ValueError(f"{path}: not a residual grid ({meta.get('format')!r})")
        mm = z["residual_mm"]
        res = np.where(mm == RESIDUAL_EMPTY, np.nan, mm.astype(float) / 1000.0)
        count = np.asarray(z["count"])
        spread = np.where(np.isfinite(res), z["spread_mm"].astype(float) / 1000.0, np.nan)
        return ResidualGrid(
            residual_m=res,
            count=count,
            spread_m=spread,
            kind=np.asarray(z["kind"]),
            d0=float(meta["d0_m"]),
            dd=float(meta["dd_m"]),
            closed=bool(meta["closed"]),
            meta=meta,
        )


@dataclass
class SurveyTrack:
    """The surveyed table as a reference line and its profiles, read with
    numpy alone (:meth:`load`). Arrays per station; ``closed`` for the
    track, open for the pit lane."""

    s: np.ndarray
    x: np.ndarray
    y: np.ndarray
    heading: np.ndarray
    kappa: np.ndarray
    z: np.ndarray
    grade: np.ndarray
    kappa_v: np.ndarray
    bank: np.ndarray
    twist: np.ndarray
    left_m: np.ndarray
    right_m: np.ndarray
    left_limit_m: np.ndarray
    right_limit_m: np.ndarray
    left_limit_type: np.ndarray
    right_limit_type: np.ndarray
    closed: bool
    length_m: float
    columns: dict[str, np.ndarray] = field(default_factory=dict)
    #: The optional surface layer (:class:`ResidualGrid`); None: the plane
    #: alone, which is the whole geometry.
    residuals: ResidualGrid | None = None

    # ------------------------------------------------------------ building

    @classmethod
    def from_columns(cls, c: dict[str, np.ndarray], *, closed: bool = True) -> "SurveyTrack":
        """From a table's columns (:func:`.survey.read_table`)."""
        s = np.asarray(c["s_m"], float)
        if closed:
            length = float(s[-1] + (s[-1] - s[-2]))
        else:
            length = float(s[-1])
        n = len(s)

        def col(name: str, default: Any = np.nan) -> np.ndarray:
            if name in c:
                return np.asarray(c[name])
            return np.full(n, default)

        left_m, right_m = col("left_m").astype(float), col("right_m").astype(float)
        llim = col("left_limit_m").astype(float)
        rlim = col("right_limit_m").astype(float)
        return cls(
            s=s,
            x=np.asarray(c["x_m"], float),
            y=np.asarray(c["y_m"], float),
            heading=np.asarray(c["heading_rad"], float),
            kappa=np.asarray(c["kappa_1_per_m"], float),
            z=np.asarray(c["z_m"], float),
            grade=np.asarray(c["grade"], float),
            kappa_v=np.asarray(c["kappa_v_1_per_m"], float),
            bank=np.asarray(c["bank_rad"], float),
            twist=np.asarray(c["twist_rad_per_m"], float),
            left_m=left_m,
            right_m=right_m,
            left_limit_m=np.where(np.isfinite(llim), llim, left_m),
            right_limit_m=np.where(np.isfinite(rlim), rlim, right_m),
            left_limit_type=_types(c.get("left_limit_type"), n),
            right_limit_type=_types(c.get("right_limit_type"), n),
            closed=closed,
            length_m=length,
            columns=dict(c),
        )

    @classmethod
    def load(
        cls,
        path: Path | None = None,
        *,
        closed: bool | None = None,
        residuals: bool | Path = True,
    ) -> "SurveyTrack":
        """The committed track (``data/lapsim/survey/fuji_gp.csv``) or the
        table at ``path`` (a pit lane's table is open: its name ends in
        ``_pit.csv``, or say so). ``residuals``: read the residual grid
        beside the table (``<stem>_residual.npz``) or at the path given,
        if it is there; a missing grid is no error (:attr:`residuals` is
        None and the track is the plane alone). False: do not look."""
        if path is None:
            from ...tire_etl.paths import repo_root

            path = repo_root() / "data" / "lapsim" / "survey" / "fuji_gp.csv"
        path = Path(path)
        if closed is None:
            closed = not path.name.endswith("_pit.csv")
        cols = _read_csv(path)
        out = cls.from_columns(cols, closed=closed)
        header = [r for r in path.read_text(encoding="utf-8").splitlines() if r.startswith("#")]
        out.columns["__header__"] = np.asarray(header, dtype=object)
        if residuals is not False:
            rpath = residual_path_for(path) if residuals is True else Path(residuals)
            if rpath.exists():
                out.residuals = read_residual(rpath)
        return out

    # ------------------------------------------------------------ the surface layer

    @property
    def has_residuals(self) -> bool:
        return self.residuals is not None

    def residual(self, s: Any, d: Any) -> np.ndarray:
        """The surface's height above the plane at ``(s, d)`` (m): the
        residual grid read bilinearly (:meth:`ResidualGrid.at`); NaN where it
        has no value, and everywhere when there is no grid."""
        s = np.asarray(s, float)
        if self.residuals is None:
            return np.full(np.broadcast(s, np.asarray(d, float)).shape, np.nan)
        return self.residuals.at(s, d, self.length_m, self.h)

    # ------------------------------------------------------------ the reference

    @property
    def h(self) -> float:
        """The stations' spacing (m)."""
        return float(self.length_m / len(self.s)) if self.closed else float(self.s[1] - self.s[0])

    def _index(self, s: Any) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        """``(i, j, t)``: the stations either side of ``s`` and the fraction
        between them (a closed line wraps; an open one is clamped)."""
        s = np.asarray(s, float)
        n = len(self.s)
        if self.closed:
            u = np.mod(s, self.length_m) / self.h
            i = np.minimum(np.floor(u).astype(int), n - 1)
            return i, (i + 1) % n, u - i
        u = np.clip(s / self.h, 0.0, n - 1)
        i = np.minimum(np.floor(u).astype(int), n - 2)
        return i, i + 1, u - i

    def _turns(self) -> float:
        """The heading's change over a lap (−2π clockwise), 0 when open."""
        if not self.closed:
            return 0.0
        return float(2 * np.pi * np.round((self.heading[-1] - self.heading[0]) / (2 * np.pi)))

    def _lerp(self, v: np.ndarray, i: np.ndarray, j: np.ndarray, t: np.ndarray) -> np.ndarray:
        return np.asarray(v[i] * (1.0 - t) + v[j] * t)

    def reference(self, s: Any) -> dict[str, np.ndarray]:
        """The reference line at ``s``. Between two stations the line is a
        clothoid (curvature linear in ``s``, as the table's ``kappa`` and
        ``heading`` are written: :func:`.survey_line.station_geometry`),
        integrated from both stations and blended, so that position,
        heading and curvature agree with one another to the micrometre;
        the height is cubic Hermite along the grade and the rest linear.
        ``dkappa``, ``dcross``, ``ddcross`` are the derivatives the path
        needs (``cross`` = ``tan(bank)``)."""
        s = np.asarray(s, float)
        i, j, t = self._index(s)
        h = self.h
        hd = self.heading
        lap = np.floor(s / self.length_m) if self.closed else np.zeros_like(s)
        th_i = hd[i] + lap * self._turns()
        th_j = hd[j] + np.where(j < i, self._turns(), 0.0) + lap * self._turns()
        k_i, k_j = -self.kappa[i], -self.kappa[j]  # mathematical
        u = t * h
        # the clothoid from station i, and its miss at station j
        th_end = th_i + h * (k_i + k_j) / 2.0
        miss = th_j - th_end
        fx, fy = _clothoid_chord(th_i, k_i, k_j, h, 0.0, u)
        bx, by = _clothoid_chord(th_i + miss, k_i, k_j, h, u, np.full_like(u, h))
        wgt = t * t * (3.0 - 2.0 * t)
        x = (1.0 - wgt) * (self.x[i] + fx) + wgt * (self.x[j] - bx)
        y = (1.0 - wgt) * (self.y[i] + fy) + wgt * (self.y[j] - by)
        heading = th_i + k_i * u + (k_j - k_i) * u * u / (2.0 * h) + wgt * miss
        h00 = 2 * t**3 - 3 * t**2 + 1
        h10 = t**3 - 2 * t**2 + t
        h01 = -2 * t**3 + 3 * t**2
        h11 = t**3 - t**2
        z = h00 * self.z[i] + h10 * h * self.grade[i] + h01 * self.z[j] + h11 * h * self.grade[j]
        cross = np.tan(self.bank)
        dk = self._derivative(self.kappa)
        dc = self._derivative(cross)
        ddc = self._derivative(dc)
        return {
            "x": x,
            "y": y,
            "z": z,
            "heading": heading,
            "kappa": self._lerp(self.kappa, i, j, t),
            "dkappa": self._lerp(dk, i, j, t),
            "grade": self._lerp(self.grade, i, j, t),
            "kappa_v": self._lerp(self.kappa_v, i, j, t),
            "cross": self._lerp(cross, i, j, t),
            "dcross": self._lerp(dc, i, j, t),
            "ddcross": self._lerp(ddc, i, j, t),
            "left_m": self._lerp(self.left_m, i, j, t),
            "right_m": self._lerp(self.right_m, i, j, t),
            "left_limit_m": self._lerp(self.left_limit_m, i, j, t),
            "right_limit_m": self._lerp(self.right_limit_m, i, j, t),
            "station": np.where(t < 0.5, i, j),
        }

    def _derivative(self, v: np.ndarray) -> np.ndarray:
        if self.closed:
            return np.asarray((np.roll(v, -1) - np.roll(v, 1)) / (2 * self.h))
        return np.asarray(np.gradient(v, self.h))

    # ------------------------------------------------------------ a path

    def path(
        self,
        s: Any,
        d: Any,
        *,
        d1: Any = None,
        d2: Any = None,
        surface: str = "plane",
    ) -> PathSample:
        """A line at offset ``d`` (m, positive left) from the reference at
        stations ``s`` (arrays of one length; ``s`` increasing, continuous
        round a closed line: see :func:`unwrap_s`). ``d1``, ``d2`` are
        ``d′`` and ``d″`` against ``s`` where the caller has them; otherwise
        they are ``d``'s differences at the given stations (central inside,
        one-sided at the ends; a closed line's samples are not taken to
        wrap). ``surface``: ``"plane"`` (the default: the road across a
        station is a plane) or ``"residual"``: ``z`` is the plane's plus the
        residual grid's value where it has one (:meth:`residual`, also
        returned as :attr:`PathSample.residual`; the plane where it has
        none or there is no grid); grade, vertical curvature and bank stay
        the plane's."""
        if surface not in ("plane", "residual"):
            raise ValueError(f"surface must be 'plane' or 'residual', not {surface!r}")
        s = np.atleast_1d(np.asarray(s, float))
        d = np.broadcast_to(np.asarray(d, float), s.shape).astype(float)
        if d1 is None:
            d1 = np.gradient(d, s) if len(s) > 1 else np.zeros_like(s)
        if d2 is None:
            d2 = np.gradient(np.asarray(d1, float), s) if len(s) > 1 else np.zeros_like(s)
        d1 = np.broadcast_to(np.asarray(d1, float), s.shape)
        d2 = np.broadcast_to(np.asarray(d2, float), s.shape)
        r = self.reference(s)
        km = -r["kappa"]  # mathematical: positive turning left
        dkm = -r["dkappa"]
        q = 1.0 - km * d
        dq = -dkm * d - km * d1
        w2 = q**2 + d1**2
        w = np.sqrt(w2)
        heading = r["heading"] + np.arctan2(d1, q)
        kappa_m = (km + (q * d2 - d1 * dq) / w2) / w
        nx, ny = -np.sin(r["heading"]), np.cos(r["heading"])
        x = r["x"] + nx * d
        y = r["y"] + ny * d
        c = r["cross"]
        z = r["z"] + c * d
        dz = r["grade"] + r["dcross"] * d + c * d1
        ddz = r["kappa_v"] + r["ddcross"] * d + 2 * r["dcross"] * d1 + c * d2
        dw = (q * dq + d1 * d2) / w
        grade = dz / w
        kappa_v = (ddz * w - dz * dw) / w**3
        # the plane's slope across the path's own direction
        sin_a, cos_a = d1 / w, q / w
        bank = np.arctan(c * cos_a - (r["grade"] + r["dcross"] * d) / np.maximum(q, 1e-9) * sin_a)
        if len(s) > 1:
            sigma = np.r_[0.0, np.cumsum(0.5 * (w[1:] + w[:-1]) * np.diff(s))]
        else:
            sigma = np.zeros_like(s)
        k = r["station"]
        resid = None
        if surface == "residual":
            resid = self.residual(s, d)
            z = z + np.nan_to_num(resid)
        return PathSample(
            s=s,
            d=d,
            x=x,
            y=y,
            z=z,
            sigma=sigma,
            stretch=w,
            heading=heading,
            kappa=-kappa_m,
            grade=grade,
            kappa_v=kappa_v,
            bank=bank,
            to_left_edge=r["left_m"] - d,
            to_right_edge=r["right_m"] + d,
            to_left_limit=r["left_limit_m"] - d,
            to_right_limit=r["right_limit_m"] + d,
            left_limit_type=self.left_limit_type[k],
            right_limit_type=self.right_limit_type[k],
            residual=resid,
        )

    # ------------------------------------------------------------ the inverse

    def locate(self, x: Any, y: Any, *, chunk: int = 512) -> tuple[np.ndarray, np.ndarray]:
        """``(s, d)`` of points: the foot of the perpendicular on the
        reference line (the nearest chord, then Newton steps on the smooth
        line), ``s`` in ``[0, length)`` round a closed line, ``d`` positive
        left. :meth:`path` at ``(s, d)`` gives the point back (to well under
        a millimetre)."""
        px = np.atleast_1d(np.asarray(x, float))
        py = np.atleast_1d(np.asarray(y, float))
        lx, ly = self.x, self.y
        if self.closed:
            sx, sy = np.roll(lx, -1) - lx, np.roll(ly, -1) - ly
        else:
            sx, sy = np.r_[np.diff(lx), 0.0], np.r_[np.diff(ly), 0.0]
        seg2 = np.maximum(sx**2 + sy**2, 1e-12)
        s0 = np.empty(len(px))
        for a in range(0, len(px), chunk):
            qx, qy = px[a : a + chunk, None], py[a : a + chunk, None]
            t = np.clip(((qx - lx) * sx + (qy - ly) * sy) / seg2, 0.0, 1.0)
            dist2 = (qx - lx - t * sx) ** 2 + (qy - ly - t * sy) ** 2
            if not self.closed:
                dist2[:, -1] = np.inf
            k = np.argmin(dist2, axis=1)
            s0[a : a + chunk] = self.s[k] + t[np.arange(len(k)), k] * self.h
        s = s0
        for _ in range(3):
            r = self.reference(s)
            tx, ty = np.cos(r["heading"]), np.sin(r["heading"])
            ex, ey = px - r["x"], py - r["y"]
            along = ex * tx + ey * ty
            d = -ex * ty + ey * tx
            s = s + along / np.maximum(1.0 + r["kappa"] * d, 1e-3)
            if not self.closed:
                s = np.clip(s, 0.0, self.length_m)
        r = self.reference(s)
        d = -(px - r["x"]) * np.sin(r["heading"]) + (py - r["y"]) * np.cos(r["heading"])
        if self.closed:
            s = np.mod(s, self.length_m)
        return s, d


def tum_track(track: SurveyTrack, *, bounds: str = "limit", every: int = 1) -> str:
    """The track in the TUM racetrack format (as read by TUM's
    ``global_racetrajectory_optimization``): ``x_m, y_m, w_tr_right_m,
    w_tr_left_m`` per station of the reference line, the widths to the
    track limits (``bounds="limit"``) or to the asphalt's edges
    (``"edge"``), every ``every`` stations, closed (the first station not
    repeated), in the direction of travel, in EPSG:6676 metres. The text
    starts with ``#`` lines: the source, the bounds, and the attribution
    the table carries."""
    if bounds not in ("limit", "edge"):
        raise ValueError(f"bounds must be 'limit' or 'edge', not {bounds!r}")
    left = track.left_limit_m if bounds == "limit" else track.left_m
    right = track.right_limit_m if bounds == "limit" else track.right_m
    keep = np.arange(0, len(track.s), max(1, int(every)))
    attribution = [
        r[1:].strip()
        for r in track.columns.get("__header__", [])  # type: ignore[union-attr]
        if r.startswith("#")
    ][:1]
    lines = [
        "# Fuji Speedway GP course, from data/lapsim/survey/fuji_gp.csv (#251): the reference "
        f"line and the widths to the {'track limits' if bounds == 'limit' else 'asphalt edges'}, "
        f"every {track.h * max(1, int(every)):.3f} m, EPSG:6676, closed, clockwise",
        *(f"# {a}" for a in attribution),
        "# x_m,y_m,w_tr_right_m,w_tr_left_m",
    ]
    for i in keep:
        lines.append(f"{track.x[i]:.4f},{track.y[i]:.4f},{right[i]:.4f},{left[i]:.4f}")
    return "\n".join(lines) + "\n"


_GL_X, _GL_W = np.polynomial.legendre.leggauss(6)


def _clothoid_chord(
    th0: np.ndarray, k0: np.ndarray, k1: np.ndarray, h: float, a: Any, b: Any
) -> tuple[np.ndarray, np.ndarray]:
    """``∫ₐᵇ (cos θ, sin θ) du`` with ``θ(u) = th0 + k0·u + (k1 − k0)·u²/2h``
    (Gauss–Legendre, six points: exact to well under a micrometre over a
    metre of any road)."""
    a = np.broadcast_to(np.asarray(a, float), np.shape(th0))
    b = np.broadcast_to(np.asarray(b, float), np.shape(th0))
    half = 0.5 * (b - a)
    u = (a + half)[..., None] + half[..., None] * _GL_X
    th = th0[..., None] + k0[..., None] * u + (k1 - k0)[..., None] * u * u / (2.0 * h)
    return half * (np.cos(th) @ _GL_W), half * (np.sin(th) @ _GL_W)


def _types(v: Any, n: int) -> np.ndarray:
    if v is None:
        return np.full(n, "edge", dtype=object)
    return np.asarray(v, dtype=object)
