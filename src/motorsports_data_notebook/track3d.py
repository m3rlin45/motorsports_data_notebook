"""Surveyed tracks in 3D: the asphalt as a surface, its paint and kerbs, and
the terrain round it.

Two package assets per layout, beside the 2D outline
(:mod:`.track_outline`), made by ``just tire-lapsim survey-map-3d``
(:mod:`.tire_model.lapsim.survey_map3d`):

- ``data/track_outlines/3d/<layout>.json``, the track: stations along the
  centre line (chosen so that the centre, both edges and their heights are
  within the asset's tolerance of the surveyed table between them), each
  with the centre and both edges, the height on the centre line, the
  cross-slope and the grade; the painted edge lines and the kerbs as runs of
  width outward of an edge; the pit lanes' blend lines (markings on the
  track: the asphalt beyond one is track, its edge the asphalt's physical
  edge); the line across the track; the pit lane (:class:`PitLane3D`),
  its own stations along its own centre line from where it leaves the track
  to where it rejoins, with the lines painted on it. Made from the committed
  survey tables alone, so it is rebuilt byte for byte.
- ``data/track_outlines/3d/<layout>_terrain.npz``, the ground round the
  track, optional: a triangulated surface from a height model (Fuji's
  survey's ground model, or GSI tiles at Okayama and Sodegaura), joined to the
  road's edges.
  Made from the cached rasters or tiles, which are not committed.

The surveyed layouts include Fuji GP, Okayama, Sodegaura and Suzuka's full course;
each asset carries its own
sources' attribution and credit lines.

The road across a station is a plane: a point ``d`` metres left of the
centre line (negative to the right) is ``z + cross_slope·d`` high, which is
how the survey table's edge heights were measured. Positions are in the
outline's local frame, metres east and north of the layout's gate
(:func:`.track_outline.gate_to_xy`). Nothing here needs more than numpy.

A lap is mapped onto both surfaces (:meth:`Track3D.project`,
:func:`map_lap`): each sample is on the track, in the pit lane or on
neither, by containment (the two share a line at each mouth and do not
overlap), and along a lap a sample cannot cross between them except at a
mouth (:data:`HOP_MAX_M`): beside the pit straight the two lie a pit wall
apart, and a GPS sample that lands across the wall stays on the surface the
car was on.
"""

from __future__ import annotations

import io
import json
import math
import zipfile
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import numpy as np

from .track_outline import (
    COORD_SCALE,
    _RingIndex,
    decode_path,
    encode_path,
    gate_to_latlon,
    gate_to_xy,
)

__all__ = [
    "FORMAT_3D",
    "TERRAIN_FORMAT",
    "MappedLap",
    "Mesh",
    "Opening3D",
    "PitLane3D",
    "Projection",
    "Strip3D",
    "Terrain",
    "Track3D",
    "available_tracks3d",
    "load_terrain",
    "load_track3d",
    "map_lap",
    "resolve_track3d",
    "terrain_from_npz",
    "track3d_from_dict",
    "upward",
    "SURFACES",
]

#: The track asset's format tag; a reader refuses any other.
FORMAT_3D = "motorsports_data_notebook.track_3d/1"
#: The terrain asset's format tag.
TERRAIN_FORMAT = "motorsports_data_notebook.terrain/1"

#: Laps further than this from the centre line are not on the track.
PROJECT_NEAR_M = 80.0
#: Along a lap, a run of samples on the other surface (track or pit lane)
#: than the samples on either side, none of them within :data:`MOUTH_M` of a
#: mouth and shorter than this along the lap, is a GPS sample across the pit
#: wall: it is kept on the surface the car was on.
HOP_MAX_M = 100.0
MOUTH_M = 10.0
#: :attr:`Projection.surface`'s values.
SURFACES = ("track", "pit", "none")


def encode_ints(values: Any, scale: float) -> list[int]:
    """``values × scale`` rounded, the first absolute and the rest
    differences."""
    q = np.round(np.asarray(values, dtype=np.float64) * scale).astype(np.int64)
    out: list[int] = np.r_[q[:1], np.diff(q)].tolist()
    return out


def decode_ints(values: list[int], scale: float) -> np.ndarray:
    """Inverse of :func:`encode_ints`."""
    return np.cumsum(np.asarray(values, dtype=np.int64)) / scale


@dataclass(frozen=True)
class Mesh:
    """A triangle mesh: vertices ``x, y, z`` (metres) and triangles
    ``i, j, k`` (vertex indices, counter-clockwise seen from above)."""

    x: np.ndarray
    y: np.ndarray
    z: np.ndarray
    i: np.ndarray
    j: np.ndarray
    k: np.ndarray

    @property
    def n_triangles(self) -> int:
        return int(len(self.i))


def upward(
    x: np.ndarray, y: np.ndarray, i: np.ndarray, j: np.ndarray, k: np.ndarray
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """``(i, j, k)`` with each triangle wound counter-clockwise seen from
    above (its normal up), so the lighting falls on every face alike."""
    cross = (x[j] - x[i]) * (y[k] - y[i]) - (y[j] - y[i]) * (x[k] - x[i])
    flip = cross < 0
    j2, k2 = j.copy(), k.copy()
    j2[flip], k2[flip] = k[flip], j[flip]
    return i, j2, k2


@dataclass(frozen=True)
class Strip3D:
    """A painted edge line (``kind`` "paint") or a kerb: ``width`` metres
    outward of ``side``'s edge at arc lengths ``s`` (increasing; may run past
    the lap's length where it crosses the start)."""

    kind: str
    side: str
    s: np.ndarray
    width: np.ndarray


@dataclass(frozen=True)
class Opening3D:
    """A pit lane's blend line cutting into the track on ``side`` over
    ``s_from_m``–``s_to_m``: ``offset`` metres left of the centre line
    (negative to the right) at arc lengths ``s`` (increasing; may run past
    the lap's length where it crosses the start). It is a marking: the
    asphalt beyond it, up to the edge, is track."""

    side: str
    s_from_m: float
    s_to_m: float
    s: np.ndarray
    offset: np.ndarray


@dataclass(frozen=True)
class Projection:
    """Points against the track, one value per point.

    Attributes
    ----------
    s : arc length along the survey's centre line (m, from its lap gate).
    d : offset from the centre line, metres to the left (negative right).
    to_left_edge, to_right_edge : distance inward of each edge (m): positive
        on the asphalt side of that edge, negative beyond it.
    z : the road's height at the point (m above the geoid, in the asset's
        heights: ``Track3D.meta["heights"]``; Fuji's JGD2011 vertical,
        Okayama's GSI's 2024 revision), the edge's height carried flat beyond
        an edge.
    grade : the grade along the centre line at ``s`` (rise over run).
    cross_slope : rise over run across the road at ``s``, positive where the
        left side is higher.
    on_asphalt : between the two edges. Where a pit lane's blend line cuts
        into the track the edge is the asphalt's physical edge beyond it, so
        the merge area counts as on the asphalt.
    beyond_blend : how far beyond a pit lane's blend line the point is
        (m, positive on the merge-area side of it, negative on the track's
        side), NaN where no blend line is beside the road.
    surface : ``"track"``, ``"pit"`` (the pit lane) or ``"none"``: the
        surface the point is on, by containment (:meth:`Track3D.project`)
        and, along a lap, continuity (:func:`map_lap`). ``z``, ``grade`` and
        ``cross_slope`` are that surface's; for ``"none"`` the nearer
        surface's, its edge carried flat.
    on_pit_lane : between the pit lane's edges (containment alone).
    pit_s, pit_d : arc length along the pit lane's centre line and offset
        from it (m, to the left), NaN where the pit lane is not within
        :data:`PROJECT_NEAR_M` or the foot is off its ends.
    pit_to_left_edge, pit_to_right_edge : distance inward of the pit
        lane's edges (as ``to_left_edge``).

    Every track value is NaN (``on_asphalt`` False) where a point is more
    than :data:`PROJECT_NEAR_M` from the centre line or was not a position.
    """

    s: np.ndarray
    d: np.ndarray
    to_left_edge: np.ndarray
    to_right_edge: np.ndarray
    z: np.ndarray
    grade: np.ndarray
    cross_slope: np.ndarray
    on_asphalt: np.ndarray
    beyond_blend: np.ndarray
    surface: np.ndarray | None = None
    on_pit_lane: np.ndarray | None = None
    pit_s: np.ndarray | None = None
    pit_d: np.ndarray | None = None
    pit_to_left_edge: np.ndarray | None = None
    pit_to_right_edge: np.ndarray | None = None

    def as_dict(self) -> dict[str, np.ndarray]:
        return {
            k: getattr(self, k) for k in self.__dataclass_fields__ if getattr(self, k) is not None
        }


@dataclass(frozen=True)
class PitProjection:
    """Points against the pit lane (:meth:`PitLane3D.project`), one value per
    point: ``s``, ``d``, ``to_left_edge``, ``to_right_edge``, ``z``,
    ``grade``, ``cross_slope`` as :class:`Projection`'s (NaN where the lane
    is not within :data:`PROJECT_NEAR_M` or the foot is off its ends) and
    ``inside`` (between its edges)."""

    s: np.ndarray
    d: np.ndarray
    to_left_edge: np.ndarray
    to_right_edge: np.ndarray
    z: np.ndarray
    grade: np.ndarray
    cross_slope: np.ndarray
    inside: np.ndarray


def _open_tangents(x: np.ndarray, y: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """Unit tangents of an open line at its points (central differences,
    one-sided at the ends)."""
    n = len(x)
    i = np.arange(n)
    a, b = np.clip(i - 1, 0, n - 1), np.clip(i + 1, 0, n - 1)
    tx, ty = x[b] - x[a], y[b] - y[a]
    k = np.maximum(np.hypot(tx, ty), 1e-12)
    return tx / k, ty / k


@dataclass
class PitLane3D:
    """A pit lane in 3D: stations along its own centre line (``s`` from the
    pit entry's mouth to the pit exit's), each with the centre, both edges,
    the height, cross-slope and grade and the track's arc length at its foot
    (``track_s``); across a station the lane is a plane, as the track. The
    left edge starts and ends on the track's right edge and runs along it
    across each mouth (``joins``: the lane's and the track's arc lengths
    there), so the lane's ribbon and the track's share that line.
    ``lane_line`` is the line between the fast lane and the working lane
    along the garages (``(s, offset)`` runs, metres left of the centre
    line), ``lines`` the lines painted across the lane."""

    s: np.ndarray
    cx: np.ndarray
    cy: np.ndarray
    lx: np.ndarray
    ly: np.ndarray
    rx: np.ndarray
    ry: np.ndarray
    z: np.ndarray
    cross_slope: np.ndarray
    grade: np.ndarray
    track_s: np.ndarray
    lane_line: list[tuple[np.ndarray, np.ndarray]] = field(default_factory=list)
    lines: list[dict[str, Any]] = field(default_factory=list)
    joins: list[dict[str, Any]] = field(default_factory=list)
    meta: dict[str, Any] = field(default_factory=dict)

    @property
    def length_m(self) -> float:
        return float(self.s[-1])

    @property
    def normal(self) -> tuple[np.ndarray, np.ndarray]:
        """Each station's unit vector across the lane, to the left (from the
        centre line's direction: at the entry's first station the lane has
        no width)."""
        tx, ty = _open_tangents(self.cx, self.cy)
        return -ty, tx

    @property
    def left_m(self) -> np.ndarray:
        nx, ny = self.normal
        return np.asarray((self.lx - self.cx) * nx + (self.ly - self.cy) * ny, dtype=np.float64)

    @property
    def right_m(self) -> np.ndarray:
        nx, ny = self.normal
        return np.asarray((self.cx - self.rx) * nx + (self.cy - self.ry) * ny, dtype=np.float64)

    def edge_z(self, side: str) -> np.ndarray:
        if side == "left":
            v = self.z + self.cross_slope * self.left_m
        else:
            v = self.z - self.cross_slope * self.right_m
        return np.asarray(v, dtype=np.float64)

    def section(self, s: Any) -> dict[str, np.ndarray]:
        """The lane across arc lengths ``s`` (held at its ends), as
        :meth:`Track3D.section`."""
        ss = np.asarray(s, dtype=np.float64)

        def lerp(v: np.ndarray) -> np.ndarray:
            return np.asarray(np.interp(ss, self.s, v), dtype=np.float64)

        nx0, ny0 = self.normal
        nx, ny = lerp(nx0), lerp(ny0)
        k = np.maximum(np.hypot(nx, ny), 1e-9)
        return {
            "cx": lerp(self.cx),
            "cy": lerp(self.cy),
            "nx": nx / k,
            "ny": ny / k,
            "left": lerp(self.left_m),
            "right": lerp(self.right_m),
            "z": lerp(self.z),
            "cross_slope": lerp(self.cross_slope),
            "grade": lerp(self.grade),
            "track_s": lerp(self.track_s),
        }

    def point(self, s: Any, d: Any, lift: float = 0.0) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        """``(x, y, z)`` of the lane ``d`` metres left of its centre line at
        arc length ``s``, ``lift`` metres above its plane."""
        sec = self.section(s)
        d = np.asarray(d, dtype=np.float64)
        return (
            sec["cx"] + sec["nx"] * d,
            sec["cy"] + sec["ny"] * d,
            sec["z"] + sec["cross_slope"] * d + lift,
        )

    def ribbon(self) -> Mesh:
        """The lane's surface: a quad between each pair of stations, edge to
        edge (open: no quad from the last station back to the first; where
        the lane has no width, at the mouths' outer ends, a triangle)."""
        n = len(self.s)
        x = np.r_[self.lx, self.rx]
        y = np.r_[self.ly, self.ry]
        z = np.r_[self.edge_z("left"), self.edge_z("right")]
        a = np.arange(n - 1)
        b = a + 1
        i = np.r_[a, a]
        j = np.r_[a + n, b + n]
        k = np.r_[b + n, b]
        area = (x[j] - x[i]) * (y[k] - y[i]) - (y[j] - y[i]) * (x[k] - x[i])
        keep = np.abs(area) > 1e-6
        i, j, k = upward(x, y, i[keep], j[keep], k[keep])
        return Mesh(x, y, z, i, j, k)

    def polygon(self) -> np.ndarray:
        """The lane's outline, ``(n, 2)``: the left edge, then the right
        edge back."""
        return np.column_stack([np.r_[self.lx, self.rx[::-1]], np.r_[self.ly, self.ry[::-1]]])

    def lane_line_points(self, lift: float = 0.0) -> list[tuple[np.ndarray, ...]]:
        """The line between the fast lane and the working lane, ``(x, y, z)``
        per run, every half metre."""
        out: list[tuple[np.ndarray, ...]] = []
        for ls, off in self.lane_line:
            ss = np.arange(ls[0], ls[-1] + 1e-9, 0.5)
            out.append(self.point(ss, np.interp(ss, ls, off), lift))
        return out

    def across(self, s: float, half_m: float = 0.3, lift: float = 0.0) -> Mesh:
        """A band across the lane, edge to edge, at arc length ``s`` (a line
        painted across it)."""
        ss = np.array([s - half_m, s + half_m])
        sec = self.section(ss)
        xl, yl, zl = self.point(ss, sec["left"], lift)
        xr, yr, zr = self.point(ss, -sec["right"], lift)
        x, y, z = np.r_[xl, xr], np.r_[yl, yr], np.r_[zl, zr]
        i, j, k = upward(x, y, np.array([0, 0]), np.array([2, 3]), np.array([3, 1]))
        return Mesh(x, y, z, i, j, k)

    def at_join(self, s: Any) -> np.ndarray:
        """Whether arc lengths ``s`` are within :data:`MOUTH_M` of a mouth."""
        ss = np.asarray(s, dtype=np.float64)
        out = np.zeros(ss.shape, bool)
        for j in self.joins:
            out |= (ss >= float(j["s_from_m"]) - MOUTH_M) & (ss <= float(j["s_to_m"]) + MOUTH_M)
        return out

    def project(self, x: Any, y: Any) -> PitProjection:
        """Points in the local frame against the lane (:class:`PitProjection`)."""
        from .track_outline import inside_polygon

        x = np.asarray(x, dtype=np.float64).ravel()
        y = np.asarray(y, dtype=np.float64).ravel()
        m = len(x)
        ax, ay = self.cx[:-1], self.cy[:-1]
        dx, dy = np.diff(self.cx), np.diff(self.cy)
        ll = np.maximum(dx**2 + dy**2, 1e-12)
        seg_s = self.s[:-1]
        seg_len = np.diff(self.s)
        s_out = np.full(m, np.nan)
        d_out = np.full(m, np.nan)
        good = np.flatnonzero(np.isfinite(x) & np.isfinite(y))
        for c in range(0, len(good), 2000):
            k = good[c : c + 2000]
            px, py = x[k, None], y[k, None]
            t = ((px - ax) * dx + (py - ay) * dy) / ll
            tc = np.clip(t, 0.0, 1.0)
            d2 = (px - ax - tc * dx) ** 2 + (py - ay - tc * dy) ** 2
            j = np.argmin(d2, axis=1)
            r = np.arange(len(k))
            tj = t[r, j]
            off_end = ((j == 0) & (tj < 0)) | ((j == len(ax) - 1) & (tj > 1))
            near = (d2[r, j] <= PROJECT_NEAR_M**2) & ~off_end
            cross = (dx[j] * (py[:, 0] - ay[j]) - dy[j] * (px[:, 0] - ax[j])) / np.sqrt(ll[j])
            s_out[k] = np.where(near, seg_s[j] + np.clip(tj, 0.0, 1.0) * seg_len[j], np.nan)
            d_out[k] = np.where(near, cross, np.nan)
        sec = self.section(np.nan_to_num(s_out))
        lim = np.clip(d_out, -sec["right"], sec["left"])
        inside = np.zeros(m, bool)
        if len(good):
            inside[good] = inside_polygon(x[good], y[good], self.polygon())
        return PitProjection(
            s=s_out,
            d=d_out,
            to_left_edge=sec["left"] - d_out,
            to_right_edge=d_out + sec["right"],
            z=sec["z"] + sec["cross_slope"] * lim + 0 * d_out,
            grade=sec["grade"] + 0 * d_out,
            cross_slope=sec["cross_slope"] + 0 * d_out,
            inside=inside,
        )


@dataclass
class Track3D:
    """A surveyed track in 3D (see the module's docstring). Station arrays
    are in the local frame of :attr:`gate`, the closing station not
    repeated."""

    layout_id: str
    name: str
    credit: str
    attribution: str
    gate: tuple[float, float]
    lap_m: float
    s: np.ndarray
    cx: np.ndarray
    cy: np.ndarray
    lx: np.ndarray
    ly: np.ndarray
    rx: np.ndarray
    ry: np.ndarray
    z: np.ndarray
    cross_slope: np.ndarray
    grade: np.ndarray
    strips: list[Strip3D] = field(default_factory=list)
    openings: list[Opening3D] = field(default_factory=list)
    sf_s: float | None = None
    sf_label: str = ""
    meta: dict[str, Any] = field(default_factory=dict)
    pit: PitLane3D | None = None
    crossing: tuple[float, float] | None = None
    crossing_half_m: float = 0.0
    raised: list[tuple[float, float]] = field(default_factory=list)
    _centre_index: Any = field(default=None, init=False, repr=False, compare=False)

    # ------------------------------------------------------------- frame

    def to_xy(self, lat: Any, lon: Any) -> tuple[np.ndarray, np.ndarray]:
        return gate_to_xy(self.gate, lat, lon)

    def to_latlon(self, x: Any, y: Any) -> tuple[np.ndarray, np.ndarray]:
        return gate_to_latlon(self.gate, x, y)

    # ------------------------------------------------------------- stations

    @property
    def normal(self) -> tuple[np.ndarray, np.ndarray]:
        """Each station's unit vector across the road, to the left."""
        nx, ny = self.lx - self.rx, self.ly - self.ry
        k = np.maximum(np.hypot(nx, ny), 1e-9)
        return nx / k, ny / k

    @property
    def left_m(self) -> np.ndarray:
        """Each station's left edge, metres left of the centre line."""
        nx, ny = self.normal
        return np.asarray((self.lx - self.cx) * nx + (self.ly - self.cy) * ny, dtype=np.float64)

    @property
    def right_m(self) -> np.ndarray:
        """Each station's right edge, metres right of the centre line."""
        nx, ny = self.normal
        return np.asarray((self.cx - self.rx) * nx + (self.cy - self.ry) * ny, dtype=np.float64)

    def edge_z(self, side: str) -> np.ndarray:
        """The stations' heights at ``side``'s edge."""
        if side == "left":
            v = self.z + self.cross_slope * self.left_m
        else:
            v = self.z - self.cross_slope * self.right_m
        return np.asarray(v, dtype=np.float64)

    def _lerp(self, s: Any, v: np.ndarray) -> np.ndarray:
        ss = np.mod(np.asarray(s, dtype=np.float64), self.lap_m)
        return np.asarray(np.interp(ss, self.s, v, period=self.lap_m), dtype=np.float64)

    def section(self, s: Any) -> dict[str, np.ndarray]:
        """The road across arc lengths ``s``: centre ``cx, cy``, unit normal
        ``nx, ny`` (to the left), ``left``/``right`` edge offsets, centre
        height ``z``, ``cross_slope`` and ``grade``, linear between
        stations (the edges themselves interpolated, the normal from one to
        the other)."""
        cx, cy = self._lerp(s, self.cx), self._lerp(s, self.cy)
        lx, ly = self._lerp(s, self.lx), self._lerp(s, self.ly)
        rx, ry = self._lerp(s, self.rx), self._lerp(s, self.ry)
        nx, ny = lx - rx, ly - ry
        k = np.maximum(np.hypot(nx, ny), 1e-9)
        nx, ny = nx / k, ny / k
        return {
            "cx": cx,
            "cy": cy,
            "nx": nx,
            "ny": ny,
            "left": (lx - cx) * nx + (ly - cy) * ny,
            "right": (cx - rx) * nx + (cy - ry) * ny,
            "z": self._lerp(s, self.z),
            "cross_slope": self._lerp(s, self.cross_slope),
            "grade": self._lerp(s, self.grade),
        }

    def point(self, s: Any, d: Any, lift: float = 0.0) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        """``(x, y, z)`` of the road ``d`` metres left of the centre line at
        arc length ``s`` (on the road's plane, ``lift`` metres above it)."""
        sec = self.section(s)
        d = np.asarray(d, dtype=np.float64)
        return (
            sec["cx"] + sec["nx"] * d,
            sec["cy"] + sec["ny"] * d,
            sec["z"] + sec["cross_slope"] * d + lift,
        )

    def edge_offset(self, side: str, s: Any) -> np.ndarray:
        """``side``'s edge at ``s``, metres left of the centre line."""
        sec = self.section(s)
        return sec["left"] if side == "left" else -sec["right"]

    def blend_offset(self, s: Any) -> tuple[np.ndarray, np.ndarray]:
        """The pit lanes' blend lines at arc lengths ``s``: ``(offset,
        sign)``, the line in metres left of the centre line and +1 where it
        cuts in on the left, -1 on the right (NaN and 0 where there is
        none)."""
        ss = np.mod(np.asarray(s, dtype=np.float64), self.lap_m)
        off = np.full(ss.shape, np.nan)
        sign = np.zeros(ss.shape)
        for op in self.openings:
            for shift in (0.0, -self.lap_m):
                u = ss - shift
                inside = (u >= op.s[0]) & (u <= op.s[-1])
                if inside.any():
                    off[inside] = np.interp(u[inside], op.s, op.offset)
                    sign[inside] = 1.0 if op.side == "left" else -1.0
        return off, sign

    def strip_extent(self, side: str, s: Any) -> np.ndarray:
        """How far the paint or kerb reaches outward of ``side``'s edge at
        arc lengths ``s`` (0 where there is neither)."""
        ss = np.mod(np.asarray(s, dtype=np.float64), self.lap_m)
        out = np.zeros_like(ss)
        for st in self.strips:
            if st.side != side:
                continue
            for shift in (0.0, -self.lap_m):
                u = ss - shift
                inside = (u >= st.s[0]) & (u <= st.s[-1])
                if inside.any():
                    w = np.interp(u[inside], st.s, st.width)
                    out[inside] = np.maximum(out[inside], w)
        return out

    # ------------------------------------------------------------- meshes

    def ribbon(self) -> Mesh:
        """The asphalt: a quad between each pair of stations, edge to
        edge, the edges at their surveyed heights."""
        n = len(self.s)
        x = np.r_[self.lx, self.rx]
        y = np.r_[self.ly, self.ry]
        z = np.r_[self.edge_z("left"), self.edge_z("right")]
        a = np.arange(n)
        b = (a + 1) % n
        i = np.r_[a, a]
        j = np.r_[a + n, b + n]
        k = np.r_[b + n, b]
        i, j, k = upward(x, y, i, j, k)
        return Mesh(x, y, z, i, j, k)

    def strip_mesh(
        self,
        strips: list[Strip3D],
        *,
        lift: float = 0.0,
        step_m: float = 0.5,
        stripe_m: float | None = None,
    ) -> tuple[Mesh, np.ndarray]:
        """The strips as one mesh on the road's plane continued outward,
        ``lift`` metres above it, and each triangle's stripe (0 or 1: which
        ``stripe_m`` of arc length it lies in; all 0 without)."""
        xs: list[np.ndarray] = []
        ys: list[np.ndarray] = []
        zs: list[np.ndarray] = []
        tri: list[np.ndarray] = []
        parity: list[np.ndarray] = []
        base = 0
        for st in strips:
            a, b = float(st.s[0]), float(st.s[-1])
            m = max(2, int(math.ceil((b - a) / step_m)) + 1)
            ss = np.linspace(a, b, m)
            if stripe_m:
                cuts = np.arange(math.ceil(a / stripe_m), math.floor(b / stripe_m) + 1) * stripe_m
                ss = np.unique(np.r_[ss, cuts[(cuts > a) & (cuts < b)]])
                m = len(ss)
            w = np.interp(ss, st.s, st.width)
            sign = 1.0 if st.side == "left" else -1.0
            d_in = self.edge_offset(st.side, ss)
            d_out = d_in + sign * w
            xi, yi, zi = self.point(ss, d_in, lift)
            xo, yo, zo = self.point(ss, d_out, lift)
            xs += [xi, xo]
            ys += [yi, yo]
            zs += [zi, zo]
            q = np.arange(m - 1) + base
            tri.append(np.c_[q, q + m, q + m + 1])
            tri.append(np.c_[q, q + m + 1, q + 1])
            mid = 0.5 * (ss[:-1] + ss[1:])
            p = (np.floor(mid / stripe_m).astype(np.int64) % 2) if stripe_m else 0 * mid
            parity += [p, p]
            base += 2 * m
        if not tri:
            e = np.zeros(0)
            ei = np.zeros(0, dtype=np.int64)
            return Mesh(e, e, e, ei, ei, ei), ei
        x, y, z = np.concatenate(xs), np.concatenate(ys), np.concatenate(zs)
        t = np.concatenate(tri)
        i, j, k = upward(x, y, t[:, 0], t[:, 1], t[:, 2])
        return Mesh(x, y, z, i, j, k), np.concatenate(parity).astype(np.int64)

    def across(self, s: float, half_m: float = 0.3, lift: float = 0.0) -> Mesh:
        """A band across the road, edge to edge, ``2·half_m`` long, centred
        on arc length ``s`` (the painted line across the track)."""
        ss = np.array([s - half_m, s + half_m])
        sec = self.section(ss)
        xl, yl, zl = self.point(ss, sec["left"], lift)
        xr, yr, zr = self.point(ss, -sec["right"], lift)
        x, y, z = np.r_[xl, xr], np.r_[yl, yr], np.r_[zl, zr]
        i, j, k = upward(x, y, np.array([0, 0]), np.array([2, 3]), np.array([3, 1]))
        return Mesh(x, y, z, i, j, k)

    # ------------------------------------------------------------- laps

    def elevated(self, s: Any) -> np.ndarray:
        """Stations where the road passes above the bare-earth terrain."""
        pos = np.mod(np.asarray(s, float), self.lap_m)
        out = np.zeros(pos.shape, bool)
        for start, stop in self.raised:
            out |= np.mod(pos - start, self.lap_m) <= stop - start
        return out

    def _locate_crossing(
        self, x: np.ndarray, y: np.ndarray, good: np.ndarray, use_order: bool
    ) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
        """Project each crossover pass separately and resolve ambiguous
        samples from their neighbouring lap stations when available."""
        assert self.crossing is not None
        mid = self.section(self.crossing[0])
        idx = np.flatnonzero(good & (np.hypot(x - mid["cx"], y - mid["cy"]) < 25.0))
        d, seg, t, side = self._centre_index.locate(x[good], y[good])
        if idx.size == 0:
            return d, seg, t, side
        station_step = np.mod(np.roll(self.s, -1) - self.s, self.lap_m)
        segment_mid = self.s + station_step * 0.5
        candidates = []
        for st in self.crossing:
            delta = (segment_mid - st + self.lap_m / 2) % self.lap_m - self.lap_m / 2
            candidates.append(
                self._centre_index.locate(
                    x[idx], y[idx], allowed=np.abs(delta) <= self.crossing_half_m
                )
            )
        dist, segments, fractions, sides = (np.stack(v) for v in zip(*candidates, strict=True))
        stations = self.s[segments] + fractions * station_step[segments]
        sec = self.section(stations)
        offs = sides * dist
        edge_error = np.maximum(offs - sec["left"], -offs - sec["right"])
        inside = edge_error <= 0
        # Unordered XY has no deck identity in the overlap. Prefer asphalt
        # containment and otherwise use the closest centre line.
        choose = np.argmin(np.where(inside, dist, dist + PROJECT_NEAR_M), axis=0)
        if use_order:
            valid = np.flatnonzero(good)
            near = np.searchsorted(valid, idx)
            best_s = self.s[seg] + t * station_step[seg]
            step_m = np.hypot(np.diff(x[idx]), np.diff(y[idx]))
            breaks = np.flatnonzero((np.diff(near) > 1) | (step_m >= self.crossing_half_m)) + 1
            for run in np.split(np.arange(len(idx)), breaks):
                start, stop = run[0], run[-1]
                cost = np.mean(dist[:, run], axis=1)
                for boundary, step in ((start, -1), (stop, 1)):
                    k = near[boundary] + step
                    sample = idx[boundary]
                    if 0 <= k < len(valid):
                        anchor = valid[k]
                        gap = np.hypot(x[sample] - x[anchor], y[sample] - y[anchor])
                        if gap < self.crossing_half_m and np.isfinite(d[k]):
                            delta = np.abs(stations[:, boundary] - best_s[k])
                            cost += np.maximum(np.minimum(delta, self.lap_m - delta) - gap, 0)
                # A sequence beginning and ending within the overlap can
                # still identify the pass from its direction of travel.
                vx, vy = x[idx[stop]] - x[idx[start]], y[idx[stop]] - y[idx[start]]
                if np.hypot(vx, vy) > 2.0:
                    k = segments[:, run[len(run) // 2]]
                    tx, ty = self._centre_index.dx[k], self._centre_index.dy[k]
                    cost -= (tx * vx + ty * vy) / np.hypot(tx, ty)
                choose[run] = int(np.argmin(cost))
        near = np.searchsorted(np.flatnonzero(good), idx)
        cols = np.arange(len(idx))
        for out, values in zip((d, seg, t, side), (dist, segments, fractions, sides), strict=True):
            out[near] = values[choose, cols]
        return d, seg, t, side

    def project(
        self, x: Any, y: Any, *, continuity: bool = False, grounded: bool = False
    ) -> Projection:
        """Points in the local frame against the track (:class:`Projection`).

        Ordered samples can identify the pass through a crossover with
        ``continuity``. Terrain construction uses ``grounded`` to project only
        against portions of the road that meet the ground.
        """
        x = np.asarray(x, dtype=np.float64).ravel()
        y = np.asarray(y, dtype=np.float64).ravel()
        if self._centre_index is None:
            ring = np.column_stack([self.cx, self.cy])
            self._centre_index = _RingIndex(ring, near_m=PROJECT_NEAR_M)
        good = np.isfinite(x) & np.isfinite(y)
        d = np.full(len(x), np.inf)
        seg = np.zeros(len(x), dtype=np.int64)
        t = np.zeros(len(x))
        side = np.zeros(len(x))
        if good.any():
            if grounded and self.raised:
                ds_seg = np.mod(np.roll(self.s, -1) - self.s, self.lap_m)
                allowed = ~self.elevated(self.s + 0.5 * ds_seg)
                hit = self._centre_index.locate(x[good], y[good], allowed=allowed)
            elif self.crossing is not None:
                hit = self._locate_crossing(x, y, good, continuity)
            else:
                hit = self._centre_index.locate(x[good], y[good])
            d[good], seg[good], t[good], side[good] = hit
        far = ~np.isfinite(d)
        nxt = (seg + 1) % len(self.s)
        ds = np.mod(self.s[nxt] - self.s[seg], self.lap_m)
        s = np.mod(self.s[seg] + t * ds, self.lap_m)
        if grounded and self.raised:
            side = np.where(side == 0.0, 1.0, side)
        dd = side * np.where(far, 0.0, d)
        sec = self.section(s)
        lim = np.clip(dd, -sec["right"], sec["left"])
        nan = np.where(far, np.nan, 1.0)
        to_left = sec["left"] - dd
        to_right = dd + sec["right"]
        blend, bsign = self.blend_offset(s)
        beyond = bsign * (dd - blend)
        on = (to_left >= 0) & (to_right >= 0) & ~far
        z = (sec["z"] + sec["cross_slope"] * lim) * nan
        grade = sec["grade"] * nan
        cs = sec["cross_slope"] * nan
        surface = np.where(on, "track", "none").astype("<U5")
        extra: dict[str, Any] = {}
        if self.pit is not None:
            pp = self.pit.project(x, y)
            in_pit = pp.inside & ~on
            surface[in_pit] = "pit"
            # off both: the nearer surface's height (its edge carried flat)
            out_track = np.where(far, np.inf, np.maximum(-to_left, -to_right))
            out_pit = np.where(
                np.isfinite(pp.d), np.maximum(-pp.to_left_edge, -pp.to_right_edge), np.inf
            )
            use = in_pit | (~on & ~pp.inside & (out_pit < out_track))
            z = np.where(use, pp.z, z)
            grade = np.where(use, pp.grade, grade)
            cs = np.where(use, pp.cross_slope, cs)
            extra = {
                "on_pit_lane": pp.inside,
                "pit_s": pp.s,
                "pit_d": pp.d,
                "pit_to_left_edge": pp.to_left_edge,
                "pit_to_right_edge": pp.to_right_edge,
            }
        return Projection(
            s=s * nan,
            d=dd * nan,
            to_left_edge=to_left * nan,
            to_right_edge=to_right * nan,
            z=z,
            grade=grade,
            cross_slope=cs,
            on_asphalt=on,
            beyond_blend=beyond * nan,
            surface=surface,
            **extra,
        )

    def _from_pit(self, pr: Projection, idx: np.ndarray, x: np.ndarray, y: np.ndarray) -> None:
        """Samples ``idx`` of ``pr`` given the pit lane's height, grade and
        cross-slope (in place)."""
        assert self.pit is not None
        pp = self.pit.project(x[idx], y[idx])
        pr.z[idx] = pp.z
        pr.grade[idx] = pp.grade
        pr.cross_slope[idx] = pp.cross_slope

    def _from_track(self, pr: Projection, idx: np.ndarray) -> None:
        sec = self.section(np.nan_to_num(pr.s[idx]))
        lim = np.clip(pr.d[idx], -sec["right"], sec["left"])
        pr.z[idx] = sec["z"] + sec["cross_slope"] * lim
        pr.grade[idx] = sec["grade"]
        pr.cross_slope[idx] = sec["cross_slope"]

    def continuous(self, pr: Projection, x: np.ndarray, y: np.ndarray) -> Projection:
        """A lap's projection (samples in order) with the surfaces held to
        continuity: a run of samples on the track between runs in the pit
        lane, or the other way round, none of it within :data:`MOUTH_M` of a
        mouth and shorter than :data:`HOP_MAX_M` along the lap, is a GPS
        sample across the pit wall and is put back on the surface the car
        was on (with that surface's height, grade and cross-slope; its
        offsets are left as measured, outside that surface's edges)."""
        if self.pit is None or pr.surface is None or pr.pit_s is None:
            return pr
        surf = pr.surface.copy()
        idx = np.flatnonzero(surf != "none")
        if idx.size == 0:
            return pr
        lab = surf[idx]
        step = np.r_[0.0, np.hypot(np.diff(x[idx]), np.diff(y[idx]))]
        dist = np.cumsum(np.nan_to_num(step))
        mouth = self.pit.at_join(np.nan_to_num(pr.pit_s[idx], nan=-1e9)) & np.isfinite(
            pr.pit_s[idx]
        )
        cuts = np.flatnonzero(lab[1:] != lab[:-1]) + 1
        starts = np.r_[0, cuts]
        stops = np.r_[cuts, len(lab)]
        new = lab.copy()
        for r, (a, b) in enumerate(zip(starts, stops)):
            if r == 0 or r + 1 == len(starts):
                continue  # the lap's first or last run: nothing on one side of it
            prev, nxt = lab[starts[r - 1]], lab[starts[r + 1]]
            if prev != nxt or lab[a] == prev:
                continue
            if mouth[a:b].any() or (a > 0 and mouth[a - 1]) or (b < len(lab) and mouth[b]):
                continue
            if dist[b - 1] - dist[a] >= HOP_MAX_M:
                continue
            new[a:b] = prev
        moved = idx[new != lab]
        if moved.size == 0:
            return pr
        fields: dict[str, Any] = {
            k: (v.copy() if v is not None else None) for k, v in vars(pr).items()
        }
        out = Projection(**fields)
        assert out.surface is not None
        out.surface[moved] = new[new != lab]
        to_pit = moved[out.surface[moved] == "pit"]
        to_track = moved[out.surface[moved] == "track"]
        if to_pit.size:
            self._from_pit(out, to_pit, x, y)
        if to_track.size:
            self._from_track(out, to_track)
        return out

    def map_lap(
        self,
        lat: Any,
        lon: Any,
        shift_m: tuple[float, float] | None = None,
        *,
        continuity: bool = True,
    ) -> Projection:
        """A lap's GPS positions against the track (:class:`Projection`, one
        value per sample, NaN where a sample has no position), after moving
        them by ``shift_m`` (metres east, north; e.g.
        :func:`.track_outline.fit_shift`'s): shifted positions are no longer
        the raw GPS. The samples are taken to be in order, and with
        ``continuity`` the surfaces are held to it (:meth:`continuous`)."""
        lat = np.asarray(lat, dtype=np.float64).ravel()
        lon = np.asarray(lon, dtype=np.float64).ravel()
        bad = ~(np.isfinite(lat) & np.isfinite(lon)) | (lat == 0.0) | (lon == 0.0)
        x, y = self.to_xy(np.where(bad, np.nan, lat), np.where(bad, np.nan, lon))
        if shift_m is not None:
            x, y = x + float(shift_m[0]), y + float(shift_m[1])
        pr = self.project(x, y, continuity=continuity)
        return self.continuous(pr, x, y) if continuity else pr


@dataclass
class Terrain:
    """The ground round a track: vertices in the track's local frame
    (metres) and triangles."""

    x: np.ndarray
    y: np.ndarray
    z: np.ndarray
    tri: np.ndarray
    credit: str
    attribution: str
    meta: dict[str, Any] = field(default_factory=dict)

    @property
    def mesh(self) -> Mesh:
        return Mesh(self.x, self.y, self.z, self.tri[:, 0], self.tri[:, 1], self.tri[:, 2])


# ------------------------------------------------------------------ assets


def _asset_dir() -> Path:
    return Path(__file__).parent / "data" / "track_outlines" / "3d"


def track3d_from_dict(doc: dict[str, Any]) -> Track3D:
    """A :class:`Track3D` from the asset's JSON document."""
    if doc.get("format") != FORMAT_3D:
        raise ValueError(f"not a 3D track ({doc.get('format')!r}, expected {FORMAT_3D!r})")
    gate = (float(doc["gate"]["lat"]), float(doc["gate"]["lon"]))
    st = doc["stations"]

    def xy(path: dict[str, list[int]]) -> tuple[np.ndarray, np.ndarray]:
        lat, lon = decode_path(path)
        return gate_to_xy(gate, lat, lon)

    cx, cy = xy(st["centre"])
    lx, ly = xy(st["left"])
    rx, ry = xy(st["right"])
    strips = [
        Strip3D(
            p["kind"], p["side"], decode_ints(p["s_mm"], 1000.0), decode_ints(p["width_mm"], 1000.0)
        )
        for p in doc.get("strips", [])
    ]
    sf = doc.get("sf_line")
    pit = doc.get("pit_lane")
    crossing = doc.get("crossing")
    pit3d = None
    if pit:
        ps = pit["stations"]
        pcx, pcy = xy(ps["centre"])
        plx, ply = xy(ps["left"])
        prx, pry = xy(ps["right"])
        pit3d = PitLane3D(
            s=decode_ints(ps["s_mm"], 1000.0),
            cx=pcx,
            cy=pcy,
            lx=plx,
            ly=ply,
            rx=prx,
            ry=pry,
            z=decode_ints(ps["z_mm"], 1000.0),
            cross_slope=np.asarray(ps["cross_slope_1e4"], dtype=np.float64) / 1e4,
            grade=np.asarray(ps["grade_1e4"], dtype=np.float64) / 1e4,
            track_s=decode_ints(ps["track_s_mm"], 1000.0),
            lane_line=[
                (decode_ints(r["s_mm"], 1000.0), decode_ints(r["offset_mm"], 1000.0))
                for r in pit.get("lane_line", [])
            ],
            lines=list(pit.get("lines", [])),
            joins=list(pit.get("joins", [])),
            meta=dict(pit.get("meta", {})),
        )
    return Track3D(
        layout_id=doc["layout_id"],
        name=doc["name"],
        credit=doc["credit"],
        attribution=doc["attribution"],
        gate=gate,
        lap_m=float(doc["meta"]["lap_m"]),
        s=decode_ints(st["s_mm"], 1000.0),
        cx=cx,
        cy=cy,
        lx=lx,
        ly=ly,
        rx=rx,
        ry=ry,
        z=decode_ints(st["z_mm"], 1000.0),
        cross_slope=np.asarray(st["cross_slope_1e4"], dtype=np.float64) / 1e4,
        grade=np.asarray(st["grade_1e4"], dtype=np.float64) / 1e4,
        strips=strips,
        openings=[
            Opening3D(
                o["side"],
                float(o["s_from_m"]),
                float(o["s_to_m"]),
                decode_ints(o["s_mm"], 1000.0),
                decode_ints(o["offset_mm"], 1000.0),
            )
            for o in doc.get("openings", [])
        ],
        sf_s=float(sf["s_m"]) if sf else None,
        sf_label=sf.get("label", "") if sf else "",
        meta=doc.get("meta", {}),
        pit=pit3d,
        crossing=(float(crossing["lower_s_m"]), float(crossing["upper_s_m"])) if crossing else None,
        crossing_half_m=float(crossing["half_m"]) if crossing else 0.0,
        raised=[(float(a), float(b)) for a, b in doc.get("raised", [])],
    )


def available_tracks3d() -> list[str]:
    """The layout ids that have a 3D track in the package."""
    d = _asset_dir()
    return sorted(p.stem for p in d.glob("*.json")) if d.is_dir() else []


_CACHE: dict[str, Track3D] = {}
_TERRAIN_CACHE: dict[str, Terrain | None] = {}


def load_track3d(layout_id: str | Path) -> Track3D:
    """The packaged 3D track of ``layout_id``, or one read from a path."""
    if isinstance(layout_id, Path) or str(layout_id).endswith(".json"):
        return track3d_from_dict(json.loads(Path(layout_id).read_text(encoding="utf-8")))
    key = str(layout_id)
    if key not in _CACHE:
        path = _asset_dir() / f"{key}.json"
        if not path.exists():
            raise KeyError(f"no 3D track for {key!r} (have {available_tracks3d()})")
        _CACHE[key] = track3d_from_dict(json.loads(path.read_text(encoding="utf-8")))
    return _CACHE[key]


def terrain_from_npz(data: bytes | Path) -> Terrain:
    """A :class:`Terrain` from the asset's bytes (or its path)."""
    raw = Path(data).read_bytes() if isinstance(data, Path) else data
    with np.load(io.BytesIO(raw), allow_pickle=False) as z:
        meta = json.loads(bytes(z["meta"]).decode("utf-8"))
        if meta.get("format") != TERRAIN_FORMAT:
            raise ValueError(f"not a terrain ({meta.get('format')!r}, expected {TERRAIN_FORMAT!r})")
        xy_scale = float(meta["xy_scale"])
        z_scale = float(meta["z_scale"])
        return Terrain(
            x=z["x"].astype(np.float64) / xy_scale,
            y=z["y"].astype(np.float64) / xy_scale,
            z=float(meta["z_base_m"]) + z["z"].astype(np.float64) / z_scale,
            tri=np.asarray(z["tri"], dtype=np.int64),
            credit=str(meta["credit"]),
            attribution=str(meta["attribution"]),
            meta=meta,
        )


def load_terrain(layout_id: str | Path) -> Terrain | None:
    """The packaged terrain of ``layout_id`` (or one read from a path), or
    None where there is none."""
    if isinstance(layout_id, Path) or str(layout_id).endswith(".npz"):
        return terrain_from_npz(Path(layout_id))
    key = str(layout_id)
    if key not in _TERRAIN_CACHE:
        path = _asset_dir() / f"{key}_terrain.npz"
        _TERRAIN_CACHE[key] = terrain_from_npz(path) if path.exists() else None
    return _TERRAIN_CACHE[key]


@dataclass(frozen=True)
class MappedLap:
    """A lap mapped onto a surveyed 3D track (:func:`map_lap`).

    ``x, y`` are the positions used, in the track's local frame (after the
    shift), ``projection`` the values per sample. ``shift_m`` is the rigid
    translation applied (metres east, north) or None: where it is set the
    positions are moved onto the survey and are not the raw GPS."""

    track: Track3D
    x: np.ndarray
    y: np.ndarray
    projection: Projection
    shift_m: tuple[float, float] | None

    def describe(self) -> str:
        if self.shift_m is None:
            return "raw GPS positions"
        e, n = self.shift_m
        return f"shifted {math.hypot(e, n):.1f} m (E {e:+.1f}, N {n:+.1f}) onto the survey"


def resolve_track3d(track: Any, lat: Any = None, lon: Any = None) -> Track3D | None:
    """``track`` as a :class:`Track3D`: one given, a layout id or path, or
    ``"auto"``, the layout whose surveyed outline the positions were driven
    on (:func:`.track_outline.find_outline`), if it has a 3D track. None
    where there is none."""
    if track is None or track is False:
        return None
    if isinstance(track, Track3D):
        return track
    if isinstance(track, str) and track == "auto":
        from .track_outline import find_outline

        outline = find_outline(lat, lon)
        if outline is None or outline.layout_id not in available_tracks3d():
            return None
        return load_track3d(outline.layout_id)
    layout = getattr(track, "layout_id", track)  # a TrackOutline names its layout
    return load_track3d(layout)


def map_lap(
    lat: Any,
    lon: Any,
    *,
    track: Any = "auto",
    fit_to_outline: bool | tuple[float, float] = False,
    fit_positions: tuple[Any, Any] | None = None,
    continuity: bool = True,
) -> MappedLap | None:
    """Map a lap's GPS positions onto a surveyed 3D track and its pit lane.

    Parameters
    ----------
    lat, lon : array-like
        The lap's positions in degrees (NaN or 0 where there is none).
    track : "auto", str, Track3D or TrackOutline, default "auto"
        The track; ``"auto"`` finds the layout the lap was driven on.
    fit_to_outline : bool or (east_m, north_m), default False
        Move the positions by one rigid translation onto the survey first:
        True fits it on the layout's outline
        (:func:`.track_outline.fit_shift`), a pair gives it. A logged
        session's GPS sits a metre or so off the survey, the same for the
        whole session.
    fit_positions : (lat, lon), optional
        The positions to fit the shift on (e.g. the whole session's), when
        not the lap's own. The shift is fitted on the track (pass a
        session's flying laps) and applied to every sample, the pit lane's
        too.
    continuity : bool, default True
        The samples are in order: a sample can move between the track and
        the pit lane only at a mouth (:meth:`Track3D.continuous`).

    Returns
    -------
    MappedLap or None
        None where there is no 3D track for the positions.
    """
    found = resolve_track3d(track, lat, lon)
    if found is None:
        return None
    shift: tuple[float, float] | None = None
    if fit_to_outline is True:
        from .track_outline import fit_shift, load_outline

        f_lat, f_lon = fit_positions if fit_positions is not None else (lat, lon)
        shift = fit_shift(load_outline(found.layout_id), f_lat, f_lon).shift_m
    elif isinstance(fit_to_outline, tuple):
        shift = (float(fit_to_outline[0]), float(fit_to_outline[1]))
    lat_a = np.asarray(lat, dtype=np.float64).ravel()
    lon_a = np.asarray(lon, dtype=np.float64).ravel()
    bad = ~(np.isfinite(lat_a) & np.isfinite(lon_a)) | (lat_a == 0.0) | (lon_a == 0.0)
    x, y = found.to_xy(np.where(bad, np.nan, lat_a), np.where(bad, np.nan, lon_a))
    if shift is not None:
        x, y = x + shift[0], y + shift[1]
    pr = found.project(x, y, continuity=continuity)
    if continuity:
        pr = found.continuous(pr, x, y)
    return MappedLap(found, x, y, pr, shift)


def write_npz(path: Path, arrays: dict[str, np.ndarray]) -> Path:
    """Arrays as a compressed ``.npz`` that is the same bytes for the same
    arrays (the members in order, with a fixed time stamp)."""
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for name, arr in arrays.items():
            member = io.BytesIO()
            np.lib.format.write_array(member, np.ascontiguousarray(arr), allow_pickle=False)
            info = zipfile.ZipInfo(f"{name}.npy", date_time=(1980, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            zf.writestr(info, member.getvalue(), compresslevel=9)
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(buf.getvalue())
    return path


# re-exported for the builder
__all__ += ["encode_ints", "decode_ints", "write_npz", "encode_path", "COORD_SCALE"]
