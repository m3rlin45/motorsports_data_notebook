"""Lumped tire heat balance and gas-law pressure inversion. Pressures at the interfaces are gauge bar,
with absolute pressure and kelvin used in the gas law. See docs/tire_model.md §2.
"""

from __future__ import annotations

import math

import numpy as np

P_ATM_BAR = 1.0
T_ZERO_C_TO_K = 273.15


def speed_pressure_factor(v_ms: np.ndarray | float, kappa: float) -> np.ndarray:
    """``P_gas / P_read = 1 + κ·V²``: the TPMS pressure read at speed sits below the cavity gas-law
    pressure.
    """
    v = np.asarray(v_ms, dtype=float)
    return np.asarray(1.0 + kappa * v * v)


def gas_temperature_at_speed_c(
    t_anchor_c: np.ndarray,
    p_anchor_bar: np.ndarray,
    p_bar: np.ndarray,
    v_ms: np.ndarray,
    v_anchor_ms: np.ndarray,
    kappa: float,
) -> np.ndarray:
    """Infer gas temperature in °C relative to a pressure and temperature anchor, correcting both
    readings for speed.
    """
    t_k = np.asarray(t_anchor_c, dtype=float) + T_ZERO_C_TO_K
    p_a = np.asarray(p_anchor_bar, dtype=float) + P_ATM_BAR
    p = np.asarray(p_bar, dtype=float) + P_ATM_BAR
    f = speed_pressure_factor(np.nan_to_num(np.asarray(v_ms, dtype=float)), kappa)
    f_a = speed_pressure_factor(np.nan_to_num(np.asarray(v_anchor_ms, dtype=float)), kappa)
    with np.errstate(invalid="ignore", divide="ignore"):
        out = t_k * p / p_a * f / f_a - T_ZERO_C_TO_K
    ok = np.isfinite(t_k) & np.isfinite(p_a) & np.isfinite(p) & (p_a > 0.3) & (p > 0.3)
    return np.asarray(np.where(ok, out, np.nan), dtype=float)


def t_effective_c(
    t_air_c: float,
    t_road_c: float,
    w_road: float,
) -> float:
    """Blend air and road temperatures by the energy-OUT path weighting."""
    if not 0.0 <= w_road <= 1.0:
        raise ValueError(f"w_road must be in [0, 1]; got {w_road}")
    return (1.0 - w_road) * t_air_c + w_road * t_road_c


def warmup_curve_c(
    t_seconds: float,
    *,
    t_eff_c: float,
    k_kelvin_per_g2: float,
    g2_typ: float,
    tau_sec: float,
    t_start_c: float | None = None,
) -> float:
    if tau_sec <= 0:
        raise ValueError(f"tau_sec must be > 0; got {tau_sec}")
    if t_seconds < 0:
        raise ValueError(f"t_seconds must be >= 0; got {t_seconds}")
    decay = math.exp(-t_seconds / tau_sec)
    warmup_frac = 1.0 - decay
    delta_t_inf = k_kelvin_per_g2 * g2_typ
    start = t_eff_c if t_start_c is None else t_start_c
    return t_eff_c + delta_t_inf * warmup_frac + (start - t_eff_c) * decay


def warmup_two_stage_c(
    *,
    t_outlap_s: float,
    g2_outlap: float,
    t_flying_s: float,
    g2_flying: float,
    t_eff_c: float,
    k_kelvin_per_g2: float,
    tau_sec: float,
    t_start_c: float,
) -> tuple[float, float]:
    """Warm-up from pit exit: an out-lap segment, then the flying laps."""
    t_after_out = warmup_curve_c(
        t_seconds=max(0.0, t_outlap_s),
        t_eff_c=t_eff_c,
        k_kelvin_per_g2=k_kelvin_per_g2,
        g2_typ=g2_outlap,
        tau_sec=tau_sec,
        t_start_c=t_start_c,
    )
    t_hot = warmup_curve_c(
        t_seconds=max(0.0, t_flying_s),
        t_eff_c=t_eff_c,
        k_kelvin_per_g2=k_kelvin_per_g2,
        g2_typ=g2_flying,
        tau_sec=tau_sec,
        t_start_c=t_after_out,
    )
    return t_after_out, t_hot


def gay_lussac_cold_pressure_bar(
    *,
    target_hot_pressure_bar: float,
    t_hot_c: float,
    t_cold_c: float,
    p_atm_bar: float = P_ATM_BAR,
) -> float:
    """Use the gas law at fixed volume via absolute pressure in bar and temperature in kelvin. Return
    cold gauge pressure in bar.
    """
    t_cold_k = t_cold_c + T_ZERO_C_TO_K
    t_hot_k = t_hot_c + T_ZERO_C_TO_K
    if t_hot_k <= 0 or t_cold_k <= 0:
        raise ValueError(
            f"Absolute temperatures must be positive (got T_hot_K={t_hot_k}, "
            f"T_cold_K={t_cold_k})"
        )
    p_hot_abs = target_hot_pressure_bar + p_atm_bar
    p_cold_abs = p_hot_abs * (t_cold_k / t_hot_k)
    return p_cold_abs - p_atm_bar


def t_road_proxy_c(
    *,
    t_air_c: float,
    cloud_cover_pct: float | None,
    sun_factor: float = 1.0,
    delta_sun_max_c: float = 10.0,
) -> float:
    """Estimate track surface temperature from air temp + cloud cover."""
    if cloud_cover_pct is None:
        return t_air_c
    clamped = max(0.0, min(100.0, cloud_cover_pct))
    return t_air_c + delta_sun_max_c * (1.0 - clamped / 100.0) * sun_factor


def warmup_recurrence_step_c(
    *,
    t_current_c: float,
    g2_current: float,
    dt_seconds: float,
    t_eff_c: float,
    k_kelvin_per_g2: float,
    tau_sec: float,
) -> float:
    """One step of the discretized energy-balance ODE (for sanity checks)."""
    if tau_sec <= 0:
        raise ValueError(f"tau_sec must be > 0; got {tau_sec}")
    if dt_seconds <= 0:
        raise ValueError(f"dt_seconds must be > 0; got {dt_seconds}")
    decay = math.exp(-dt_seconds / tau_sec)
    growth = 1.0 - decay
    return t_eff_c + (t_current_c - t_eff_c) * decay + k_kelvin_per_g2 * g2_current * growth
