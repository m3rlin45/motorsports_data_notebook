# Shared telemetry reader (M0.2, M0.3, M0.6)

The observation store is schema 9. `TelemetryReader` uses the same Parquet row
groups, native Arrow types, original sample indices, lap/stint identities and
metadata as the extractor. It adds versioned query-time interpretations; the
extractor and native observations do not change.

## Read a release and compare consumers

Use the dataset directory inside a verified release (`<releases>/<id>/dataset`).
The reader opens and verifies the release once per process. The same dataset
directory can be supplied to the existing model and lap simulation commands.
Set `M0_TELEMETRY_MODE=refined` explicitly for the experimental run and
`M0_TELEMETRY_MODE=compatibility` in its paired comparison. A legacy mutable
dataset directory defaults to compatibility, while a pinned release defaults to
refined. A reader's signature includes the release, reader source, mode and
calibration registry digest. Release verification is repeated on a new process.

This example is also exercised by
`tests/tire_etl/test_telemetry.py::test_both_real_consumers_use_the_same_kinematics_and_tpms`.

```python
from pathlib import Path
import numpy as np
from motorsports_data_notebook.tire_etl.telemetry import TelemetryReader
from motorsports_data_notebook.tire_model import cleaning, heat_frame
from motorsports_data_notebook.tire_model.lapsim import frame, samples

root = Path("data/tire_dataset")   # substitute the pinned release's dataset
sid = "2025-11-01_103906_Inferno-86_fuji_a2248"
reader = TelemetryReader(root)
native = reader.native(sid, ["yaw_rate_dps"], family="gyro", start_s=45, end_s=46)
interval = reader.aligned(sid, "yaw_rate_dps", np.arange(45., 46., .1), mode="offline")
tire = heat_frame.heat_inputs(root, sid, heat_frame.SENSOR).kin
lap = frame.load_inertial(root, sid)
np.testing.assert_allclose(tire["lat_g"].to_numpy(), lap.lat_g, equal_nan=True)
tpms = cleaning.load_tpms_timeseries(root, sid)
replay = samples.session_signals(root, sid, "fuji_gp")
print(reader.release_id, reader.calibration_id, replay.info["telemetry_signature"])
print(interval.source, interval.value, interval.valid, interval.reason)
```

Native time ranges are half-open. Aligned results expose raw and corrected
timestamps/values, native sample index (when the selected value has a native
sample), native and output unit, source, sample age, uncertainty, validity,
reason and offline interpolation bracket. Position-derived targets have no
native yaw value. GPS fallback is explicitly marked substituted. A causal
read refuses an offline-only derived target; native causal reads never use a
future sample. The 2 s hold is capped at the logger heartbeat. Continuous
interpolation has a 0.1201 s bracket bound, and controls are held only within
the same stint and outside rejected intervals. A valid sample at the
start of a new stint is eligible immediately.

### Migration

| Earlier active read | Current reader path |
|---|---|
| `cleaning.load_tpms_timeseries` plus its TPMS mask | `group("tpms")` and the shared TPMS mask moved unchanged from cleaning |
| `statespace._read_inputs`, separate TPMS and IR reads | `group("tpms")`, `group("surface")`; heat inputs use the same reader |
| `heat_frame.heat_inputs`, `lapsim.frame.load_inertial`, `lapsim.track` | `kinematics()` format adapter, retaining the stored source/window verdict |
| `lapsim.geometry.load_session_geometry` and raw gyro audit | `group("gps")`, `group("gyro")` |
| `lapsim.samples._channel` and private holds | `controls()`, using shared alignment; maneuver normalization remains downstream |

Warmup fitting uses the shared TPMS and heat readers through cleaning and
statespace; warmup models made from pinned releases carry measurement and
selection provenance. Pressure validation uses those same functions. Lap
replay records the release, reader signature and selection version.
Reader signatures are part of lap index, control sample, TPMS, fit and
session-input cache identities. Use isolated cache directories for comparison
arms. To roll back, reopen the old release, select compatibility, and use its
own cache directory.

The geometry lag fit remains the existing offline course/chord calculation.
Refined mode splits position/velocity alignment at discontinuities, stint
changes and discard transitions. The derived GPS reference for selected
kinematics is calculated separately within continuous intervals. Acquisition
clock correction is an affine calibration of the native timestamp. No
actuator lag is inferred from sample age or clock correction.

### Hard holes

A stored discard verdict travels with selected kinematics and remains invalid
even when there is another nearby usable reading or the car is stationary.
Tyres-frame laying and the fold-specific cached projection apply the same
restriction. The rolling thermal clock marks affected seconds invalid instead
of treating an omitted measurement as zero. The shared lap heat binning
rejects a lap flagged with a hard hole; the D1 gate checks the resulting chain
and production values. Legacy compatibility keeps the pre-migration hole
behavior for comparison.
Refined tire heat uses the existing one-second allowance for derived
acceleration only within a continuous native segment. For example the
centered half-second derivative needs a quarter second of support on
each side. Hold the closest derived value at that edge only while the
native clock is still covered. A missing speed cannot establish standstill.
A hard verdict, removed spike, dropout or stint transition prevents a
bracket across it. Production keeps the rejected native lap number even
when a rolling second belongs to the preceding lap. These heat-specific
rules do not extend the raw measurement clock or its age limits.

## Calibration evidence and validation targets

The registry `data/tire_dataset/calibrations.yaml` documents the applicable
installation facts and their effective intervals. Existing GPS-referenced IMU
rotation and exchanged-axis decisions remain stored with each recording.
They are applied once, by the kinematics verdict. A fitted calibration
requires a reference, uncertainty and effective interval. Unknown accuracy,
axes, lever arms and timing remain unknown, and native units are declared
without implying accuracy. The registry can hold a scale, sign, zero,
acquisition delay, drift, uncertainty and physical range for each channel.
No additional absolute brake, steering, TPMS, infrared, shock or wheel-speed
correction is applied without an independent installed reference. Schema 9
does not retain shock observations. Native wheel speeds are km/h.

The parked TPMS prefix and restart rule are unchanged and shared by both
tire preparation and continuous fitting. Refined alignment reports a rejected
sample separately from missing and stale values. The archived kinematics
verdict identifies frozen IMU windows, outliers and GPS substitutions;
raw observations remain available even where measurements are rejected.

Reproduce selection counts, available rates, the per-window target register
and candidate raw gyro timing/scale diagnostics with:

```sh
uv run --extra tire-model python scripts/m0_telemetry_audit.py \
  data/tire_dataset workspace/m0-window-targets.csv > workspace/m0-calibration-audit.json
uv run --extra tire-model pytest -q tests/tire_etl/test_telemetry.py tests/tire_etl/test_kinematics.py
```

The audit does not alter calibrations using evaluation observations. Its
candidate timing/scale comparisons are diagnostics against GPS, and are not
independent validation targets. GPS-derived yaw shares the motion model's
GPS input. Even when a raw gyro is selected, the session's selection was
qualified using GPS; a blind independent score requires a frozen selection
from training and a separate calibrated heading or yaw reference at a
known reference point. The first and second Inferno 86 powertrain periods
are recorded separately with the June 2026 boundary.

The planted clock experiment recovers a delay of 0.3 s and a drift of 80 ppm
within the 0.01 s event tolerance and rejects a mispaired event. At 10, 30
and 60 m/s, a 0.01 s residual corresponds to 0.1, 0.3 and 0.6 m along
the trajectory respectively. The test also exercises sign/scale, an isolated
out-of-range sample, a discarded interval, a restart and a gap on the native
gear clock. The existing synthetic kinematics tests cover rotated, swapped,
sign-flipped, frozen and outlying IMU measurements.

### Observed committed schema-9 sessions (base 9d3b143)

The native gyro and GPS yaw channels coexist in 28 KK-family Fuji GP sessions
(8 KK-F, 11 KK-F-V2, 9 KK-SII) and 55 Tsukuba 2000 sessions (20, 3, 32).
The subset with TPMS and selected IMU yaw reproduces #798's 18 Fuji and
47 Tsukuba sessions. This explicitly distinguishes presence of both native
channels from a TPMS/selected-gyro population and independently validated
windows. All 38 Inferno 86 IMU-selected yaw sessions in the three release layouts
lack TPMS (2 Fuji, 6 Tsukuba, 30 Sodegaura); the additional session in the
archive is at Minami and also lacks TPMS. The target register has 21,906 rows
across all recorded circuits. It marks every independent-heading comparison
unsupported pending a separate reference.

The 27 Inferno 86 Fuji GP sessions reproduce the baseline yaw source count.
Twenty original-engine sessions use GPS-position yaw and have TPMS, with
stored reference-lap gyro slope 0.866–0.887. Two original-engine sessions
use IMU yaw, have no TPMS and have reference-lap slope 1.014–1.022.
All five replacement-engine sessions use GPS-position yaw and have TPMS,
with slope 0.848–0.872. The last group's raw gyro still remains available
as a diagnostic; its accuracy is unverified. No TPMS requirement is imposed
on motion eligibility.

On sampled sessions with both gyro and GPS, the diagnostic searches
−0.25 to 0.25 s in 0.01 s steps using position-derived yaw and the raw
gyro, thinned every five native GPS samples and restricted to absolute
yaw between 5 and 100 deg/s. The two representative Inferno GPS-selected
Fuji sessions have aligned slopes 0.874 (original engine) and 0.849
(replacement), compared with 0.874 and 0.848 at zero offset. The trial
offsets of 0.01 and 0.06 s do not explain the scale discrepancy. The KK-F,
KK-F-V2 and KK-SII diagnostic slopes after alignment span 1.007–1.039,
with trial offsets 0.03–0.15 s. One selected IMU Fuji Inferno recording
has whole-session slope 0.838 after alignment despite its good stored
reference-lap check; the full-session diagnostic is a coverage/operating
range warning. The audit retains both measurements. No diagnostic slope
or delay derived from the assessment sessions is adopted as a calibration.
