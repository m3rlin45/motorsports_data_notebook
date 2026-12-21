"""Training-time masking and eligibility for raw tire telemetry. Rebuild lap summaries after masking
stale TPMS packets. See docs/tire_model.md §1.0a–a″.
"""

from __future__ import annotations

import logging
from collections.abc import Iterable, Iterator
from contextlib import contextmanager
from dataclasses import dataclass
from functools import lru_cache
from pathlib import Path
from statistics import NormalDist

import numpy as np
import pandas as pd
import pyarrow as pa
import pyarrow.parquet as pq

from ..tire_etl.aggregates import compute_corner_aggregates
from ..tire_etl.dataset import load_group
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


def mask_stale_session_prefix(ts: pa.Table) -> pa.Table:
    """Mask the leading stale-sensor samples in each TPMS channel as NaN."""
    new_table = ts
    for c in CORNERS:
        names = [
            n for n in (f"tpms_press_{c}_bar", f"tpms_temp_{c}_c") if n in new_table.schema.names
        ]
        if not names:
            continue
        arrays = {
            n: new_table.column(new_table.schema.get_field_index(n))
            .to_numpy(zero_copy_only=False)
            .astype(np.float64)
            for n in names
        }
        stale = {n: _stale_prefix_len(a) for n, a in arrays.items()}
        proven = [v for n, v in stale.items() if v < arrays[n].size]
        corner_stale = min(proven) if proven else max(stale.values())
        if corner_stale == 0:
            continue
        for n in names:
            arr = arrays[n]
            idx = new_table.schema.get_field_index(n)
            field = new_table.schema.field(idx)
            arr[:corner_stale] = np.nan
            new_col = pa.array(arr.astype(field.type.to_pandas_dtype()), type=field.type)
            new_table = new_table.set_column(idx, n, new_col)
    return new_table


def mask_stale_stint_starts(
    ts: pa.Table,
    *,
    min_steps: int = STALE_RESTART_MIN_STEPS,
    window_s: float = STALE_RESTART_WINDOW_S,
) -> pa.Table:
    """Mask the held packet a stint starts with after a stop (#371, rule A)."""
    missing = [c for c in ("stint_id", "lap_num", "t_session_s") if c not in ts.schema.names]
    if missing:
        raise ValueError(f"the TPMS table lacks {missing}")
    stint = ts.column("stint_id").to_numpy(zero_copy_only=False)
    lap = ts.column("lap_num").to_numpy(zero_copy_only=False)
    t = ts.column("t_session_s").to_numpy(zero_copy_only=False).astype(np.float64)
    keyed = pd.DataFrame({"stint": stint, "lap": lap}).dropna()
    first_laps = keyed.groupby("stint")["lap"].min().to_numpy()
    in_lap = {ln: lap == ln for ln in first_laps}
    threshold = (min_steps - 0.5) * TPMS_PRESSURE_STEP_BAR
    new_table = ts
    for c in CORNERS:
        p_name, t_name = f"tpms_press_{c}_bar", f"tpms_temp_{c}_c"
        if p_name not in new_table.schema.names:
            continue
        p = new_table.column(p_name).to_numpy(zero_copy_only=False).astype(np.float64)
        stale = np.zeros(p.size, dtype=bool)
        for ln, rows in in_lap.items():
            idx = np.flatnonzero(rows & np.isfinite(p))
            if idx.size < 2:
                continue
            idx = idx[np.argsort(t[idx], kind="stable")]
            changed = np.flatnonzero(p[idx] != p[idx[0]])
            if not changed.size:
                continue
            first, fresh = idx[0], idx[changed[0]]
            if abs(p[fresh] - p[first]) >= threshold and t[fresh] - t[first] <= window_s:
                stale |= rows & (t < t[fresh])
        if not stale.any():
            continue
        for n in (p_name, t_name):
            if n not in new_table.schema.names:
                continue
            idx_col = new_table.schema.get_field_index(n)
            field = new_table.schema.field(idx_col)
            arr = new_table.column(idx_col).to_numpy(zero_copy_only=False).astype(np.float64)
            arr[stale] = np.nan
            new_col = pa.array(arr.astype(field.type.to_pandas_dtype()), type=field.type)
            new_table = new_table.set_column(idx_col, n, new_col)
    return new_table


def mask_stale_tpms(ts: pa.Table) -> pa.Table:
    """Every stale-TPMS rule, in order: the recording's wake-up prefix
    (:func:`mask_stale_session_prefix`), then the held packet at the start
    of each stint (:func:`mask_stale_stint_starts`). The one entry point for
    every consumer of the masked streams; ``ts`` as the latter needs it."""
    return mask_stale_stint_starts(mask_stale_session_prefix(ts))


def load_tpms_timeseries(root: Path, session_id: str) -> pa.Table | None:
    """The session's TPMS streams (plus ``lap_num`` / ``t_lap_s``), masked."""
    ts = load_group(root, session_id, "tpms", columns=TPMS_TS_COLUMNS)
    if ts is None:
        return None
    tpms = [c for c in TPMS_TS_COLUMNS if c in ts.schema.names]
    if not tpms or "lap_num" not in ts.schema.names:
        return None
    cols = ["lap_num"] + (["t_lap_s"] if "t_lap_s" in ts.schema.names else []) + tpms
    return mask_stale_tpms(ts.select(["stint_id", "t_session_s"] + cols)).select(cols)


def recompute_tpms_lap_aggregates(laps: pd.DataFrame, ts: pa.Table) -> pd.DataFrame:
    """Rebuild one session's per-lap TPMS summary columns from ``ts``."""
    out = laps.copy()
    lap_col = ts.column("lap_num").to_numpy()
    values: dict[str, list[float]] = {col: [] for col in tpms_lap_columns()}
    for ln in out["lap_num"].to_numpy():
        lap_ts = ts.filter(pa.array(lap_col == ln))
        for c in CORNERS:
            agg = compute_corner_aggregates(lap_ts, c)
            values[f"tpms_press_{c}_start"].append(agg.press_start)
            values[f"tpms_press_{c}_end"].append(agg.press_end)
            values[f"tpms_press_{c}_min"].append(agg.press_min)
            values[f"tpms_press_{c}_max"].append(agg.press_max)
            values[f"tpms_press_{c}_mean"].append(agg.press_mean)
            values[f"tpms_press_{c}_rise_bar_per_min"].append(agg.press_rise_bar_per_min)
            values[f"tpms_temp_{c}_start"].append(agg.temp_start)
            values[f"tpms_temp_{c}_end"].append(agg.temp_end)
            values[f"tpms_temp_{c}_min"].append(agg.temp_min)
            values[f"tpms_temp_{c}_max"].append(agg.temp_max)
            values[f"tpms_temp_{c}_mean"].append(agg.temp_mean)
            values[f"tpms_temp_{c}_first_valid_s"].append(agg.temp_first_valid_s)
            values[f"tpms_press_{c}_first_valid_s"].append(agg.press_first_valid_s)
    for col, vals in values.items():
        out[col] = np.asarray(vals, dtype=np.float64)
    return out


def _dataset_signature(root: Path) -> tuple[tuple[str, int, int], ...]:
    files = sorted(laps_dir(root).glob("*.parquet")) + sorted(
        timeseries_dir(root).glob("*/*.parquet")
    )
    sig = []
    for f in files:
        st = f.stat()
        sig.append((str(f), st.st_mtime_ns, st.st_size))
    return tuple(sig)


@lru_cache(maxsize=4)
def _cleaned_tpms_aggregates(
    root_str: str, signature: tuple[tuple[str, int, int], ...]
) -> pd.DataFrame:
    root = Path(root_str)
    files = sorted(laps_dir(root).glob("*.parquet"))
    key_cols = ["session_id", "lap_num"]
    if not files:
        return pd.DataFrame(columns=key_cols + tpms_lap_columns())
    laps = pa.concat_tables(
        [pq.read_table(f) for f in files], promote_options="default"
    ).to_pandas()
    parts: list[pd.DataFrame] = []
    for sid, grp in laps.groupby("session_id", sort=False):
        ts = load_tpms_timeseries(root, str(sid))
        if ts is None:
            continue
        parts.append(recompute_tpms_lap_aggregates(grp[key_cols], ts))
    if not parts:
        return pd.DataFrame(columns=key_cols + tpms_lap_columns())
    out = pd.concat(parts, ignore_index=True)
    logger.info("cleaned TPMS aggregates: %d laps in %d sessions", len(out), len(parts))
    return out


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
def _drift_screen(root_str: str, signature: tuple[tuple[str, int, int], ...]) -> pd.DataFrame:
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


@contextmanager
def holding_out(session_ids: Iterable[str]) -> Iterator[None]:
    """Inside the block :func:`clean_laps` flags drifting tyres on the
    threshold read without ``session_ids`` (a holdout fold's held-out
    sessions; :func:`drifting_tpms`' ``without``): the sessions left
    decide which tyres are masked, the held-out ones' among them."""
    before = _HELD_OUT["ids"]
    _HELD_OUT["ids"] = frozenset(str(s) for s in session_ids)
    try:
        yield
    finally:
        _HELD_OUT["ids"] = before


@lru_cache(maxsize=8)
def _drifting_tpms_flags(
    root_str: str,
    signature: tuple[tuple[str, int, int], ...],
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


def _clean_steps_1_to_3(root: Path, laps: pd.DataFrame, cfg: FilterConfig | None) -> pd.DataFrame:
    df = laps.copy()
    if not df.empty and laps_dir(root).exists() and timeseries_dir(root).exists():
        agg = _cleaned_tpms_aggregates(str(root), _dataset_signature(root))
        if not agg.empty:
            cols = [c for c in tpms_lap_columns() if c in agg.columns]
            flagged = agg[["session_id", "lap_num"] + cols].assign(_has_clean=True)
            merged = df[["session_id", "lap_num"]].merge(
                flagged, on=["session_id", "lap_num"], how="left"
            )
            has_clean = merged["_has_clean"].fillna(False).to_numpy(dtype=bool)
            for col in cols:
                cleaned = merged[col].to_numpy(dtype=np.float64)
                current = (
                    df[col].to_numpy(dtype=np.float64)
                    if col in df.columns
                    else np.full(len(df), np.nan)
                )
                df[col] = np.where(has_clean, cleaned, current)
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
    return _drifting_tpms_flags(str(root), _dataset_signature(root), _HELD_OUT["ids"])
