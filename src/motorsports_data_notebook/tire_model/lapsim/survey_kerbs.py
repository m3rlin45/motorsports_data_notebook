"""Read alternating blocks along the fitted GSI edges without moving those edges."""

from __future__ import annotations

from dataclasses import dataclass
from typing import Literal

import numpy as np

from . import survey as sv
from . import survey_okayama as so

HEADER = (
    "The table follows the main racing loop through the junctions. It omits pit lane, "
    "shortcut and blend geometry. Kerb extents follow repeating blocks in the photo. "
    "Limits use the kerb's outer edge where detected, otherwise the assumed 0.26 m "
    "paint allowance. Kerb heights, paint widths and residuals are unavailable."
)

TSUKUBA_HEADER = HEADER.replace(
    "repeating blocks", "visually selected bright bands measured across the edge"
)

# Longitudinal search windows in metres read on plain GSI strips. Motegi's
# faded paint has only 2–4 DN of modulation. At this contrast, aliasing
# along the grid and the pit wall can also appear periodic. Search only
# where the strips show broad painted bands. Keep the oval crossings open.
MOTEGI = {
    "left": (
        (95, 204),
        (240, 358),
        (400, 519),
        (938, 975),
        (1046, 1126),
        (1470, 1744),
        (1827, 1872),
        (2040, 2120),
        (2277, 2344),
        (2723, 2775),
        (3000, 3154),
        (3244, 3352),
        (3736, 4015),
        (4044, 4119),
        (4224, 4255),
        (4344, 4378),
        (4437, 4459),
        (4503, 4554),
    ),
    "right": (
        (242, 310),
        (342, 381),
        (776, 890),
        (962, 1029),
        (1148, 1246),
        (1640, 1691),
        (1916, 2004),
        (2184, 2248),
        (2393, 2477),
        (2671, 2706),
        (2780, 2882),
        (3150, 3245),
        (4381, 4448),
    ),
}

TSUKUBA = {
    "left": ((156, 202), (309, 382), (448, 506), (1323, 1378), (2034, 2108)),
    "right": (
        (211, 334),
        (535, 554),
        (596, 617),
        (706, 754),
        (846, 886),
        (1041, 1095),
        (1236, 1313),
        (1896, 1942),
    ),
}

# Search only the broad, alternating strips on the Autopolis orthophoto.
# Narrow dashed lines and the chevrons on the pit islands also repeat.
AUTOPOLIS = {
    "left": (
        (708, 808),
        (986, 1045),
        (1210, 1250),
        (1296, 1355),
        (1411, 1447),
        (1502, 1552),
        (1602, 1622),
        (1694, 1741),
        (1837, 1874),
        (1920, 2128),
        (2575, 2679),
        (3173, 3258),
        (3518, 3585),
        (3686, 3740),
        (3824, 3868),
        (3941, 4050),
        (4115, 4151),
        (4382, 4432),
    ),
    "right": (
        (685, 738),
        (1253, 1319),
        (1360, 1402),
        (1460, 1493),
        (1564, 1598),
        (1626, 1708),
        (1771, 1828),
        (1879, 1905),
        (2132, 2187),
        (2214, 2387),
        (2573, 2613),
        (2687, 2724),
        (3107, 3173),
        (3278, 3422),
        (3629, 3715),
        (3735, 3827),
        (3873, 3926),
        (4055, 4101),
        (4157, 4354),
        (4441, 4504),
    ),
}

Track = Literal["autopolis", "suzuka", "sodegaura", "motegi", "tsukuba", "sugo"]


@dataclass(frozen=True)
class Pattern:
    frequencies: tuple[float, float, float]  # cycles/m, np.arange arguments
    contrast: float  # green-channel response, 8-bit image
    max_width: float  # m


PATTERNS = {
    "autopolis": Pattern((0.34, 0.71, 0.025), 3.0, 2.3),
    "suzuka": Pattern((0.375, 0.69, 0.03), 4.5, 2.3),
    "sodegaura": Pattern((0.2, 0.46, 0.02), 2.4, 3.0),
    "sugo": Pattern((0.38, 0.76, 0.025), 4.0, 2.7),
    "motegi": Pattern((0.365, 0.81, 0.025), 1.25, 2.6),
}

STEP_M = 0.25
ACROSS_M = 0.1
OFFSETS = np.arange(-10, 41) * ACROSS_M


def _smooth(width: np.ndarray, *, span_m: int = 8) -> np.ndarray:
    from scipy.ndimage import gaussian_filter1d, median_filter

    filtered = median_filter(width, size=int(span_m / STEP_M) + 1)
    return np.asarray(gaussian_filter1d(filtered, 2.5 / STEP_M))


def _bright_bands(red: np.ndarray, ss: np.ndarray, side: str) -> np.ndarray:
    from scipy.ndimage import gaussian_filter1d

    smoothed = gaussian_filter1d(red, 3 / STEP_M, axis=0)
    peak_idx = smoothed[:, 11:22].argmax(axis=1) + 11
    peak = smoothed[np.arange(len(ss)), peak_idx]
    outside = smoothed[:, 25:36].min(axis=1)
    beyond = np.arange(len(OFFSETS)) > peak_idx[:, None]
    end = (beyond & (smoothed < ((peak + outside) / 2)[:, None])).argmax(axis=1)
    width = OFFSETS[end] - 0.5 * ACROSS_M
    valid = (
        ((peak - outside) > 14) & ((peak - smoothed[:, 0]) > 25) & (width >= 0.95) & (width <= 2)
    )
    result = np.full_like(ss, np.nan)
    for lo, hi in TSUKUBA[side]:
        indices = np.flatnonzero(valid & (ss >= lo) & (ss <= hi))
        if len(indices) < (hi - lo) / STEP_M * 0.6:
            continue
        run = slice(indices[0], indices[-1] + 1)
        result[run] = _smooth(np.interp(ss[run], ss[indices], width[indices]))
    return result


def _widths(green: np.ndarray, ss: np.ndarray, track: Track, side: str) -> np.ndarray:
    """Width beyond the edge in metres, NaN off kerbs."""
    from scipy.ndimage import binary_closing, gaussian_filter1d

    model = PATTERNS[track]

    hp = green - gaussian_filter1d(green, 1 / STEP_M, axis=0)
    band = hp[:, 14:22].mean(axis=1)
    freqs = np.arange(*model.frequencies)
    wave = 2 * np.exp(2j * np.pi * ss[:, None] * freqs)
    sigma = 3 / STEP_M
    response = gaussian_filter1d(wave * band[:, None], sigma, axis=0)
    j = abs(response).argmax(axis=1)
    idx = np.arange(len(ss)), j
    amplitude = abs(response[idx])
    rms = np.sqrt(gaussian_filter1d(band**2, sigma))
    coherence = amplitude / np.maximum(np.sqrt(2) * rms, 1e-5)

    carrier = (wave[idx] * response[idx].conj()).real / np.maximum(amplitude, 1e-5)
    profile = gaussian_filter1d(hp * carrier[:, None], sigma, axis=0)

    narrow = profile[:, np.argmin(abs(OFFSETS - model.max_width))] < 0.5 * amplitude
    mask = (amplitude > model.contrast) & (coherence > 0.52) & narrow
    if track == "sugo":
        # The pit entry island has alternating chevrons on the front straight.
        mask &= (ss > 250) & (ss < 2980)
    widths = np.full_like(ss, np.nan)
    windows = {"motegi": MOTEGI, "autopolis": AUTOPOLIS}.get(track)
    if windows is not None:
        runs = [(int(a / STEP_M), int(b / STEP_M)) for a, b in windows[side] if a < ss[-1] - 14]
    else:
        runs = sv.runs(binary_closing(mask, np.ones(35)))
    for start, stop in runs:
        run = slice(start, stop)
        if (
            stop - start < 14 / STEP_M
            or amplitude[run].max() < 1.33 * model.contrast
            or np.median(coherence[run]) < (0.55 if windows is not None else 0.68)
        ):
            continue
        freq = freqs[j[run]]
        keep = np.flatnonzero(
            (amplitude[run] >= 0.5 * np.median(amplitude[run]))
            & (abs(freq - np.median(freq)) <= 0.1)
            & mask[run]
        )
        if not len(keep) or keep[-1] - keep[0] < 10 / STEP_M:
            continue
        run = slice(start + keep[0], start + keep[-1] + 1)
        sample = np.arange(run.start, run.stop)
        if windows is not None:
            sample = sample[mask[run]]
        measured = np.empty(len(sample))
        for n, i in enumerate(sample):
            row = profile[i]
            k = row[14:23].argmax() + 14
            level = row[k] * 0.5
            while k + 1 < len(row) and row[k + 1] > level:
                k += 1
            measured[n] = OFFSETS[k] + 0.5 * ACROSS_M
        valid = (measured >= 0.6) & (measured < model.max_width)
        if not valid.any():
            continue
        good = sample[valid]
        for segment in np.split(good, np.flatnonzero(np.diff(good) > 22 / STEP_M) + 1):
            if segment[-1] - segment[0] < 10 / STEP_M:
                continue
            interval = slice(segment[0], segment[-1] + 1)
            w = np.interp(ss[interval], ss[good], measured[valid])
            widths[interval] = _smooth(w, span_m=16 if windows is not None else 8)
    return widths


def read_kerbs(survey: sv.Survey, photo: sv.Ortho, track: Track) -> None:
    """Update photo kerb and limit columns only. Use published edge precision."""
    c = survey.columns
    length = round(survey.length_m, 6)
    s = c["s_m"].round(6)
    ss = np.arange(0.0, length, STEP_M)
    heading = np.unwrap(c["heading_rad"].round(9))
    th = np.interp(ss, np.r_[s, length], np.r_[heading, 2 * heading[-1] - heading[-2]])
    x = np.interp(ss, s, c["x_m"].round(6), period=length)
    y = np.interp(ss, s, c["y_m"].round(6), period=length)
    for side, sign in (("left", 1), ("right", -1)):
        edge = c[f"{side}_m"].round(3)
        d = sign * (np.interp(ss, s, edge, period=length)[:, None] + OFFSETS)
        rgb = so.ortho_bilinear(
            photo, x[:, None] - np.sin(th)[:, None] * d, y[:, None] + np.cos(th)[:, None] * d
        )
        if track == "tsukuba":
            widths = _bright_bands(np.nan_to_num(rgb[..., 0]), ss, side)
        else:
            widths = _widths(np.nan_to_num(rgb[..., 1]), ss, track, side)
        c[f"{side}_kerb_m"] = edge + widths[np.rint(s / STEP_M).astype(int)]
    sv.limit_columns(survey)
