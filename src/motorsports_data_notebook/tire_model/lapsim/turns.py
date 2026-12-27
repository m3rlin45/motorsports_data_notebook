"""M4 steering and gyro calibration on the position clock; steering in degrees."""

from pathlib import Path

import numpy as np
import pandas as pd

from . import geometry as geo, maneuvers as mw, samples as smp
from ...telemetry import RAW
from .frame import G_MS2
from .pressure_gate import SignalStore

MU = {"Inferno 86": 1.283, "KK-SII": 1.541}  # §2.12 C9, fixed before splitting
STEER_DEG = 30  # the direction-change threshold of windows()
YAW_DPS = 5  # above gyro noise: 99.9% of sample scatter is within 2.2 deg/s
HOLD_S = 0.2  # five samples of the 0.04 s position clock


def installation(car, date):
    return (car, car == "Inferno 86" and str(date) >= "2025-06-01")


def period(car, date):
    if car != "Inferno 86":
        return car
    return car + (
        " C" if str(date) >= "2026-04-06" else " B" if installation(car, date)[1] else " A"
    )


def calibrate(sig, data, report):
    t, v = sig.geom.t, sig.geom.speed
    gps = np.degrees(sig.lat_g * G_MS2 / np.maximum(v, 8))
    steer, yaw = (np.asarray(data[name]) for name in ("steer_deg", "yaw_rate_dps"))
    moving = (v > 12) & np.isfinite(gps + steer)
    straight = moving & (np.abs(sig.lat_g) < 0.05)
    if straight.sum() < 10:
        return "no straight"
    zero = np.median(steer[straight])
    corr = np.corrcoef(steer[moving], gps[moving])[0, 1]
    report.update(zero=zero, corr=corr)
    sig.steer = steer - zero
    if not corr > 0.85:
        return "steering correlation"
    sig.raw_yaw = yaw

    def align(delay):
        sensor = geo.at_offset(t, yaw, sig.geom.seg, delay)
        ok = moving & np.isfinite(sensor)
        x, y = gps[ok], sensor[ok]
        if len(x) < 100 or np.std(y) == 0:
            return 0.0, 0.0, delay
        return np.corrcoef(x, y)[0, 1], np.sum(x * y) / np.sum(x * x), delay

    quality, slope, delay = max((align(k / 100) for k in range(-20, 21, 2)), key=lambda p: p[0])
    report.update(slope=slope, quality=quality, delay=delay)
    sig.info["delay"] = delay
    sig.yaw = geo.at_offset(t, yaw, sig.geom.seg, delay)
    if not (quality >= 0.9 and 0.7 < slope < 1.2):
        return "yaw"
    sig.info["mu"] = MU[report["car"]]
    return None


def read(root, sid, sig, report):
    reader = geo.session_telemetry(root).only([sid]).using(RAW)
    data = {}
    for name in ("steer_deg", "yaw_rate_dps"):
        raw = reader.samples([name]).sort_by("t_ms")
        t = raw["t_ms"].to_numpy() / 1000
        x = raw["value"].to_numpy()
        points = sig.geom.t
        if len(t) < 10:
            return f"no {name}"
        i = np.searchsorted(t, points).clip(1, len(t) - 1)
        data[name] = np.where(
            t[i] - t[i - 1] <= geo.GAP_MAX_S + 1e-6,
            np.interp(points, t, x, left=np.nan, right=np.nan),
            np.nan,
        )
    return calibrate(sig, data, report)


def grip_kind(g):
    return "gentle" if g < 0.5 else "near limit" if g >= 0.8 else "medium"


def _held(t, cond):
    """True if ``cond`` lasts HOLD_S in a row; a run lasts its samples times the median step."""
    if len(t) < 2:
        return False
    step = np.median(np.diff(t))
    return any((b - a + 1) * step >= HOLD_S - 1e-9 for a, b in smp.runs(cond))


def slide(t, steer, yaw):
    """Steering (degrees) held against the yaw rate (deg/s)."""
    steer, yaw = np.asarray(steer), np.asarray(yaw)
    return _held(t, (abs(steer) > STEER_DEG) & (abs(yaw) > YAW_DPS) & (steer * yaw < 0))


def reverses(t, yaw):
    """The yaw rate (deg/s) held one way and held the other."""
    yaw = np.asarray(yaw)
    return _held(t, yaw > YAW_DPS) and _held(t, yaw < -YAW_DPS)


def measured_kind(kind, grip, t, steer, yaw):
    """The class of a turn of ``windows()`` given its calibrated yaw rate; ``grip`` from grip_kind."""
    if slide(t, steer, yaw):
        return "slide"
    if kind == "direction change" and not reverses(t, yaw):
        return grip
    return kind


def measured_windows(sig, slope, delay):
    """Label the fixed windows with an explicit gyro calibration, in deg/s."""
    t = sig.geom.t
    yaw = geo.at_offset(t, sig.raw_yaw, sig.geom.seg, delay) / slope
    for first, last, kind in windows(sig):
        span = slice(first, last + 1)
        grip = grip_kind(np.percentile(abs(sig.lat_g[span]), 95) / sig.info["mu"])
        yield first, last, measured_kind(kind, grip, t[span], sig.steer[span], yaw[span])


def squared_integral(t, values):
    """Integrate squared values on one continuous window's clock."""
    return np.trapezoid(np.asarray(values, dtype=float) ** 2, x=t)


def yaw_error_pct(group, metric="yaw"):
    """Relative yaw error from per-window integrals over matching time intervals."""
    if group.empty:
        return np.nan
    error, rate = group[[metric, "rate"]].sum(skipna=False)
    if not np.isfinite(error) or not np.isfinite(rate) or rate <= 0:
        return np.nan
    return 100 * np.sqrt(error / rate)


def windows(sig):
    assert sig.raw_yaw is not None
    usable = (sig.geom.speed >= 8) & np.isfinite(sig.raw_yaw)
    for block in mw._blocks(sig, sig.steer, sig.lat_g, np.where(usable, 1, np.nan)):
        assert block.steer is not None
        t = block.geom.t
        offset = np.searchsorted(sig.geom.t, t[0])
        safe = (t >= t[0] + 0.2) & (t <= t[-1] - 0.2)
        active = (np.abs(block.steer) > 10) & (block.geom.speed > 12) & safe
        joined: list[tuple[int, int]] = []
        for a, b in smp.runs(active):
            if joined and t[a] - t[joined[-1][1]] < 1 - 1e-6:
                a = joined.pop()[0]
            joined.append((a, b))
        for start, b in joined:
            if t[b] - t[start] >= 1 - 1e-6:
                s = block.steer[start : b + 1]
                g = np.percentile(abs(block.lat_g[start : b + 1]), 95) / sig.info["mu"]
                kind = (
                    "direction change"
                    if s.min() < -STEER_DEG and s.max() > STEER_DEG
                    else grip_kind(g)
                )
                yield int(offset + start), int(offset + b), kind


def sessions(root, cache_dir=None, report=None):
    index = geo.clean_lap_index(root, cache_dir=cache_dir) if cache_dir else None
    signals = SignalStore(root, cache_dir / "signals") if cache_dir else None
    for r in geo.load_sessions(root).itertuples():
        if not str(r.car).startswith(("Inferno 86", "KK-SII", "KK-F")):
            continue
        row = dict(
            car=r.car,
            session_id=r.session_id,
            date=str(r.date),
            layout=r.layout_id,
            period=period(r.car, r.date),
        )
        if report is not None:
            report.append(row)
        if r.car not in MU:
            row["reason"] = "no steering scale; drifting zero"
            continue
        if r.layout_id not in geo.LAYOUTS or r.layout_id in geo.EXCLUDED_LAYOUTS:
            row["reason"] = "layout"
            continue
        if signals and index is not None:
            sig = signals.get(
                str(r.session_id),
                str(r.layout_id),
                index[index.clean & (index.session_id == r.session_id)],
            )
        else:
            sig = smp.session_signals(root, str(r.session_id), str(r.layout_id))
        if sig is None:
            row["reason"] = "no geometry"
            continue
        row["reason"] = read(root, r.session_id, sig, row)
        if not row["reason"] and (sig.geom.lag.scatter_deg > geo.LAG_SCATTER_MAX_DEG):
            row["reason"] = "receiver"
        if not row["reason"]:
            spans = list(windows(sig))
            if spans:
                yield r, sig, spans, row["slope"]
            else:
                row["reason"] = "no turns"


def fit(t, speed, yaw, steer, mu):
    """Fit one period; concatenate training windows on their session clocks (rad/s, deg)."""
    dt = np.diff(t)
    ok = (dt > 0) & (dt <= geo.GAP_MAX_S) & (abs(speed[1:] * yaw[1:]) < mu * G_MS2)
    i = 1 + np.flatnonzero(ok)
    # Steering = equilibrium steering + tau times its backward difference.
    x = np.column_stack(
        [yaw / speed, mu * np.arctanh(np.clip(speed * yaw / (G_MS2 * mu), -0.999, 0.999))]
    )
    dx = (x[i] - x[i - 1]) / dt[i - 1, None]
    delay = 0.0
    for _ in range(8):
        scale, extra = np.linalg.lstsq(x[i] + delay * dx, steer[i], rcond=None)[0]
        rate = dx @ [scale, extra]
        delay = max(
            0.0, np.sum(rate * (steer[i] - x[i] @ [scale, extra])) / max(np.sum(rate**2), 1.0e-9)
        )
    return scale, max(0.0, extra), delay


def predict(t, speed, steer, yaw0, mu, scale, extra, tau):
    """Solve the monotone steering law for g, after one steering response lag."""
    filtered = np.array(steer, dtype=float)
    x0 = np.clip(yaw0 * speed[0] / (mu * G_MS2), -0.999999, 0.999999)
    filtered[0] = scale * yaw0 / speed[0] + extra * mu * np.arctanh(x0)
    for i, dt in enumerate(np.diff(t), 1):
        filtered[i] += (filtered[i - 1] - filtered[i]) * tau / (dt + tau)
    lo, hi = -np.ones(len(t)), np.ones(len(t))
    for _ in range(32):
        x = (lo + hi) / 2
        low = mu * (scale * G_MS2 * x / speed**2 + extra * np.arctanh(x)) < filtered
        lo, hi = np.where(low, x, lo), np.where(low, hi, x)
    yaw = mu * G_MS2 * x / speed
    yaw[0] = yaw0
    return yaw


def report(root, path):
    """One row per session. The balance uses only sustained turns, excluding entry and exit."""
    records: list[dict] = []
    for r, sig, spans, slope in sessions(root, report=records):
        row = records[-1]
        i = np.concatenate([np.arange(a, b + 1) for a, b, _ in spans])
        for _, _, kind in spans:
            row[kind] = row.get(kind, 0) + 1
        for label in ("gentle", "medium", "near limit", "direction change", "slide"):
            row[f"measured {label}"] = 0
        for _, _, kind in measured_windows(sig, slope, sig.info["delay"]):
            key = f"measured {kind}"
            row[key] += 1
        g = sig.lat_g
        speed = sig.geom.speed
        scale, extra, tau = fit(
            sig.geom.t[i], speed[i], np.radians(sig.yaw[i] / slope), sig.steer[i], MU[r.car]
        )
        row.update(scale=scale, extra=extra, tau=tau)
        steady = (abs(g) >= 0.7) & (abs(g) <= 1.1) & (abs(np.gradient(sig.steer, sig.geom.t)) < 20)
        values = []
        for a, b, _ in spans:
            j = np.arange(a, b + 1)
            j = j[steady[j]]
            if len(j) >= 5:
                values.append(
                    np.median((sig.steer[j] - scale * G_MS2 * g[j] / speed[j] ** 2) / g[j])
                )
        if len(values) > 1:
            row.update(
                balance=np.mean(values),
                se=np.std(values, ddof=1) / np.sqrt(len(values)),
                reason="used",
            )
        else:
            row["reason"] = "used; too few steady turns"
    df = pd.DataFrame(records).sort_values("date")
    valid = df.reason.str.startswith("used")
    groups = [df.car, df.period.isin(["Inferno 86 B", "Inferno 86 C"])]
    df["yaw_scale"] = 1 / df.slope.where(valid).groupby(groups).transform("median")
    df["clock_s"] = df.delay.where(valid).groupby(groups).transform("median")
    dates = df.groupby(["car", "date"]).balance
    scatter = dates.std().groupby(level=0).median()
    df["scatter"] = df.car.map(scatter)
    delta = df.groupby("car").balance.diff()
    df["change"] = np.where(abs(delta) > df.scatter, "clear change", "")
    path.parent.mkdir(parents=True, exist_ok=True)
    df.to_csv(path, index=False)
    print("Steady turns only, excluding entry and exit. Balance ± SE (degrees/g).")
    print(df[["date", "car", "balance", "se", "change", "reason"]].to_string(index=False))


if __name__ == "__main__":
    import sys

    report(Path(sys.argv[1]), Path(sys.argv[2]))
