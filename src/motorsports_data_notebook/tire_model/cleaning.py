"""Training-time masking and eligibility for raw tire telemetry. Rebuild lap summaries after masking
stale TPMS packets. See docs/tire_model.md §1.0a–a″.
"""

from __future__ import annotations

import logging
from collections.abc import Iterable, Iterator
from contextlib import contextmanager
from contextvars import ContextVar
from dataclasses import dataclass
from functools import lru_cache
from pathlib import Path
from statistics import NormalDist

import numpy as np
import pandas as pd
import pyarrow as pa
import pyarrow.parquet as pq
import pyarrow.compute as pc

from ..telemetry import DEFAULT, RAW, CorrectionContext, Telemetry
from ..telemetry.corrections import assign_laps
from ..tire_etl.paths import laps_dir, timeseries_dir

logger = logging.getLogger(__name__)

CORNERS = ("fl", "fr", "rl", "rr")
TPMS_STATS = ("start", "end", "min", "max", "mean")
TPMS_TS_COLUMNS = [f"tpms_press_{c}_bar" for c in CORNERS] + [f"tpms_temp_{c}_c" for c in CORNERS]

#: One count of the TPMS pressure reading: 31.3 ± 0.2 mbar, read from the
#: streams of every TPMS kit in the dataset (logged to 0.01 bar, so a count
#: shows as a step of 0.03 or 0.04 bar; #371).
TPMS_PRESSURE_STEP_BAR = 0.0313
STALE_RESTART_MIN_STEPS = 3
#: ... within this many seconds of the stint's first reading shows that the
#: readings before it were a held packet.
STALE_RESTART_WINDOW_S = 60.0


def tpms_lap_columns() -> list[str]:
    """The per-lap TPMS summary columns that :func:`clean_laps` rebuilds."""
    cols: list[str] = []
    for c in CORNERS:
        for stat in TPMS_STATS:
            cols += [f"tpms_press_{c}_{stat}", f"tpms_temp_{c}_{stat}"]
        cols += [
            f"tpms_press_{c}_rise_bar_per_min",
            f"tpms_temp_{c}_first_valid_s",
            f"tpms_press_{c}_first_valid_s",
        ]
    return cols


def _stale_prefix_len(arr: np.ndarray) -> int:
    """Return the count of leading stale-sensor samples in ``arr``."""
    if arr.size <= 1:
        return 0
    finite_mask = ~np.isnan(arr)
    if not finite_mask.any():
        return 0
    first_idx = int(np.argmax(finite_mask))
    baseline = arr[first_idx]
    for i in range(first_idx + 1, arr.size):
        if np.isnan(arr[i]):
            continue
        if arr[i] != baseline:
            return i if i - first_idx >= 2 else 0
    return arr.size  # flat from first_idx to end → all-stale


def _mark_held(samples: pa.Table, held: np.ndarray, fix: str) -> pa.Table:
    return samples.set_column(
        3, "value", pc.if_else(pa.array(held), float("nan"), samples["value"])
    ).set_column(4, "fix", pc.if_else(pa.array(held), fix, samples["fix"]))


def held_at_wakeup(samples: pa.Table, context: CorrectionContext) -> pa.Table:
    """Use the base recording's first live paired pressure/temperature packet."""
    values = samples["value"].to_numpy(zero_copy_only=False)
    channels = samples["channel"].to_numpy(zero_copy_only=False)
    base = context.base_samples["channel"].to_numpy(zero_copy_only=False)
    held = np.zeros(len(samples), dtype=bool)
    for c in CORNERS:
        members = [
            np.flatnonzero(channels == name)[: np.count_nonzero(base == name)]
            for name in (f"tpms_press_{c}_bar", f"tpms_temp_{c}_c")
        ]
        members = [idx for idx in members if len(idx)]
        if not members:
            continue
        stale = [_stale_prefix_len(values[idx]) for idx in members]
        proven = [n for idx, n in zip(members, stale) if n < len(idx)]
        cut = min(proven) if proven else max(stale)
        for idx in members:
            held[idx[:cut]] = True
    return _mark_held(samples, held & ~np.isnan(values), "held_at_wakeup")


def held_at_stint_start(samples: pa.Table, context: CorrectionContext) -> pa.Table:
    """On the first sampled lap of each stint, apply pressure-step rule A."""
    labelled = assign_laps(samples, context.laps)
    channel = samples["channel"].to_numpy(zero_copy_only=False)
    t = samples["t_ms"].to_numpy(zero_copy_only=False) / 1000
    lap, stint = (labelled[c].to_numpy(zero_copy_only=False) for c in ("lap_num", "stint_id"))
    p = samples["value"].to_numpy(zero_copy_only=False)
    tpms = np.isin(channel, TPMS_TS_COLUMNS)
    keyed = pd.DataFrame({"stint": stint[tpms], "lap": lap[tpms]}).dropna()
    first_laps = keyed.groupby("stint")["lap"].min().to_numpy()
    threshold = (STALE_RESTART_MIN_STEPS - 0.5) * TPMS_PRESSURE_STEP_BAR
    held = np.zeros(len(samples), dtype=bool)
    for c in CORNERS:
        press = channel == f"tpms_press_{c}_bar"
        temp = channel == f"tpms_temp_{c}_c"
        for ln in first_laps:
            idx = np.flatnonzero((lap == ln) & press & np.isfinite(p))
            idx = idx[np.argsort(t[idx], kind="stable")]
            if len(idx) < 2:
                continue
            changed = idx[p[idx] != p[idx[0]]]
            if (
                len(changed)
                and abs(p[changed[0]] - p[idx[0]]) >= threshold
                and t[changed[0]] - t[idx[0]] <= STALE_RESTART_WINDOW_S
            ):
                held |= (lap == ln) & (press | temp) & (t < t[changed[0]])
    return _mark_held(samples, held & ~np.isnan(p), "held_at_stint_start")


TIRE = DEFAULT.extend(fixes=[held_at_wakeup, held_at_stint_start])
# Both streams of the module are needed even when the caller asks for just one.
setattr(held_at_wakeup, "channels", TPMS_TS_COLUMNS)
setattr(held_at_stint_start, "channels", TPMS_TS_COLUMNS)

_TRAINING: ContextVar[Telemetry | None] = ContextVar("tire_training", default=None)


@lru_cache(maxsize=8)
def _tire_reader(reader: Telemetry) -> Telemetry:
    return reader.using(TIRE)


def tire_telemetry(root: Path | str) -> Telemetry:
    active = _TRAINING.get()
    if active is not None and active.tire_root.resolve() == Path(root).resolve():
        return active
    return _tire_reader(Telemetry.open(root))


def session_fingerprint(root: Path | str, sid: str) -> str:
    """Check session membership even when its fitted inputs are already cached."""
    if not Path(root).exists() and _TRAINING.get() is None:
        return "missing"
    return tire_telemetry(root).only([sid]).fingerprint()


@contextmanager
def training_without(root: Path, held_out: Iterable[str]) -> Iterator[None]:
    ids = set(held_out)
    if not ids:
        yield
        return
    reader = tire_telemetry(root)
    left = set(reader.recordings["session_id"].to_pylist()) - ids
    token = _TRAINING.set(reader.only(left))
    try:
        yield
    finally:
        _TRAINING.reset(token)


def corrected_group(root: Path, sid: str, family: str, channels: list[str]) -> pa.Table | None:
    """Rebuild the sparse native timebase layout for the rolling-clock model, using corrected values."""
    tel = tire_telemetry(root).only([sid])
    table = tel.using(RAW).native(sid, family, channels)
    if table is None:
        return None
    samples = _tpms_samples(tel) if family == "tpms" else tel.using(DEFAULT).samples(channels)
    for name in channels:
        if name not in table.column_names:
            continue
        raw = table[name].to_numpy(zero_copy_only=False)
        present = pc.is_valid(table[name]).to_numpy(zero_copy_only=False)
        corrected = samples.filter(pc.equal(samples["channel"], name))["value"].to_numpy(
            zero_copy_only=False
        )
        values = raw.astype(float)
        values[present] = corrected
        table = table.set_column(
            table.schema.get_field_index(name), name, pa.array(values, mask=~present)
        )
    return table.filter(pc.is_valid(table["lap_num"]))


@lru_cache(maxsize=512)
def _cached_tpms(root: str, sid: str, signature: str) -> pa.Table:
    tel = tire_telemetry(root).only([sid])
    return tel.samples(TPMS_TS_COLUMNS)


def _tpms_samples(tel: Telemetry) -> pa.Table:
    sid = tel.recordings["session_id"][0].as_py()
    return _cached_tpms(str(tel.tire_root), sid, session_fingerprint(tel.tire_root, sid))


def load_tpms_timeseries(root: Path, session_id: str) -> pa.Table | None:
    return corrected_group(root, session_id, "tpms", TPMS_TS_COLUMNS)


def _dataset_signature(root: Path) -> tuple:
    files = sorted(laps_dir(root).glob("*.parquet"))
    return tire_telemetry(root).fingerprint(), tuple(
        (str(f), f.stat().st_mtime_ns, f.stat().st_size) for f in files
    )


@lru_cache(maxsize=512)
def _session_tpms_aggregates(root: str, sid: str, signature: str) -> pd.DataFrame:
    tel = tire_telemetry(root).only([sid])
    keys: pd.DataFrame = tel.laps.select(["session_id", "lap_num"]).to_pandas()
    raw = _tpms_samples(tel)
    if not len(raw):
        return keys.reindex(columns=["session_id", "lap_num", *tpms_lap_columns()])
    samples = tel.in_laps(raw)
    # Compute the native lap figures with a grouped Arrow expression. A NaN
    # observation (including a stale packet) never contributes to the moments.
    samples = samples.filter(pc.invert(pc.is_nan(samples["value"]))).sort_by("t_ms")
    x = samples["t_lap_s"].cast(pa.float32()).cast(pa.float64())
    y = samples["value"]
    samples = samples.set_column(samples.schema.get_field_index("t_lap_s"), "t_lap_s", x)
    samples = samples.append_column("xx", pc.multiply(x, x)).append_column("xy", pc.multiply(x, y))
    aggregates = [
        ("value", stat) for stat in ("first", "last", "min", "max", "mean", "sum", "count")
    ]
    aggregates += [("t_lap_s", stat) for stat in ("first", "min", "max", "sum")]
    grouped = (
        samples.group_by(["session_id", "lap_num", "channel"], use_threads=False)
        .aggregate(aggregates + [("xx", "sum"), ("xy", "sum")])
        .to_pandas()
    )
    p = grouped["value_count"]
    sx = grouped["t_lap_s_sum"]
    with np.errstate(invalid="ignore", divide="ignore"):
        rate = (
            60
            * (p * grouped["xy_sum"] - sx * grouped["value_sum"])
            / (p * grouped["xx_sum"] - sx**2)
        )
    grouped["rise_bar_per_min"] = rate.where(
        (p >= 2) & ((grouped["t_lap_s_max"] - grouped["t_lap_s_min"]) >= 1)
    )
    grouped["channel"] = grouped["channel"].str.rsplit("_", n=1).str[0]
    stats = {
        "value_first": "start",
        "value_last": "end",
        "value_min": "min",
        "value_max": "max",
        "value_mean": "mean",
        "t_lap_s_first": "first_valid_s",
        "rise_bar_per_min": "rise_bar_per_min",
    }
    result = grouped.pivot(index=["session_id", "lap_num"], columns="channel", values=list(stats))
    result.columns = [f"{channel}_{stats[stat]}" for stat, channel in result.columns]
    result = result.reindex(columns=tpms_lap_columns())
    merged: pd.DataFrame = keys.merge(
        result.reset_index(), on=["session_id", "lap_num"], how="left"
    )
    return merged


@lru_cache(maxsize=4)
def _cleaned_tpms_aggregates(root_str: str, signature: tuple) -> pd.DataFrame:
    tel = tire_telemetry(root_str)
    parts = [
        _session_tpms_aggregates(root_str, sid, session_fingerprint(root_str, sid))
        for sid in sorted(set(tel.laps["session_id"].to_pylist()))
    ]
    if not any(not p.empty for p in parts):
        return pd.DataFrame(columns=["session_id", "lap_num", *tpms_lap_columns()])
    return pd.concat(parts, ignore_index=True)


@dataclass(frozen=True)
class FilterConfig:
    exclude_outlap: bool = False
    min_outlap_moving_s: float = 60.0
    exclude_inlap: bool = True
    min_lap_time_s: float = 30.0
    max_lap_time_vs_best_pct: float = 1.40
    require_tpms: bool = True
    tpms_stuck_tolerance_bar: float = 0.003
    min_on_track_s: float = 25.0
    min_speed_kmh_mean: float = 40.0


FILTER_INPUT_COLUMNS = (
    "lap_num",
    "stint_id",
    "lap_time_s",
    "is_outlap",
    "is_inlap",
    "on_track_s",
    "speed_kmh_mean",
)


def apply_filters(
    laps: pd.DataFrame | pa.Table, cfg: FilterConfig | None = None
) -> pd.DataFrame | pa.Table:
    """Return ``laps`` with ``tire_usable`` and ``exclude_reason`` columns filled."""
    cfg = cfg or FilterConfig()
    is_table = isinstance(laps, pa.Table)
    df = laps.to_pandas() if isinstance(laps, pa.Table) else laps.copy()
    n = len(df)
    reasons: list[str | None] = [None] * n
    if n:
        lap_time = df["lap_time_s"].to_numpy(dtype=np.float64)
        is_outlap = df["is_outlap"].fillna(False).to_numpy(dtype=bool)
        is_inlap = df["is_inlap"].fillna(False).to_numpy(dtype=bool)
        on_track = df["on_track_s"].to_numpy(dtype=np.float64)
        speed_mean = df["speed_kmh_mean"].to_numpy(dtype=np.float64)
        moving = df["moving_s"].to_numpy(dtype=np.float64) if "moving_s" in df.columns else on_track
        stint_ids = df["stint_id"].to_numpy()
        session_ids = (
            df["session_id"].to_numpy() if "session_id" in df.columns else np.zeros(n, dtype=int)
        )
        keys = list(zip(session_ids.tolist(), stint_ids.tolist()))

        # Per-stint best lap time over the flying laps (ignoring NaN, out-laps
        # and in-laps, which are partial laps).
        best_by_stint: dict[tuple, float] = {}
        for i in range(n):
            t = lap_time[i]
            if is_outlap[i] or is_inlap[i] or np.isnan(t) or t < cfg.min_lap_time_s:
                continue
            if keys[i] not in best_by_stint or t < best_by_stint[keys[i]]:
                best_by_stint[keys[i]] = t

        ranges = np.full((n, len(CORNERS)), np.nan)
        for j, c in enumerate(CORNERS):
            lo_col, hi_col = f"tpms_press_{c}_min", f"tpms_press_{c}_max"
            if lo_col in df.columns and hi_col in df.columns:
                ranges[:, j] = df[hi_col].to_numpy(dtype=np.float64) - df[lo_col].to_numpy(
                    dtype=np.float64
                )

        for i in range(n):
            if is_outlap[i]:
                if cfg.exclude_outlap:
                    reasons[i] = "outlap"
                    continue
                # An out-lap is judged on rolling time only: its lap time and
                # mean speed include the wait before the car moves.
                if np.isnan(moving[i]) or moving[i] < cfg.min_outlap_moving_s:
                    reasons[i] = "outlap_too_short"
                    continue
            else:
                if cfg.exclude_inlap and is_inlap[i]:
                    reasons[i] = "inlap"
                    continue
                t = lap_time[i]
                if np.isnan(t) or t < cfg.min_lap_time_s:
                    reasons[i] = "lap_too_short"
                    continue
                best = best_by_stint.get(keys[i])
                if best is not None and t > best * cfg.max_lap_time_vs_best_pct:
                    reasons[i] = "lap_too_slow"
                    continue
                ot = on_track[i]
                if not np.isnan(ot) and ot < cfg.min_on_track_s:
                    reasons[i] = "on_track_too_short"
                    continue
                sm = speed_mean[i]
                if not np.isnan(sm) and sm < cfg.min_speed_kmh_mean:
                    reasons[i] = "speed_too_low"
                    continue
            if cfg.require_tpms:
                finite = ranges[i][~np.isnan(ranges[i])]
                if finite.size == 0:
                    reasons[i] = "no_tpms"
                    continue
                if float(finite.max()) < cfg.tpms_stuck_tolerance_bar:
                    reasons[i] = "tpms_stuck"
                    continue

    df["tire_usable"] = np.array([r is None for r in reasons], dtype=bool)
    df["exclude_reason"] = pd.Series(reasons, index=df.index, dtype=object)
    if is_table:
        table = pa.Table.from_pandas(df, preserve_index=False)
        idx = table.schema.get_field_index("exclude_reason")
        if table.schema.field(idx).type != pa.string():
            table = table.set_column(idx, "exclude_reason", pa.array(reasons, type=pa.string()))
        return table
    return df


DRIFT_STEADY_TEMP_RANGE_C = 1.0
DRIFT_MIN_STEADY_LAPS = 8
DRIFT_MIN_SPAN_S = 900.0
DRIFT_FALSE_FLAG_RATE = 0.05
DRIFT_MIN_SCREENED = 20
#: Gauge to absolute pressure (bar) and °C to K, for the amount of gas.
_DRIFT_P_ATM_BAR = 1.013
_DRIFT_ZERO_C_K = 273.15


def gas_drift_screen(laps: pd.DataFrame) -> pd.DataFrame:
    """Each tyre's change in its amount of gas against its siblings over a session's steady laps
    (#373).
    """
    cols = ["session_id", "corner", "change_pct", "sibling_changes_pct", "n_steady", "span_s"]
    need = {"session_id", "lap_num", "on_track_s", "tire_usable"}
    for c in CORNERS:
        need |= {f"tpms_press_{c}_mean", f"tpms_temp_{c}_mean"}
        need |= {f"tpms_temp_{c}_min", f"tpms_temp_{c}_max"}
    if laps.empty or not need.issubset(laps.columns):
        return pd.DataFrame(columns=cols)
    rows: list[dict] = []
    for sid, grp in laps.sort_values(["session_id", "lap_num"]).groupby("session_id", sort=True):
        clock = grp["on_track_s"].fillna(0.0).to_numpy(dtype=np.float64).cumsum()
        steady = grp["tire_usable"].fillna(False).to_numpy(dtype=bool).copy()
        for c in CORNERS:
            lo = grp[f"tpms_temp_{c}_min"].to_numpy(dtype=np.float64)
            hi = grp[f"tpms_temp_{c}_max"].to_numpy(dtype=np.float64)
            steady &= np.isfinite(grp[f"tpms_press_{c}_mean"].to_numpy(dtype=np.float64))
            steady &= np.isfinite(grp[f"tpms_temp_{c}_mean"].to_numpy(dtype=np.float64))
            with np.errstate(invalid="ignore"):
                steady &= hi - lo <= DRIFT_STEADY_TEMP_RANGE_C
        t = clock[steady]
        if t.size < DRIFT_MIN_STEADY_LAPS or float(t.max() - t.min()) < DRIFT_MIN_SPAN_S:
            continue
        span = float(t.max() - t.min())
        gas = {
            c: np.log(
                (grp[f"tpms_press_{c}_mean"].to_numpy(dtype=np.float64)[steady] + _DRIFT_P_ATM_BAR)
                / (grp[f"tpms_temp_{c}_mean"].to_numpy(dtype=np.float64)[steady] + _DRIFT_ZERO_C_K)
            )
            for c in CORNERS
        }

        def change(c: str, among: tuple[str, ...]) -> float:
            rel = gas[c] - np.mean([gas[o] for o in among if o != c], axis=0)
            return float(100.0 * np.polyfit(t, rel, 1)[0] * span)

        for c in CORNERS:
            others = tuple(o for o in CORNERS if o != c)
            rows.append(
                {
                    "session_id": str(sid),
                    "corner": c,
                    "change_pct": change(c, CORNERS),
                    "sibling_changes_pct": tuple(change(o, others) for o in others),
                    "n_steady": int(t.size),
                    "span_s": span,
                }
            )
    return pd.DataFrame(rows, columns=cols)


def drifting_tpms(
    screen: pd.DataFrame,
    false_flag_rate: float = DRIFT_FALSE_FLAG_RATE,
    *,
    without: frozenset[str] | set[str] = frozenset(),
) -> pd.DataFrame:
    """Flag the tyres that lose gas through a session (#373)."""
    out = screen.copy()
    left = ~out["session_id"].astype(str).isin({str(x) for x in without}).to_numpy(dtype=bool)
    n = int(left.sum())
    if n < DRIFT_MIN_SCREENED:
        return out.assign(flagged=False, threshold_pct=np.nan, reference_band_pct=np.nan)
    change = out["change_pct"].to_numpy(dtype=np.float64)
    m = float(np.median(change[left]))
    s = 1.4826 * float(np.median(np.abs(change[left] - m)))
    z = NormalDist().inv_cdf(1.0 - false_flag_rate / n)
    band = z * s
    sound_reference = np.array(
        [max(abs(x - m) for x in sib) <= band for sib in out["sibling_changes_pct"]], dtype=bool
    )
    out["flagged"] = (change < m - band) & sound_reference
    out["threshold_pct"] = m - band
    out["reference_band_pct"] = band
    return out


@lru_cache(maxsize=4)
def _drift_screen(root_str: str, signature: tuple) -> pd.DataFrame:
    root = Path(root_str)
    files = sorted(laps_dir(root).glob("*.parquet"))
    if not files:
        return pd.DataFrame()
    laps = pa.concat_tables(
        [pq.read_table(f) for f in files], promote_options="default"
    ).to_pandas()
    return gas_drift_screen(_clean_steps_1_to_3(root, laps, None))


#: The sessions :func:`clean_laps` reads the drift threshold without
#: (:func:`holding_out`).
_HELD_OUT: dict[str, frozenset[str]] = {"ids": frozenset()}
_DRIFT_LEAK: ContextVar[bool] = ContextVar("drift_leak", default=False)


@contextmanager
def holding_out(session_ids: Iterable[str], *, leak: bool = False) -> Iterator[None]:
    """Inside the block :func:`clean_laps` flags drifting tyres on the
    threshold read without ``session_ids`` (a holdout fold's held-out
    sessions; :func:`drifting_tpms`' ``without``): the sessions left
    decide which tyres are masked, the held-out ones' among them."""
    before = _HELD_OUT["ids"]
    token = _DRIFT_LEAK.set(leak)
    _HELD_OUT["ids"] = frozenset(str(s) for s in session_ids)
    try:
        yield
    finally:
        _HELD_OUT["ids"] = before
        _DRIFT_LEAK.reset(token)


@lru_cache(maxsize=8)
def _drifting_tpms_flags(
    root_str: str,
    signature: tuple,
    without: frozenset[str] = frozenset(),
) -> frozenset[tuple[str, str]]:
    """The ``(session_id, corner)`` pairs :func:`drifting_tpms` flags over
    every session of the dataset at ``root`` (:func:`_drift_screen`), the
    threshold read without the sessions ``without``. Cached per dataset
    state and sessions left out."""
    screen = _drift_screen(root_str, signature)
    if screen.empty:
        return frozenset()
    flags = drifting_tpms(screen, without=without)
    hit = flags[flags["flagged"]]
    for sid, corner, change, threshold in zip(
        hit["session_id"], hit["corner"], hit["change_pct"], hit["threshold_pct"]
    ):
        logger.info(
            "TPMS drift: %s %s loses %.1f %% of its gas against its siblings (threshold %.1f %%)",
            sid,
            str(corner).upper(),
            -float(change),
            -float(threshold),
        )
    return frozenset(zip(hit["session_id"].astype(str), hit["corner"].astype(str)))


def mask_corner_sessions(
    laps: pd.DataFrame, pairs: frozenset[tuple[str, str]] | set
) -> pd.DataFrame:
    """``laps`` with every TPMS summary column of each ``(session_id,
    corner)`` in ``pairs`` set to NaN: the corner gives no anchor and no
    observation in that session."""
    if not pairs or laps.empty:
        return laps
    out = laps.copy()
    sid = out["session_id"].astype(str).to_numpy()
    for session_id, corner in pairs:
        rows = sid == session_id
        if not rows.any():
            continue
        for col in tpms_lap_columns():
            if col in out.columns and f"_{corner}_" in col:
                out.loc[rows, col] = np.nan
    return out


def _current_laps(laps: pd.DataFrame, tel: Telemetry) -> pd.DataFrame:
    """Current lap and stint membership with the legacy measured aggregates."""
    keys = ["session_id", "lap_num"]
    current: pd.DataFrame = tel.laps.to_pandas()
    current = current[current["session_id"].isin(laps["session_id"])]
    old_keys = pd.MultiIndex.from_frame(laps[keys])
    current_keys = pd.MultiIndex.from_frame(current[keys])
    if current_keys.isin(old_keys).all():
        current = (
            current.set_index(keys).reindex(old_keys[old_keys.isin(current_keys)]).reset_index()
        )
    duration = (current.pop("end_ms") - current.pop("start_ms")) / 1000
    current["lap_time_s"] = duration.astype(laps["lap_time_s"].dtype)
    for col in ("lap_num", "stint_id"):
        current[col] = current[col].astype(laps[col].dtype)
    old = laps
    if "lap_type" not in old.columns:
        old = old.assign(
            lap_type=np.select([old["is_outlap"], old["is_inlap"]], ["out", "in"], default="full")
        )
    # Preserve the measured in-lap verdict for identical stints. On edited
    # stints, the extractor's last-lap heuristic uses the new membership.
    fields = [*keys, "stint_id", "lap_type", "lap_time_s"]
    changed = pd.concat([current[fields], old[fields]], ignore_index=True).drop_duplicates(
        keep=False
    )
    stint_keys = ["session_id", "stint_id"]
    df = current.merge(
        laps.drop(columns=[c for c in current.columns if c not in keys], errors="ignore"),
        on=keys,
        how="left",
    )
    rebuild = pd.MultiIndex.from_frame(df[stint_keys]).isin(
        pd.MultiIndex.from_frame(changed[stint_keys])
    )
    stint = df.groupby(stint_keys)
    is_outlap = df["lap_type"] == "out"
    is_inlap = (df["lap_type"] == "in") | (
        (df["lap_num"] == stint["lap_num"].transform("max"))
        & (df["lap_time_s"] > 1.2 * stint["lap_time_s"].transform("median"))
    )
    df["is_inlap"] = df["is_inlap"].where(~rebuild, is_inlap).astype(bool)
    if "outlap_from_pit" in df.columns:
        was_outlap = df["is_outlap"].fillna(False)
        from_pit = df["outlap_from_pit"].fillna(False)
        if "speed_kmh_first" in df.columns:
            from_pit = from_pit.where(was_outlap, df["speed_kmh_first"] < 30.0)
        df["outlap_from_pit"] = is_outlap & from_pit
    df["is_outlap"] = is_outlap
    return df[[*laps.columns, *[col for col in df.columns if col not in laps.columns]]]


def _clean_steps_1_to_3(root: Path, laps: pd.DataFrame, cfg: FilterConfig | None) -> pd.DataFrame:
    df = laps.copy()
    if not df.empty and laps_dir(root).exists() and timeseries_dir(root).exists():
        tel = tire_telemetry(root)
        df = _current_laps(df, tel)
        agg = _cleaned_tpms_aggregates(str(root), _dataset_signature(root))
        if not agg.empty:
            cols = [c for c in tpms_lap_columns() if c in agg.columns]
            merged = df[["session_id", "lap_num"]].merge(
                agg[["session_id", "lap_num"] + cols], on=["session_id", "lap_num"], how="left"
            )
            for col in cols:
                df[col] = merged[col].to_numpy(dtype=np.float64)
    out = apply_filters(df, cfg)
    assert isinstance(out, pd.DataFrame)
    return out


def clean_laps(root: Path, laps: pd.DataFrame, cfg: FilterConfig | None = None) -> pd.DataFrame:
    """Masked TPMS aggregates, usability flags and the drift flag for a laps frame read from ``root``."""
    out, drift = clean_laps_but_drift(root, laps, cfg)
    if drift:
        out = mask_corner_sessions(out, drifting_flags(root))
    return out


def clean_laps_but_drift(
    root: Path, laps: pd.DataFrame, cfg: FilterConfig | None = None
) -> tuple[pd.DataFrame, bool]:
    """Return the cleaned frame before drift masking and a flag saying whether the drift mask applies.
    The mask operates on whole (session, corner) pairs.
    """
    if not set(FILTER_INPUT_COLUMNS).issubset(laps.columns):
        if "tire_usable" in laps.columns:
            return laps.copy(), False
        missing = sorted(set(FILTER_INPUT_COLUMNS) - set(laps.columns))
        raise ValueError(f"laps frame lacks the filter inputs {missing}")
    out = _clean_steps_1_to_3(root, laps, cfg)
    drift = not out.empty and laps_dir(root).exists() and timeseries_dir(root).exists()
    return out, drift


def drifting_flags(root: Path) -> frozenset[tuple[str, str]]:
    if not _DRIFT_LEAK.get():
        return _drifting_tpms_flags(str(root), _dataset_signature(root), _HELD_OUT["ids"])
    token = _TRAINING.set(None)
    try:
        return _drifting_tpms_flags(str(root), _dataset_signature(root), _HELD_OUT["ids"])
    finally:
        _TRAINING.reset(token)
