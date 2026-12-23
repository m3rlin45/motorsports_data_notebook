"""SUGO photo registration parameters and survey-specific exclusions."""

from __future__ import annotations

import numpy as np

from . import survey as sv
from . import survey_registration as registration

SIGMA_M = registration.SIGMA_M
PRIOR_WEIGHT = registration.PRIOR_WEIGHT
MATERN_SCALE_M = registration.MATERN_SCALE_M
MATERN_RIDGE = registration.MATERN_RIDGE
HOLDOUT_RADIUS_M = registration.HOLDOUT_RADIUS_M
fit_displacement = registration.fit_displacement
predict_displacement = registration.predict_displacement
STATION_INTERVAL_M = 5.0
MATCH_CONFIG = registration.MatchConfig()

# Station ranges from the SUGO photo comparison panels. Adjacent panels
# intentionally overlap. The pit lane uses its own station axis.
ROAD_REGIONS = (
    ("T1", 225, 355),
    ("T2", 345, 485),
    ("T4", 700, 855),
    ("T5–T6", 840, 995),
    ("Back straight", 1380, 1810),
    ("Final entry", 2550, 2730),
    ("Final inside", 2710, 2970),
    ("Final exit", 2950, 3200),
)


def _exclude(lane: int, prefix: str, station: np.ndarray) -> np.ndarray:
    # Exclude the pit-entry footbridge, the pit wall beside the grid
    # and the shadow across the road near the end of the uphill straight.
    if lane:
        return np.asarray((station >= 70) & (station <= 105))
    return np.asarray(
        ((station > 3275) & (station < 3315))
        | ((station > 1200) & (station < 1240))
        | ((station < 10) & (prefix == "right_"))
    )


def measure_controls(
    gsi: sv.Ortho, miyagi: sv.Ortho, road: dict[str, np.ndarray], pit: dict[str, np.ndarray]
) -> np.ndarray:
    return registration.measure_controls(
        gsi,
        miyagi,
        road,
        pit,
        station_interval_m=STATION_INTERVAL_M,
        exclude=_exclude,
        config=MATCH_CONFIG,
    )


def assess_controls(controls: np.ndarray) -> dict[str, object]:
    return registration.assess_controls(controls, road_regions=ROAD_REGIONS)
