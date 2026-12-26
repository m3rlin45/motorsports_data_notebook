"""The surveyed circuit in its own coordinates: ``s`` meters along the reference line and ``d`` meters
to its left. Curvature is positive to the right, bank with the left edge higher, grade uphill and
vertical curvature in a sag. A line is its offset ``d`` at every station. See
data/lapsim/survey/README.md.
"""

from __future__ import annotations

import hashlib
from io import BytesIO
import re
from dataclasses import dataclass
from functools import cached_property, lru_cache
from pathlib import Path
from typing import Any

import numpy as np

#: What a radian of heading weighs against a meter in finding a fix's first station.
COURSE_M = 30.0
LINE_WINDOW_M = 10.0


@dataclass(frozen=True)
class Circuit:
    """A surveyed circuit's arrays, one row per station; read only. ``surface`` holds curvature,
    grade, vertical curvature, tangent of the bank, limits to the left and right, and how the
    curvature and that tangent change per meter."""

    layout_id: str
    surface: np.ndarray  # (stations, 8)
    gps: np.ndarray  # (stations, 3, 2): latitude, longitude and height as a + b d
    ds: float
    scale: float  # ground meters per meter of the survey's map plane
    fingerprint: str

    @property
    def length(self) -> float:
        return self.ds * len(self.surface)

    @property
    def s(self) -> np.ndarray:
        return np.arange(len(self.surface)) * self.ds

    @cached_property
    def _plan(self) -> tuple[np.ndarray, np.ndarray, Any]:
        """Meters per degree, the coefficients in meters and a search tree over place and heading."""
        from scipy.spatial import cKDTree  # type: ignore[import-untyped]

        scale = 111_320.0 * np.array([1.0, np.cos(np.radians(self.gps[0, 0, 0]))])
        plan = (self.gps[:, :2] - self.gps[0, :2] * [1.0, 0.0]) * scale[:, None]
        ahead = np.roll(plan[..., 0], -1, 0) - np.roll(plan[..., 0], 1, 0)
        ahead /= np.hypot(*ahead.T)[:, None]
        return scale, plan, cKDTree(np.c_[plan[..., 0], COURSE_M * ahead])


@dataclass(frozen=True)
class Here:
    """The circuit at points or under lines, in the direction of travel."""

    grade: np.ndarray
    bank: np.ndarray
    to_left: np.ndarray  # meters to each limit, negative when over
    to_right: np.ndarray
    curvature: np.ndarray  # the reference line's from ``at``, the line's own from ``along``
    vertical_curvature: np.ndarray | None = None
    step: np.ndarray | None = None  # ground meters driven from each station to the next


@lru_cache(maxsize=None)
def load_circuit(layout_id: str, folder: Path | None = None) -> Circuit | None:
    """The circuit of ``layout_id``; None where there is no survey."""
    from ...tire_etl.paths import repo_root

    if not re.fullmatch(r"[a-zA-Z0-9_-]+", layout_id):
        return None
    path = Path(folder or repo_root() / "data" / "lapsim" / "survey") / f"{layout_id}.npz"
    if path.is_symlink() or not path.exists():
        return None
    return read_circuit(layout_id, path.read_bytes())


def read_circuit(layout_id: str, data: bytes) -> Circuit:
    """Load the same numeric tables from an immutable M1 input."""
    with np.load(BytesIO(data), allow_pickle=False) as z:
        surface, gps, ds, scale = z["surface"], z["gps"], float(z["ds"]), float(z["scale"])
    surface.setflags(write=False)
    gps.setflags(write=False)
    digest = hashlib.sha256(data).hexdigest()
    return Circuit(layout_id, surface, gps, ds, scale, digest)


def _read(table: np.ndarray, s: np.ndarray, ds: float) -> np.ndarray:
    """Rows of a per-station table at ``s``: linear between stations, wrapping at the start."""
    i = np.floor(s / ds).astype(np.int64)
    f = (s / ds - i).reshape(np.shape(s) + (1,) * (table.ndim - 1))
    return np.asarray(table[i % len(table)] * (1.0 - f) + table[(i + 1) % len(table)] * f)


def to_gps(circuit: Circuit, s: Any, d: Any) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Latitude, longitude (degrees) and height (m) of points of the circuit."""
    c = _read(circuit.gps, np.asarray(s, float), circuit.ds)
    lat, lon, height = np.moveaxis(c[..., 0] + c[..., 1] * np.asarray(d, float)[..., None], -1, 0)
    return lat, lon, height


def to_circuit(
    circuit: Circuit, lat: Any, lon: Any, course: Any
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """``(s, d, angle)`` of GPS fixes with their compass course (rad); ``angle`` is the direction of
    travel from the circuit's, positive to the left. NaN for a fix with no place on the circuit."""
    lat, lon, course = np.broadcast_arrays(*(np.asarray(v, float) for v in (lat, lon, course)))
    out = np.full((3,) + lat.shape, np.nan)
    ok = np.isfinite(lat) & np.isfinite(lon) & np.isfinite(course)
    if not ok.any():
        return out[0], out[1], out[2]
    scale, plan, tree = circuit._plan
    p = (np.stack([lat[ok], lon[ok]], -1) - circuit.gps[0, :2, 0]) * scale
    way = np.stack([np.cos(course[ok]), np.sin(course[ok])], -1)
    ds, n = circuit.ds, len(plan)
    s = tree.query(np.c_[p, COURSE_M * way])[1] * ds
    for _ in range(40):  # to where the fix is square to the line, a station at most at a time
        i = np.floor(s / ds).astype(np.int64)
        c, step = _read(plan, s, ds), (plan[(i + 1) % n] - plan[i % n]) / ds
        side, off = c[..., 1], p - c[..., 0]
        miss = side[:, 0] * off[:, 1] - side[:, 1] * off[:, 0]
        rate = step[:, 0, 1] * off[:, 1] - step[:, 1, 1] * off[:, 0]
        rate += side[:, 1] * step[:, 0, 0] - side[:, 0] * step[:, 1, 0]
        move = np.clip(miss / rate, -ds, ds)
        if np.abs(move).max() < 1e-9:
            break
        s = s - move
    d = (off * side).sum(-1) / (side * side).sum(-1)
    angle = np.arctan2(step[:, 1, 0], step[:, 0, 0]) - course[ok]
    got = np.stack([s % circuit.length, d, (angle + np.pi) % (2.0 * np.pi) - np.pi])
    got[:, ~(np.hypot(*(off - d[:, None] * side).T) <= 1e-3)] = np.nan
    out[:, ok] = got
    return out[0], out[1], out[2]


def to_line(circuit: Circuit, s: Any, d: Any) -> np.ndarray:
    """One lap's fixes as a line: linear between them, then the cubic that fits each station's
    neighbors within :data:`LINE_WINDOW_M`, which keeps the bends."""
    from scipy.signal import savgol_filter  # type: ignore[import-untyped]

    s, d = np.asarray(s, float), np.asarray(d, float)
    ok = np.isfinite(s) & np.isfinite(d)
    line = np.interp(circuit.s, s[ok], d[ok], period=circuit.length)
    half = int(round(LINE_WINDOW_M / 2.0 / circuit.ds))
    return np.asarray(savgol_filter(line, 2 * half + 1, 3, mode="wrap"))


def at(circuit: Circuit, s: Any, d: Any, angle: Any = 0.0) -> Here:
    """The circuit at any points, for a car travelling at ``angle`` to it."""
    d, angle = np.asarray(d, float), np.asarray(angle, float)
    row = _read(circuit.surface, np.asarray(s, float), circuit.ds)
    curvature, grade, _, cross, left, right, _, cross_slope = np.moveaxis(row, -1, 0)
    rise = (grade + cross_slope * d) / (1.0 + curvature * d)
    cos, sin = np.cos(angle), np.sin(angle)
    return Here(
        grade=rise * cos + cross * sin,
        bank=np.arctan(cross * cos - rise * sin),
        to_left=left - d,
        to_right=right + d,
        curvature=curvature,
    )


def _slope(a: np.ndarray, ds: float) -> np.ndarray:
    return np.asarray((np.roll(a, -1, -1) - np.roll(a, 1, -1)) / (2.0 * ds))


def along(circuit: Circuit, line: Any) -> Here:
    """The circuit under lines ``(..., stations)`` driven all the way round."""
    d, ds = np.asarray(line, float), circuit.ds
    curv, grade, vert, cross, left, right, dcurv, dcross = circuit.surface.T
    d1 = _slope(d, ds)
    d2 = (np.roll(d, -1, -1) - 2.0 * d + np.roll(d, 1, -1)) / ds**2
    q, dq = 1.0 + curv * d, dcurv * d + curv * d1
    w = np.sqrt(q * q + d1 * d1)
    dz = grade + dcross * d + cross * d1
    ddz = vert + _slope(dcross, ds) * d + 2.0 * dcross * d1 + cross * d2
    return Here(
        grade=dz / w,
        bank=np.arctan((cross * q - (grade + dcross * d) / q * d1) / w),
        to_left=left - d,
        to_right=right + d,
        curvature=(curv - (q * d2 - d1 * dq) / w**2) / w,
        vertical_curvature=(ddz * w - dz * (q * dq + d1 * d2) / w) / w**3,
        step=0.5 * (w + np.roll(w, -1, -1)) * ds * circuit.scale,
    )


def tire_lateral_g(lat_g: Any, bank: Any) -> np.ndarray:
    """What the tires hold sideways of a lateral g in the ground frame."""
    return np.asarray(np.asarray(lat_g, float) * np.cos(bank) - np.sin(bank))


def tire_long_g(long_g: Any, grade: Any) -> np.ndarray:
    """What the tires and the drag hold along the circuit of a longitudinal g."""
    return np.asarray(np.asarray(long_g, float) + grade)


def load_terms(
    curvature: Any, grade: Any, vertical_curvature: Any, bank: Any
) -> tuple[np.ndarray, np.ndarray]:
    """``(fixed, per_v2)`` of the load on the tires: ``fixed + v**2 per_v2 / g`` in g."""
    fixed = 1.0 / np.sqrt(1.0 + np.asarray(grade, float) ** 2) * np.cos(bank)
    return np.asarray(fixed), np.asarray(vertical_curvature + curvature * np.sin(bank))
