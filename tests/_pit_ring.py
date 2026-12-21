from __future__ import annotations

import math

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey as sv

RADIUS = 100.0
HALF = 7.0
CS = 0.04
CENTRE = (35.3722, 138.9271)
OKAYAMA = (34.9150, 134.2210)
T0, T1, MOUTH = 100.0, 300.0, 15.0
WALL = 2.0
WIDTH = 5.0


def ring_z(track_s: np.ndarray, radius: float = RADIUS) -> np.ndarray:
    lap = 2 * math.pi * radius
    return np.asarray(500.0 + 3.0 * np.sin(2 * math.pi * track_s / lap))


def ring_pit(
    radius: float = RADIUS, centre: tuple[float, float] = CENTRE, plane=sv.PLANE_VIII
) -> dict[str, np.ndarray]:
    e0, n0 = sv.latlon_to_jpc(np.array([centre[0]]), np.array([centre[1]]), plane)
    edge = radius - HALF  # the track's right edge
    ts = np.arange(T0, T1 + 1e-9, 0.05)
    up = np.clip((ts - T0) / MOUTH, 0, 1)
    down = np.clip((T1 - ts) / MOUTH, 0, 1)
    rl = edge - WALL * np.clip(np.minimum((ts - T0 - MOUTH), (T1 - MOUTH - ts)) / MOUTH, 0, 1)
    w = WIDTH * np.minimum(up, down)
    rr = rl - w
    rc = (rl + rr) / 2
    a = -ts / radius
    cx, cy = e0[0] + rc * np.cos(a), n0[0] + rc * np.sin(a)
    arc = np.r_[0.0, np.cumsum(np.hypot(np.diff(cx), np.diff(cy)))]
    s = np.r_[np.arange(0.0, arc[-1], 1.0), arc[-1]]

    def at(v: np.ndarray) -> np.ndarray:
        return np.asarray(np.interp(s, arc, v))

    t_s = at(ts)
    rl_s, rr_s, rc_s = at(rl), at(rr), at(rc)
    ang = -t_s / radius
    z = ring_z(t_s, radius) + CS * (rc_s - radius)
    m = len(s)
    lane = np.where((t_s >= 140) & (t_s <= 260), 1.0, np.nan)
    kind = np.zeros(m)
    line_s = np.full(m, np.nan)
    for k, at_s in ((1, 30.0), (3, float(s[-1]) - 30.0)):
        i = int(np.argmin(np.abs(s - at_s)))
        kind[i], line_s[i] = k, at_s
    join = (t_s <= T0 + MOUTH) | (t_s >= T1 - MOUTH)
    x, y = e0[0] + rc_s * np.cos(ang), n0[0] + rc_s * np.sin(ang)
    lat, lon = sv.jpc_to_latlon(x, y, plane)
    return {
        "s_m": s,
        "x_m": x,
        "y_m": y,
        "lat": lat,
        "lon": lon,
        "left_x_m": e0[0] + rl_s * np.cos(ang),
        "left_y_m": n0[0] + rl_s * np.sin(ang),
        "right_x_m": e0[0] + rr_s * np.cos(ang),
        "right_y_m": n0[0] + rr_s * np.sin(ang),
        "left_m": rl_s - rc_s,
        "right_m": rc_s - rr_s,
        "width_m": rl_s - rr_s,
        "lane_line_m": lane,
        "z_m": z,
        "grade": np.gradient(z, s),
        "cross_slope": np.full(m, CS),
        "track_s_m": t_s,
        "join_track_s_m": np.where(join, t_s, np.nan),
        "left_join": join.astype(float),
        "line_s_m": line_s,
        "line_kind": kind,
    }


def ring_xy_to_latlon(
    r: np.ndarray,
    track_s: np.ndarray,
    radius: float = RADIUS,
    centre: tuple[float, float] = CENTRE,
    plane=sv.PLANE_VIII,
):
    e0, n0 = sv.latlon_to_jpc(np.array([centre[0]]), np.array([centre[1]]), plane)
    a = -np.asarray(track_s, float) / radius
    return sv.jpc_to_latlon(e0[0] + r * np.cos(a), n0[0] + r * np.sin(a), plane)
