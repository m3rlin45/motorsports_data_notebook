# Cold tire pressure model (schema v6)

Given a circuit, car, compound, surface condition, pace, flying lap and target
hot pressures, the calculator predicts the gauge pressure to set at each
corner. Enter the current tire temperatures if the tires are still warm.

~~~bash
just tire-predict --track tsukuba_2000 --car KK-SII --lap 5 --ambient 18 --hot-all 1.95
~~~

The calculator reads the committed [model](../data/tire_dataset/tire_model.json).
For changes to a track, car, heat chain or pressure fit, follow the
[evaluation and landing procedure](calculator_evaluation.md). The owner
decides on defaults, porting the solver and removing logged entries.
Keep the evaluation criteria and pairings fixed when assessing a change.

This reference keeps the section identifiers used by the code and other
guides. The [original research log][history] contains the measurements,
review notes and alternatives behind each decision. Historical numbers
below use the data and protocol of their run. See §3.2a for the strict
holdout and §4 for recent measurements.

## 1. Data and training-time cleaning

Read the [dataset guide](../data/tire_dataset/README.md) before changing
the extractor or dataset. Preserve native samples. Apply model exclusions
in `tire_model/cleaning.py`, then retrain. Change query-time loaders for
shared interpretations of the samples. Changes to the extractor's output
require a version bump and re-extraction.

### 1.0a Cleaning order

`warmup_table._load_filtered_laps`, the validation loaders and
`statespace._session_timeseries` must agree on which data they use.

1. Apply the tire reader's `TIRE` corrections to mask stale TPMS samples (§1.0a′).
2. Rebuild per-lap summaries from the masked streams. The first live
   reading can be well into the out-lap.
3. Record `tire_usable` and `exclude_reason`. Out-laps need 60 rolling
   seconds. Exclude in-laps. Reject short flying laps (<30 s) and laps
   slower than 1.4 times the stint's best **flying** lap. A short in-lap
   once excluded every flying lap in a stint (#391). Require a pressure
   range over 0.003 bar on at least one corner.
4. Mask individual drifting corners (§1.0a″) and respect the human
   blacklist (§2.8) in training and scoring.

`just tire-clean-laps` materializes the cleaned table for DuckDB.

### 1.0a′ Stale packets and the anchor (#371)

A sleeping module repeats its last packet. At session start, mask each
corner's pressure and temperature until either changes. A pair frozen
throughout stays masked. After a pit stop the temperature can refresh
before the pressure, so repeat a pressure-specific check at **every**
stint start, including the first.

On the lowest `lap_num` in the stint, compare the first different finite
pressure to the first finite one. If the change occurs within 60 s and
is at least 2.5 × `TPMS_PRESSURE_STEP_BAR` (about 78 mbar), mask both
streams up to that change. A count is 31.3 mbar, rounded to 0.01 bar.
The threshold separates two counts, possible on a hot restart, from three.
Anchor at the actual first valid time on the rolling clock, even when the
out-lap has no reading and the anchor falls on a later lap.

The owner selected rule A. On 5,751 paired rows it reduced logged
calculator MAE from 43.60 to 37.53 mbar. It can discard a good reading.
In a4512 RR, re-anchoring at 1.79 instead of 1.88 bar raised held-out
MAE from 15.8 to 91.8 mbar. See the [case review][packets].

### 1.0a″ A corner losing gas (#373)

`gas_drift_screen` uses laps with finite means and ≤1 °C temperature
range on all four tires. Require eight usable steady laps spanning at
least 15 min. Count every lap on the on-track clock. For each corner
regress log((P + 1.013)/(T + 273.15)) less the mean log of the other
three on time. Multiply the slope by the span to measure relative change.

Across N screened tire-sessions use the median and 1.4826 × MAD.
Flag only a loss below median − z × scale, z = Φ⁻¹(1 − 0.05/N), and
only if each reference tire against the remaining two is within z scales.
Mask that corner for the session. In November 2026 the cutoff was −2.73%
and flagged the Inferno's FL at Sodegaura in a1599 and a1603. A leak and
sensor drift look alike. Estimate the threshold on training sessions in
each strict fold.

### 1.0b Layouts and recordings (#209)

`tire_etl/layouts.py` resolves the most specific layout whose gates GPS
crosses and re-splits laps at the correct finish. Use median GPS path
length between crossings against nominal `lap_length_m` when layouts
share gates. Use dash names only to break remaining ties. “Fuji GP Sh”
recordings covered the 4.56 km GP circuit. Retain `layout_id` for geometry
and `track_canonical` for venue pooling. Prefer one XRK per stem regardless
of case over a duplicate XRZ. Audit with `just tire-track-audit`.

### 1.0c Notes

Merge distinct RaceStudio Long Comments into `sessions.comment`. Parse
the day's notes once with all session comments, cache in
`session_notes/<date>.json` and rebuild `notes_matches.parquet` from it.

### 1.0d Native rates and IMU validation

Each raw timebase has its own row group. Read through `Telemetry`. The
`SIM` reader aligns controls on the position clock and returns corrected
kinematics on their selected native clock with `alignment(session_id)`.
GPS runs at 25 Hz,
IMU channels at 50 Hz or in bursts, TPMS at 1.25 Hz per corner and IR at
10 Hz on separate clocks. Keep coordinates at float64 for curvature.

Check the fastest covered full lap against a smoothed position and speed
reference. Lateral acceleration is V²κ, yaw Vκ (right positive), and
longitudinal acceleration ΔV/Δt over 0.5 s. Reject acquisition fixes and
isolated jumps before interpolation. Check coverage, excitation, slope,
correlation, offset and cross-axis correlation. Validate the gyro
separately. Body roll can make 0.92–0.97 a healthy lateral slope. The
Inferno 86 and SFJ gyros that read 0.87 × Vκ require fallback.

On the KK-SII from 2026-03-18 the dash logged longitudinal acceleration
as `LateralAcc` and lateral as `InlineAcc`, signs intact. If exchanging
axes passes both checks, use `imu_swapped`. Try `imu_rotated` only
after normal and exchanged checks fail (§2.12, #247). Correct on read,
leaving stored channels intact. See [validation history][imu] and
`just tire-kinematics-audit --recheck`.

### 1.0e Window selection and holes

The session decides whether and how to use the IMU. Choose the sensor
in each 20 s window because an otherwise healthy stream can stop.

- Prefer a validated IMU with samples within 0.5 s of ≥90% of GPS samples.
  A flat lateral channel (SD <0.1 g against ≥0.3 g at mean speed ≥15 m/s)
  is frozen. More than three windows with correlation below 0.5 against
  an excited, sane reference disqualify the session's IMU. A single
  mismatch may be a bad position fix.
- Fall back to validated GPS channels or position-derived acceleration.
  Check for >3 g on the smoothed moving series. Without coverage from
  either source mark `discard` on every timebase in the window.
- Keep the hole visible as missing dynamics and omit affected laps from
  the pace check. A fit segment restarts from the mean pressure-implied
  temperature of the first ten scored seconds after a hole. Treating
  missing input as zero gave τ = 73 s on a synthetic 300 s stint.
  Restarting gave 302 s.

This selection still matters for the track and car models and the
sensor-frame comparison. Production pressure heat uses §2.12's tire frame.

### 1.0f Vehicle profiles and controls (#254)

Apply `session_overrides.yaml` by file before grouping. Keep
`car_declared` and the manifest's `car_override`. Resolve a profile with
`profiles.get_profile_for_log` using logger and vehicle. Three cars share
the SW4. The KK-F's 6521016 and 6520348 use `kk_f_dl`, the latter only
by vehicle because the Cayman also used it.

The KK-F ECU's `TA` (5–84°) is distinct from `Throttle_PCT`. Hold
change-logged brake and throttle values until the next sample. Plain
sample means over-weight changes. In `brake_bar`, the SW4's
`P_Brake_Actual` is 0.625 × the earlier `P_Brake` count. Use `GP` for
gear and check sentinels, non-finite pressure, steering dropouts and
front-left wheel speed spikes on read. See [channel and car evidence][controls].

## 2. Thermal model

### 2.0 Heat and weather

A single effective thermal mass represents each tire. With slip near
optimum, dissipated power scales with contact force times speed. The
constant slip fraction and thermal capacity are absorbed in a. Split
the forces into bounded shares of car weight. Add their components in
quadrature. Inputs are acceleration in g and speed V in m/s.

    dT_i/dt = a · q_i(t) − b_A · (T_i − T_eff)                 [K/s]

    q_i = V · √( F_y,i² + F_x,i² )                              [G·m/s;  V in m/s]

    lateral:  F_y,i = p_A · λ_i · |lat|
              λ_i = ½ (1 + tanh(|lat| / g_transfer))   outer tyre of the axle (the side the turn loads)
              λ_i = ½ (1 − tanh(|lat| / g_transfer))   inner tyre
              p_front = p_f,  p_rear = 1 − p_f
    braking:  F_x,i = ½ · β_A · |long|                  (long < 0;  β_front = brake bias, β_rear = 1 − β_front)
    accel:    F_x,i = ½ · long                          (long > 0;  driven axle only)

Use the same heat per unit force for braking, drive and cornering. The
front weight share, brake bias and driven axle come from `CAR_FACTS`.
There is no fitted coefficient for a circuit. Its effect enters through
the driving series or the lookup of heat and duration (§2.7).

`T_eff = 0.8 T_air + 0.2 T_road` is the cooling sink. Without measured
road temperature, use the air temperature plus a solar increment of up
to 10 °C scaled by clear-sky fraction. `_attach_weather` interpolates
the circuit's AMeDAS thermometer to the session midpoint (start plus
half summed on-track time). Require a reading on each side within 30 min.
Correct altitude at 6.5 K/km. Fall back to the start hour of the circuit
record (§2.9), then the track median. `t_air_source` records `amedas`,
`archive`, `median` or `none`. Use consistent temperatures in fits and
scores.

#### 2.0a Constants and units

| Quantity | Scope | Meaning |
|---|---|---|
| a | Car, condition | Heating rate in K/s per G·m/s |
| b | Car, axle, condition | Cooling rate in s⁻¹ |
| τ = 1/b | Same | Seconds to close 63% of the remaining gap |
| K = a/b | Base by axle | Equilibrium rise in K per G·m/s |
| g_transfer | Car | Lateral g at which the outer tire carries 88% of that axle's lateral load |
| κ | Car | Speed correction in (m/s)⁻² |
| m | Car, compound | Dimensionless multiplier on K |

The ratio τ_front/τ_rear equals K_front/K_rear by construction with
one a per car and condition. It cannot establish that exposed rear
tires cool faster.

#### 2.0b–d Which terms earned their place

[October ablations][ablation] used five session folds and unseen circuits.
The baseline scored 0.0513 and 0.0595 bar MAE. Equal left/right shares
cost 2.5% and 4.2%. Omitting κ cost 2.3% on sessions but gained 1.3% on
unseen circuits. Keep it for its measured effect on the instrument.
Free brake and drive efficiencies gained 0.6% on known circuits and lost
6.4% on unseen ones. They absorbed the training circuits' braking mix.
Removing track coefficients improved unseen performance by 18%.
Free corner gains also absorbed direction mix. Longitudinal transfer
of the lateral share was poorly identified.

### 2.1 Energy balance

    m_thermal c dT/dt = α q(t) − (h_air + h_road)(T − T_eff)
    a = α/(m_thermal c)       b = (h_air + h_road)/(m_thermal c)

Temperatures are in °C, differences in K. Pressure observes the gas.
The tread, carcass and air inside the tire can have different temperatures.

### 2.2 Closed form

For a segment with constant average q and sink, over t rolling seconds,

    T_end = T_eff + K q (1 − exp(−t/τ)) + (T_start − T_eff) exp(−t/τ).

Use the previous segment's end as the next start. Assuming equilibrium
at every pit exit shortens the fitted τ and biases repeat runs.

#### 2.2a Pressure-implied gas temperature

Use TPMS temperature for the initial condition. The valve sensor trails
gas temperature by about two minutes. Its pressure responds much faster,
in 31.3 mbar steps (roughly 3.6 K at 2.5 bar absolute).

    T_gas_K = T_start_K × P_gas_abs / P_start_gas_abs

#### 2.2a′ Speed correction

At speed v, `P_read_abs = P_gas_abs / (1 + κ v²)`. Correct **both**
anchor and observation at their respective speeds. Tire growth and
sensor acceleration produce a nearly instantaneous shift. The early
Inferno fit gave about 3% at 200 km/h. `apply_speed_correction` applies
the same convention in compound fitting and scoring. Calculator targets
are standstill values. A dash at speed can read lower.

#### 2.2b Out-lap

Use the first live pit-exit reading (§1.0a′) and measured out-lap
intensity during fitting. Predict with the bucket's out-lap duration
and intensity, then N flying laps with the requested pace.
`warmup_two_stage_c` supports a duration override or no out-lap.
Older artifacts missing this table use zero duration.

### 2.3 Clock

Count only rolling time above 5 km/h. Exclude the grid wait. In the fit,
a lap dropped for scoring within a stint still advances the clock and
heats the tire wherever the dynamics exist. A hole requires re-anchoring.

### 2.4 Pressure to set

    P_cold = (P_target_hot + 1.0) × (T_start + 273.15)/(T_hot + 273.15) − 1.0

Use gauge bar and °C. The model assumes constant gas amount and volume
at rest and a 1 bar atmospheric offset. Use `cold_tire_temp_c` for both
the curve's starting state and the cold side of the gas law. It defaults
to ambient air. The road blend belongs only in the cooling term.

### 2.5 Parameter pooling

`CAR_FIT_ALIASES` pools KK-SII, KK-F and KK-F-V2 as FJ for thermal
parameters, compounds and prefills. The lap simulation distinguishes
their chassis, engines and setup (§2.12 C2). For τ and base K read
the car/corner/condition, then dry if wet, then the car/corner mean,
car mean and finally the artifact prior.

#### 2.5a Logged entries per raw car (#383)

The owner enabled raw-car entries with rule (b). Require two training
sessions and a pace curve. Write heat, lap time and out-lap together.
This guard applies to the research tables. The calculator uses only
the simulated entries in §2.7.

The [paired test][raw] required no pooled or exposed-session regression,
≤2 mbar loss on the KK-F's then-damp Tsukuba cell and ≤3 mbar in any
exposed car/condition cell. All passed. Of 128 sessions 57 were exposed.
MAE fell 43.71 → 43.53 mbar, below the 0.41 mbar detectable effect.
The worst cell rose 1.24 mbar. The guard left held-out lookups unchanged.

### 2.6 Fitting procedure

#### 2.6a Per-second fit

`statespace.fit_physical` calls `fit_cells` with one lateral transfer
scale per car. Fit dry cells first by bounded least squares in log space
(τ between 30 and 3,000 s). In wet cells keep car constants fixed, allow
a to change, and constrain b_wet ≥ b_dry. Require three sessions for a
car's wet fit. Derive K directly and compute logged corner intensities
from the fitted stints. No second pass fits track coefficients.

Hold inputs constant for each second and apply §2.2 exactly. Score finite
pressure from the anchor onward, with ≥60 scored seconds per continuous
segment and corner. The times of quantized pressure changes identify
the curve better than a single lap-end sample. Restart both cumulative
sums at every independent block (`_sum_blocks`). Otherwise long prior
stints can corrupt finite differences in the optimizer's Jacobian.

#### 2.6b–d Experiments and unresolved warm-up shape

- |g|·V beat the small-slip g² proxy. The apparent gain from using set
  pressure failed instantaneous-pressure and cross-car controls. The
  initial setting can encode the driver's anticipation of tire state.
- A second tread node followed some IR swings but missed cooling on
  Fuji's straight and retained +0.024 bar lap-end bias. That experiment
  predates κ. Refit the corrected observable before interpreting it.
- Freeing axle gains gave τ ratios 1.10 (FJ) and 0.84 (Inferno) but the
  result depended on Tsukuba. The Inferno warms faster and levels earlier
  than the single node predicts. Across 17 warm stops, loss was about
  2 mbar per 100 s against 27 at rolling τ. Speed-dependent cooling had
  near-zero slope on the rolling sample, with <1% below 15 m/s. Use
  held-out stops and cool-down laps to test that regime. No shape term
  was adopted for #381. See [experiments][heat].

### 2.7 Artifact: `tire_model.json`

The model serializes to a versioned JSON committed under
`data/tire_dataset/tire_model.json` (`schema_version: 6`). Top-level keys:

Fitted tables:

- `tau_sec_by_car_corner_cond` — warmup time constants with stderrs
- `K_buckets` — pooled K per (car, corner, condition) with stderrs and
  `from_single_track` flags
- `K_by_car_compound_corner_cond` — compound-specific K (decomposed
  base × multiplier products, ready to use; see §2.11)
- `K_compound_multipliers` — the fitted per-(car, compound) ratios; the
  predictors scale the car's wet K by them for a compound with no wet K
  (§2.11)
- `heat_input` — the schema-v5 heat input: form, `v_ref_ms`, `force_exp`,
  `speed_exp`, `geometry_by_car`, `drive_by_car`, `brake_by_car`
- `corner_defaults_by_car_corner_cond` — hot temperature and pressure
  targets for the corner cards.
- `g2_typ_by_track_car_cond`, `lap_time_typ_by_track_car_cond` and
  `outlap_typ_by_track_car_cond` contain simulated heat and its pace
  curve, typical lap time and out-lap. The corresponding
  `*_by_track_raw_car_cond` tables hold the individual FJ cars.
  `sim_entries.ship_entries` retains only `source: "sim"` at export.
  Logged tables remain in memory for research.
- Python and JavaScript require all three rows for the exact track, car
  and condition. The simulated curve interpolates per-corner intensities
  between knots. The pace flag describes support for the requested time.
  A missing entry means no prediction.
- `entry_coverage` records heat, lap time, out-lap and curve for each
  cell, with a reason for refusals. Five tracks × four raw cars × two
  conditions give 40 complete cells. The ten pooled FJ cells have no
  answer. Unsupported layouts have no simulated rows.
- `simulation` records export provenance, rules, conditions, cells and
  GSI attribution. The calculator displays attribution for each prediction.
- `rain_thermal` — how rain τ/K are fitted (τ bound, session minimum; §2.9)

Config + provenance:

- `car_aliases` — raw car label → pooled fit label (e.g. `KK-F` / `KK-F-V2`
  / `KK-SII` → `FJ`: near-identical FJ-series machines on the same tires
  train one car; the KK-F-V2 is the KK-F with a new intake). Every
  constant is looked up by the pooled label, so raw names keep working;
  only the raw car's own simulated entries can answer for its laps.
- `g2_lap_time_model` — pace-scaling method (`uniform_scaled_lap_shares`), physics fallback exponent, multiplier clamp
- `energy_balance` — the `w_road` config + T_road proxy formula
- `gay_lussac`, `conditions`, `corners`, `priors_when_no_fit`,
  `min_samples_per_bucket` — constants the consumers sanity-check against
- `fallback_order_for_K` — fitted constant lookup order
- `sensor_blacklist_applied` — audit trail of masked (session, corner) pairs
- `schema_version`, `fit_at_utc`, `model_form`

The legacy `g2` and `kelvin_per_g2` field names survive for compatibility.
In this model intensity is q (G·m/s). The serialized values and
`heat_input` specify what a particular fit used.

### 2.8 Sensor blacklist

`just tire-sensor-audit` proposes channels with temperature SD below
1 °C over at least four usable laps. Have a human confirm each failure
before adding it to [sensor_blacklist.yaml](../data/tire_dataset/sensor_blacklist.yaml).
The original eight flags were the Inferno's RL at Fuji, the KK-SII's RR
over five Fuji sessions and its RL twice at Tsukuba. See the [session
IDs and stuck values][sensors]. Session-wide frozen pairs already fall
to the prefix mask.

### 2.9 Track condition

Owner decisions #448 and 2026-12-12. See [weather sources](weather_sources.md)
and the [water balance](track_moisture.md) for sources and sensitivity.

`weather_record.py` overlays station quantities independently on existing
Open-Meteo hours. Use six complete 10-minute amounts in (ts − 1 h, ts]
for precipitation, altitude-corrected temperature and measured humidity
at ts, and the preceding 10-minute mean wind × 3.6 for km/h. Missing
values, cloud, pressure and wind direction come from the archive.
`lapsim/car.air_state` uses this same record for the nearest hour.

    d_next = clamp(d + P − E, 0, 1 mm)
    E = 0.109 × VPD × (1 + 0.54 u₂) mm/h

Use vapor pressure deficit in kPa and wind at 2 m in m/s (0.748 ×
10 m speed). Use §2.0's road proxy in daylight at mid-hour, air
temperature at night. Begin dry and reset after any hourly gap. Cache
two preceding JST days. Log lead-in below 48 hours and still compute
the label. A maximum film ≥0.98 mm over hours overlapping the session
means wet. Otherwise use dry. Exclude unknown sessions without coverage.

Only the owner's [condition overrides](../data/tire_dataset/condition_overrides.yaml)
supersede the label by track and date. Preserve measured film columns.
Use the same sidecar for fitting, validation and the simulation index.
Notes and pace cannot change the label. The old damp class mixed grip
regimes. Do not restore it or a film-depth term without new evidence.
The fixed-fold test on 168 sessions improved from 36.09 to 33.76 mbar
with station inputs and two states together. Neither change alone
accounted for that gain. Using dry heat for a wet lap can
overestimate heating and recommend too little cold pressure.

### 2.10 Target lap time and logged pace curves

Set both rolling time (N × target seconds) and heat at the requested
pace. For **logged** entries, `pace_sim.py` takes the 15 laps nearest
typical time. For m = lap time / target, scale V by m, lateral g by m²
and dt by 1/m. Keep longitudinal g fixed at braking and traction levels.
Recompute shares and take median corner ratios over laps at nine times
from 0.75 to 1.5 × typical. Use the ratio of the corner curve at target
to its value at typical, clamped to 0.4–2.5. Fewer than five simulable
laps use exponent 3. An omitted target leaves the typical heat unchanged.

`just tire-pace-check` compares faster laps with median laps within a
session. Across 37 sessions this transform had absolute log bias ≤0.005,
while exponent 4 absorbed day effects and overpredicted by 4%. Simulated
entries use the solver's own knots instead (§2.12 D1).

### 2.11 One compound per run

Use one tire choice on all four corners. Curated labels in
[tire_compounds.yaml](../data/tire_dataset/tire_compounds.yaml) take
precedence over notes. Resolve wheel sets there. Written labels beat
`condition_seeds`. Match seeds by **raw car** (#393). Each FJ car has
its own DRY/WET mapping. Mixed sessions remain unseeded.

`compound_infer.py` fits
`K_effective = K_base[car, corner, condition] × m[car, compound]`.
Normalize multipliers to lap-weighted geometric mean 1. Pin labels and
seeds. EM assigns remaining session/axle units from thermal residuals,
tempers them to four effective observations, downweights poor fits and
alternates least squares for the base and multipliers. If all compounds
have three labeled sessions each, use a Gaussian prior on initial
pressure with SD ≥0.12 bar. It distinguishes A050 more readily than
A052 from RE-71RS. Audit inferred assignments before promoting them.

Keep `predict._lookup_compound_k`, both ports and `validate._fold_constants`
in agreement. Use the compound K for the requested condition first.
In the wet, next use a fitted wet car bucket (exclude priors) times
the compound multiplier or 1 if missing (`car_k_x_multiplier`). Then
try dry compound K and finally car K. Reversing the middle steps gave
the A050 front 12.4 instead of 7.1 in the wet. §3 distinguishes labels
available at scoring time.

### 2.12 Lap simulation (#202–#208)

The Python solver produces pace tables offline. Calculators read the
resulting entries (§2.7). Run gates with `just tire-lapsim <command>`.
Keep reports and caches in `workspace/lapsim/`. See [committed tracks,
cars and exports](../data/lapsim/README.md), [survey data](../data/lapsim/survey/README.md)
and [driver decisions](lapsim_driver_model.md). This section records
how to interpret the gates. Figures for B–F below describe the cited
experiments, mostly November 2026, before strict folds and the final
weather, cleaning and IMU changes.

#### Known errors in the point-mass simulation (#790)

Run the gate commands with `just tire-lapsim`. Run `check-track-holdout`
before `check-car-holdout` to build the comparison lines from other
cars. The [survey credits](../data/lapsim/README.md#attribution-simulated-laps)
apply to the simulated laps.

| Check | Quantity and unit | Result | Reproduce |
|---|---|---:|---|
| Grid | Largest relative change in time at fixed use / heat on any tire at fixed time | 0.0330% / 0.2012% | `uv run pytest -q -s tests/tire_model/lapsim/test_grid.py` |
| Held-out circuit | Heat per tire at the logged time, mean absolute log ratio × 100 (FL / FR / RL / RR) | 1.85 / 1.35 / 1.39 / 1.26 | `check-car-holdout`, E2 arm B |
| Held-out day | Heat per tire at the logged time, mean absolute log ratio × 100 (FL / FR / RL / RR) | 1.85 / 1.32 / 1.34 / 1.24 | `check-car-holdout`, E1 |
| Blind day-best laps | Lap time across groups / heat per tire on held-out dates and circuits, absolute log ratio × 100 | 0.991 / 3.42 and 4.01 | `check-blind --workers 12` |

The grid test compares 72 cases over Fuji GP, Tsukuba 2000 and
Sodegaura. It splits every step into eight and reduces power-table
spacing from 0.25 to 0.015625 m/s. The limits are 0.05% for time and
0.25% for heat. Grid differences measure numerical sensitivity.

For E1 and E2 use `compare-pressure-holdouts --lap` after
`check-car-holdout`. Read the MAE of each `heat_log_ratio` tire row
for `kind=day` or `kind=layout` and multiply by 100. The comparison
uses the tire frame and the shares in `9963120dc7c9`. The car fit
excludes the target day or circuit. The line can contain the target
car's laps and the solver gets the day's setup, air and lap time.
One day-fold lap and three circuit-fold laps had no solution. The
scorecard lists their 20 missing speed and heat values. After Gate E's
observation filters, 1,162 day-fold laps and 1,186 circuit-fold laps
had heat scores on all four tires.

The blind row uses the median group time error and the mean over paired
tire readings. See the blind day-best table below for inputs and coverage.

#### Straight-line speed on unseen dates (#812)

Run `just tire-lapsim check-replay` to replace the tables below. For each
`hash_fold(date, k=10, seed=0)`, rebuild the lines and cars without that
fold. Use the session air and surveyed grade. The KK-SII’s inferred gears
identify the closest gear set in the training fit. Use the engine curve
through those gears, with no shift loss. Estimate closed-throttle loss
from all eligible training coasts per car and engine. Fit brake gain per
engine and logger profile, separating the KK-F’s early pressure readings
from the SW4. KK-F includes the KK-F-V2 engine.

Start with measured speed. Stay below 0.15 g lateral through the scoring
point. The pull guess continues the previous half-second’s acceleration,
the coast guess uses drag and grade, and the brake guess uses the median
of the car’s per-stop median decelerations while braking in a straight
line on training dates. Compare one-gear upshifts at the end of a run
from one second before leaving the old gear to one second after entering
the next, full throttle at both ends. The guess keeps full power throughout.

Speed errors are in m/s. MAE averages absolute errors across windows and
bias averages predicted minus measured speed. A win needs the mean of
the daily paired MAE improvements to exceed twice its standard error.
Give no verdict below three dates or 20 windows, or for the KK-F’s
upshifts without a lift. The measured opening near full throttle can
differ slightly from 100%, so both errors are shown. The second table
pools circuits for 2 s pulls at 90% and 110% power and 0.5 s stops at
80% and 120% brake gain.
The last table counts windows unsupported at a scoring point or lacking
a training fit. See the [survey credits](../data/lapsim/README.md).

The replay beat the guess in **33 of 37 rated rows**. On KK-SII
upshifts at Tsukuba the guess was closer (0.340 versus 0.533 m/s).
Of the 13 KK-SII dates there, 12 scored. On 2026-04-17 one session
failed the receiver check and the other three lacked usable throttle,
leaving 23 straight braking windows unsupported. A brake gain 20%
higher than fitted reduced the half-second error for the Inferno 86
and KK-F. All six power changes increased the two-second pull error.

<!-- replay -->

| car | circuit | kind | s | windows | dates | MAE | bias | guess | verdict |
|---|---|---|---|---|---|---|---|---|---|
| Inferno 86 | fuji_gp | braking | 0.5 | 598 | 11 | 0.329 | 0.195 | 1.172 | beats |
| Inferno 86 | fuji_gp | braking | 2 | 97 | 10 | 1.118 | 0.239 | 4.325 | beats |
| Inferno 86 | fuji_gp | coast | 0.5 | 136 | 11 | 0.114 | -0.057 | 0.274 | beats |
| Inferno 86 | fuji_gp | coast | 2 | 25 | 9 | 0.331 | -0.191 | 1.122 | beats |
| Inferno 86 | fuji_gp | pull | 0.5 | 815 | 11 | 0.057 | 0.001 | 0.067 | beats |
| Inferno 86 | fuji_gp | pull | 2 | 678 | 11 | 0.155 | -0.014 | 0.207 | beats |
| Inferno 86 | fuji_gp | shift | end | 496 | 11 | 0.398 | -0.361 | 0.651 | beats |
| Inferno 86 | sodegaura | braking | 0.5 | 1243 | 20 | 0.414 | 0.253 | 1.054 | beats |
| Inferno 86 | sodegaura | braking | 2 | 38 | 14 | 0.591 | -0.178 | 6.420 | beats |
| Inferno 86 | sodegaura | coast | 0.5 | 453 | 20 | 0.098 | 0.017 | 0.347 | beats |
| Inferno 86 | sodegaura | coast | 2 | 115 | 20 | 0.316 | 0.096 | 1.401 | beats |
| Inferno 86 | sodegaura | pull | 0.5 | 2064 | 20 | 0.064 | -0.000 | 0.088 | beats |
| Inferno 86 | sodegaura | pull | 2 | 1221 | 20 | 0.150 | -0.047 | 0.290 | beats |
| Inferno 86 | sodegaura | shift | end | 751 | 20 | 0.417 | -0.401 | 0.705 | beats |
| Inferno 86 | tsukuba_2000 | braking | 0.5 | 386 | 7 | 0.376 | 0.218 | 0.897 | beats |
| Inferno 86 | tsukuba_2000 | braking | 2 | 19 | 5 | 0.758 | 0.376 | 4.825 | — |
| Inferno 86 | tsukuba_2000 | coast | 0.5 | 140 | 7 | 0.103 | 0.029 | 0.358 | beats |
| Inferno 86 | tsukuba_2000 | coast | 2 | 20 | 6 | 0.274 | 0.067 | 1.361 | beats |
| Inferno 86 | tsukuba_2000 | pull | 0.5 | 727 | 7 | 0.071 | 0.015 | 0.103 | beats |
| Inferno 86 | tsukuba_2000 | pull | 2 | 488 | 7 | 0.143 | 0.037 | 0.277 | beats |
| Inferno 86 | tsukuba_2000 | shift | end | 296 | 7 | 0.335 | -0.311 | 0.835 | beats |
| KK-F | fuji_gp | braking | 0.5 | 432 | 5 | 1.206 | 1.170 | 1.590 | beats |
| KK-F | fuji_gp | braking | 2 | 232 | 5 | 1.275 | 0.544 | 5.169 | beats |
| KK-F | fuji_gp | coast | 0.5 | 25 | 5 | 0.146 | 0.011 | 0.524 | beats |
| KK-F | fuji_gp | coast | 2 | 3 | 3 | 0.488 | -0.225 | 1.874 | — |
| KK-F | fuji_gp | pull | 0.5 | 748 | 5 | 0.084 | 0.006 | 0.102 | does not beat |
| KK-F | fuji_gp | pull | 2 | 541 | 5 | 0.241 | 0.026 | 0.436 | beats |
| KK-F | fuji_gp | shift | end | 529 | 5 | 0.245 | 0.083 | 0.245 | no lift |
| KK-F | tsukuba_2000 | braking | 0.5 | 218 | 12 | 1.174 | 1.133 | 1.247 | does not beat |
| KK-F | tsukuba_2000 | braking | 2 | 29 | 7 | 1.216 | 1.122 | 5.236 | beats |
| KK-F | tsukuba_2000 | coast | 0.5 | 23 | 6 | 0.181 | -0.091 | 0.414 | beats |
| KK-F | tsukuba_2000 | coast | 2 | 4 | 3 | 0.913 | -0.752 | 1.285 | — |
| KK-F | tsukuba_2000 | pull | 0.5 | 1366 | 12 | 0.071 | -0.045 | 0.098 | beats |
| KK-F | tsukuba_2000 | pull | 2 | 629 | 12 | 0.182 | -0.103 | 0.495 | beats |
| KK-F | tsukuba_2000 | shift | end | 782 | 12 | 0.163 | -0.053 | 0.162 | no lift |
| KK-SII | fuji_gp | braking | 0.5 | 185 | 2 | 0.281 | -0.002 | 1.256 | — |
| KK-SII | fuji_gp | braking | 2 | 45 | 2 | 1.379 | 0.611 | 4.216 | — |
| KK-SII | fuji_gp | coast | 0.5 | 13 | 2 | 0.179 | 0.127 | 0.422 | — |
| KK-SII | fuji_gp | coast | 2 | 1 | 1 | 0.660 | -0.660 | 0.244 | — |
| KK-SII | fuji_gp | pull | 0.5 | 342 | 2 | 0.097 | 0.054 | 0.109 | — |
| KK-SII | fuji_gp | pull | 2 | 264 | 2 | 0.276 | 0.215 | 0.585 | — |
| KK-SII | fuji_gp | shift | end | 193 | 2 | 0.203 | 0.124 | 0.738 | — |
| KK-SII | tsukuba_2000 | braking | 0.5 | 272 | 12 | 0.248 | -0.006 | 1.278 | beats |
| KK-SII | tsukuba_2000 | braking | 2 | 24 | 7 | 0.764 | 0.509 | 5.650 | beats |
| KK-SII | tsukuba_2000 | coast | 0.5 | 127 | 12 | 0.187 | 0.041 | 0.373 | beats |
| KK-SII | tsukuba_2000 | coast | 2 | 27 | 8 | 0.713 | -0.306 | 0.967 | does not beat |
| KK-SII | tsukuba_2000 | pull | 0.5 | 1131 | 12 | 0.116 | -0.036 | 0.155 | beats |
| KK-SII | tsukuba_2000 | pull | 2 | 352 | 12 | 0.335 | -0.093 | 0.861 | beats |
| KK-SII | tsukuba_2000 | shift | end | 670 | 12 | 0.533 | -0.413 | 0.340 | does not beat |

| car | kind | mae | low | high | low worse | high worse |
|---|---|---|---|---|---|---|
| Inferno 86 | braking | 0.385 | 0.650 | 0.317 | yes | no |
| Inferno 86 | pull | 0.150 | 0.417 | 0.374 | yes | yes |
| KK-F | braking | 1.195 | 1.693 | 0.860 | yes | no |
| KK-F | pull | 0.210 | 0.586 | 0.495 | yes | yes |
| KK-SII | braking | 0.262 | 0.502 | 0.433 | yes | yes |
| KK-SII | pull | 0.310 | 0.590 | 0.552 | yes | yes |

| car | kind | unsupported | no fit |
|---|---|---|---|
| Inferno 86 | braking | 565 | 0 |
| Inferno 86 | coast | 52 | 0 |
| Inferno 86 | pull | 1 | 0 |
| Inferno 86 | shift | 7 | 0 |
| KK-F | braking | 73 | 0 |
| KK-F | coast | 85 | 0 |
| KK-F | pull | 10 | 0 |
| KK-F | shift | 12 | 0 |
| KK-SII | braking | 295 | 0 |
| KK-SII | coast | 85 | 0 |
| KK-SII | pull | 0 | 0 |
| KK-SII | shift | 2 | 0 |

<!-- replay -->

#### Steering on unseen dates (#792)

Use the [M4 measurement procedure](lapsim_m4/measurement.md) for steering
replay. Run `just tire-lapsim check-turns --classes measured` for the
measured classes. This command scores held-out dates. Use the
[development results](lapsim_m4/README.md) for experiments on the 27 development dates.

Integrate squared yaw-rate error and squared measured yaw rate over
each maneuver's timestamps using the trapezoidal rule. Sum the integrals
within each reported group, keeping the same windows for both predictors.
Yaw RMSE in °/s is the square root of the total error integral divided by
total elapsed seconds. For the percentage, divide the error integral by
the measured integral instead, take the square root and multiply by 100.
Hold out entire dates when fitting. The four-class comparison to the
formula uses duration-weighted yaw RMSE.

##### Recorded experiment on 38 dates (#1140)

The tables below use the original experiment's mean daily RMSE.
Reproduce them at [the experiment commit](https://github.com/m3rlin45/motorsports_data_notebook/tree/98265ea6942175bf5c6d344059ebb45b69780dfa).

**Failed the Inferno 86 accuracy check in all four turn types.**
The widest miss was near the limit, 9.494°/s against 3.192°/s.
The three best starts differed by more than 1% in training RMSE in
all nine populated Inferno folds and one of eight KK-SII folds (fold 1). A 10% reduction in front grip improved both cars'
held-out errors. The fits are unstable. Track the required follow-up
before completing M5 in [#1137](https://github.com/m3rlin45/motorsports_data_notebook/issues/1137).

Run from the repository root with the tire-model and tire-etl extras installed.

```sh
uv run python -m motorsports_data_notebook.tire_model.lapsim.turns data/tire_dataset workspace/lapsim/reports/calibration.csv
just tire-lapsim maneuver-windows
just tire-lapsim check-turns --workers 10
```

The calibration report lists each session, including exclusions. Steering
zero is the session median above 12 m/s and below 0.05 g in magnitude.
Use steering only when its correlation with signed GPS turning rate
exceeds 0.85. Read the raw gyro even when the normal reader would
substitute GPS. Align it to GPS before measuring its scale. The yaw
sensor checks the shape and size of the response, with timing referenced
to GPS. The Inferno 86 has two gyro installations, split at June 2025,
and three steering setups, split again on 6 April 2026.

The calibration file covers 272 sessions. Of 86 Inferno 86 recordings
using GPS fallback, five had unsupported layouts, two lacked geometry,
one lacked a straight and one failed the steering check. Of the remaining
77, 76 passed the gyro check, with corrected slopes between 0.99 and 1.02.
The full-data yaw multipliers were 0.975 before June 2025 and 1.140
afterwards. These descriptive calibrations are recomputed within each
training split for scoring.

For balance, take the median excess steering per g over each turn's
steady samples (0.7–1.1 g, steering changing by less than 20°/s, at least
five samples). Report the mean and standard error across turns. This
excludes entry and exit. Flag a change from the previous session only
when it exceeds the median within-day standard deviation (2.23°/g for
the Inferno 86, 1.50°/g for KK-SII). The Inferno 86 median rose from
6.23 to 15.29°/g between the last two periods.

A turn starts above 10° of steering in either direction and 12 m/s.
Join gaps shorter than one second, require at least one second and
never bridge rejected samples or speeds below 8 m/s. Passing 30° both
ways makes a direction change. Otherwise classify by the 95th percentile
of absolute GPS lateral g divided by the fixed C9 limit. Gentle is below
50%, near limit starts at 80% and medium is between them.

For each `hash_fold(date, k=10, seed=0)`, hold out all cars on its dates.
Refit the gyro scale and alignment, steering formula, two-wheel model and
M3 controls on the other folds. Only the steering zero comes from the
scored session's straights. Compare with the steering law
`scale × curvature + extra × μ × atanh(lateral g / μ)` with one response
lag. Start both predictions at the measured yaw rate. The two-wheel
model starts with zero sideways speed and reports displacement and
heading relative to that pose. There is no measured sideslip check.

| Assumption | Inferno 86 | KK-SII |
|---|---:|---:|
| Wheelbase (m) | 2.57 | 2.20 |
| Static front share | 0.53 | 0.45 |
| CG height / wheelbase | 0.18 | 0.14 |
| Front brake share | 0.65 | 0.58 |

Use point masses at the axles for yaw inertia. Move load with longitudinal
acceleration. Each axle's stiffness is proportional to load and its
longitudinal force leaves the remaining grip for cornering. Rotate the
front force into the body frame, replacing M3's fitted corner drag.
Integrate in two stages at 5 ms. With recorded speed, estimate tire
demand from speed change and grade. With pedals, use M3's engine and
brake inputs and stop below 8 m/s. Both use the surveyed bank and grade
([survey credits](../data/lapsim/README.md)).

Fit steering ratio, delay and rear tire coefficients per car, front
grip and stiffness per setup. The stiffnesses can trade off and should
not be interpreted as separate measurements. Use a deterministic sample
of up to 96 training turns, divided equally among setup periods, and
eight starting points per fold. See `workspace/lapsim/turn_fits.csv` for
the coefficients and the three lowest training errors.

The experiment averaged daily root mean square errors over dates.
Use one error per turn for final heading, integrating the
yaw error over the turn. Compare lateral g to the accelerometer with
both series smoothed over 0.5 s. Braking means any brake-on sample.
The pedal row pairs the two yaw estimates only on turns that support
a complete M3 replay. As in M3, KK-SII gears are reconstructed from
speed and rpm. Its pedal score is conditional on those reconstructed
inputs. KK-F, including KK-F-V2, has no steering calibration to degrees
and a drifting zero, so it is unscored.

The Inferno 86 passes a turn type when its yaw RMSE on recorded speed
is at most 0.25°/s above the formula. All KK-SII results are descriptive.
The calibrated sample includes 12 Tsukuba dates with usable steering
and gyro signals. None from 21 September 2026 onwards qualified.

| Car | Recorded speed | Turns | Dates | Yaw (°/s) | Formula (°/s) | Result |
|---|---|---:|---:|---:|---:|---|
| Inferno 86 | direction change | 1309 | 37 | 11.471 | 6.427 | failed |
| Inferno 86 | gentle | 1150 | 38 | 2.782 | 1.141 | failed |
| Inferno 86 | medium | 3439 | 38 | 3.566 | 2.036 | failed |
| Inferno 86 | near limit | 5328 | 37 | 9.494 | 3.192 | failed |
| Inferno 86 | Fuji GP | 1884 | 11 | 6.483 | 3.790 | — |
| Inferno 86 | Sodegaura | 7645 | 20 | 11.474 | 4.067 | — |
| Inferno 86 | Tsukuba 2000 | 1697 | 7 | 6.352 | 3.871 | — |
| Inferno 86 | braking | 8301 | 38 | 9.588 | 4.154 | — |
| KK-SII | direction change | 67 | 11 | 14.119 | 15.243 | — |
| KK-SII | gentle | 51 | 8 | 2.665 | 3.480 | — |
| KK-SII | medium | 176 | 12 | 4.321 | 5.068 | — |
| KK-SII | near limit | 962 | 12 | 5.743 | 7.133 | — |
| KK-SII | Tsukuba 2000 | 1256 | 12 | 6.575 | 7.699 | — |
| KK-SII | braking | 818 | 12 | 7.170 | 8.511 | — |

| Car | Measure | Turns | Dates | RMSE | On recorded speed |
|---|---|---:|---:|---:|---:|
| Inferno 86 | Lateral acceleration (g) | 11192 | 38 | 0.244 | — |
| Inferno 86 | Final heading (°) | 11226 | 38 | 41.475 | — |
| Inferno 86 | Pedal replay yaw (°/s) | 6664 | 38 | 4.839 | 5.356 |
| Inferno 86 | Pedal replay speed (m/s) | 6664 | 38 | 1.485 | — |
| KK-SII | Lateral acceleration (g) | 1138 | 10 | 0.229 | — |
| KK-SII | Final heading (°) | 1256 | 12 | 19.709 | — |
| KK-SII | Pedal replay yaw (°/s) | 332 | 11 | 4.381 | 4.426 |
| KK-SII | Pedal replay speed (m/s) | 332 | 11 | 1.887 | — |

On the paired sample the pedal replay reduced yaw RMSE by 0.517°/s
for the Inferno 86 and 0.045°/s for KK-SII. The paired sample omits
4,562 and 924 turns respectively. It cannot establish that predicted
speed improves yaw across the full sample.

Change one fitted parameter at a time on the same turns, without
refitting. All entries below are mean daily yaw RMSE in °/s.

| car | turns | dates | fitted | Ratio −10% | Ratio +10% | Front grip −10% | Front grip +10% |
|---|---|---|---|---|---|---|---|
| Inferno 86 | 11226 | 38 | 9.086 | 9.948 (worse) | 8.662 (better) | 6.174 (better) | 26.783 (worse) |
| KK-SII | 1256 | 12 | 6.575 | 6.871 (worse) | 6.489 (better) | 6.327 (better) | 8.300 (worse) |

#### Heat on the lap and stint clocks (#851)

Both paths average each tire's heat rate with the duration of each
one-second bin. Simulated bins start with the lap. Logged bins start
with the stint and advance only while moving. A second that crosses
a lap boundary belongs to the earlier lap. Only the stint's last bin
can be short. Logged laps still train the fit.

Against `9963120dc7c9`, both strict pressure runs kept all 5,927 standing
rows from 131 sessions on 48 dates. Each fold refitted the pressure and
car models. Run `check-pressure-holdout` and then
`check-pressure-holdout --by-date` using the
[paired comparison](calculator_evaluation.md#standing-holdout).
The full date split kept all 6,957 rows and moved from 38.4433 to
38.4471 mbar.

| Hot-pressure MAE (mbar) | Rows | Standing before | After | By date before | After |
|---|---:|---:|---:|---:|---:|
| All | 5,927 | 35.7641 | 35.7566 | 37.1060 | 37.1040 |
| FJ, Fuji | 117 | 31.9850 | 32.0059 | 32.2721 | 32.3125 |
| FJ, Suzuka | 324 | 34.3861 | 34.3417 | 33.4460 | 33.4200 |
| FJ, Tsukuba 2000 | 2,882 | 28.5610 | 28.5461 | 28.9231 | 28.9084 |
| Inferno 86, Fuji | 740 | 45.0336 | 45.0771 | 49.1046 | 49.1707 |
| Inferno 86, Sodegaura | 1,536 | 43.1080 | 43.0927 | 42.5993 | 42.5872 |
| Inferno 86, Tsukuba 2000 | 328 | 46.4604 | 46.4646 | 61.5501 | 61.5622 |

Every group stayed within the +0.5 mbar limit. Weighting sessions
equally gave −0.0043 mbar standing (SE 0.0048 by session and 0.0055
by date, closer to TPMS on 62 sessions) and −0.0004 mbar by date
(SE 0.0050 and 0.0062, closer on 58). These differences do not
establish an accuracy gain.

#### Rotated IMU mounts (#247, 2026-12-20)

If original and exchanged checks fail, try a rotation for a twisted
axis or a slope failure with absolute cross-correlation ≥0.45. Estimate
θ on centered pairs of smoothed moving samples against GPS. On read
apply (c·lat − s·long, s·lat + c·long) to original values, retaining
offsets for validation, c = cos θ, s = sin θ. Reject beyond ±60° and
require both axes to pass. Inspect `kin_imu_rot_deg` and `kin_imu_rot_*`.

Extractor 0.24.0 recovered ten EK9 sessions (21.74–22.37°) and four
Inferno sessions (11.40–12.45°). All 1,543 windows used the IMU.
Reference and fallback share GPS, so agreement gives no independent
accuracy estimate. The rebuild preserved 195 original and 54 exchanged
verdicts and 19 KK-F logger fallbacks. The mirror decode changed GPS
low bits and some NaNs (#747). Retain committed native samples with
the new metadata and recomputed lap dynamics. See [rebuild][rotate]
and §4 for the effects.

#### B1. Geometry on one clock — `check-geometry`

`geometry.py` integrates `gps_yaw_rate_dps` on actual time steps,
splitting at non-finite rates, nonpositive steps or gaps over 0.12 s.
Set absolute heading from position chords. Regress course minus chord
heading on yaw rate to estimate velocity lag (slope −τ). Sample course,
speed and GPS lateral at t + τ on the position clock. Use WGS84 local
radii and the layout's finish gate as origin. Keep `lap_num`. Crossings
locate s = 0.

Flag position/Doppler disagreement >1.5 g over 0.5 s. A build lap must
be clean and unflagged with heading scatter ≤0.5°, session best within
1.05 × the car's third-fastest session best at that layout and lap time
within 1.02 × session best. Determine session best before the lap pace
test. The owner excluded a weather veto on this basis. Inspect both
verdicts in `clean_lap_index`.

| Check | Threshold | Measured | |
|---|---|---|---|
| Doppler course closes | closure ≤ 0.002 turns on ≥ 99 % of build laps | 100 %; P10–P90 ±0.0002; one clean lap outside (0.0023, not a build lap) | pass |
| Lag removed | scatter ≤ 0.5° after the shift | 0.18–0.33° median per logger (as logged 0.65–1.8°), 0.50° on logger 6520348's KK-F sessions (2.8°); 5 of 282 sessions over, left out | reported |
| Path length = ∫V dt | within 0.3 % on every build lap | 96.7 % of laps; median +0.06 %, range −0.27 to +0.44 % | **fail**, cause below |
| Lap length = session row | within 0.5 % | 284 of 284 sessions | pass |
| Lap length spread | P90 − P10 ≤ 1 % per layout | 0.45–0.97 % | pass |
| Layout is the declared one | median within 2 % of the official length | Fuji −1.11 %, Motegi −0.99 %, Sodegaura −1.95 %, Suzuka −0.77 %, Tsukuba +1.75 % | pass |
| No unflagged clean lap over 3 g | position and Doppler | 0 laps | pass |
| Flagged laps | ≤ 2 % overall, cells over 5 % explained | 11 of 2,750 (0.40 %) | pass |
| Laps map to crossing intervals | every full lap, or a cause | 32 without one: 30 hold a stop or the start of the recording, 1 fragment, 1 session that never crosses the gate twice | pass |
| Gyro scale | P10–P90 ≤ 1 % per car and logger | 0.28–0.87 % | pass |

The historical path-length failure concentrated at Motegi. Position
wanders through the underpasses near 1,750–2,000 and 4,000–4,250 m.
Use integrated speed there and check curvature against inertial data.

#### B2. Track profile — `check-driven-line`

`track.py` projects within 80 m of the expected position along the
line to avoid jumping branches at Suzuka. Start with an open fastest
lap, join on the median line, then re-reference closed. Difference the
median Doppler course over 10 m for κ and integrate heading for the line.
Where the 20 m mean of V²(κ − κ_inertial) exceeds 0.25 g in magnitude,
use the inertial profile scaled to preserve Doppler turning. Check
each car against its own inertial profile where 30 IMU laps exist.

| Check | Threshold | Measured | |
|---|---|---|---|
| Profile closes | ∮κ ds within 0.002 turns of n; line within 5 m | closure ≤ 0.0001 turns; line gap 1.0–2.5 m; n = +1, Suzuka 0 | pass |
| Re-referencing converged | one more moves V²κ ≤ 0.01 g rms | 0.0003–0.0013 g | pass |
| Against the inertial profile | rms ≤ 0.06 g; no 20 m over 0.25 g | per layout 0.027 (Sodegaura), 0.039, 0.042, 0.050, 0.055 g (Motegi); per car 0.027–0.059 g on 7 cells | pass |
| Apexes not flattened | loss to the window: mean ≤ 0.03, any corner ≤ 0.06 | mean 0.006–0.008, worst corner 0.029 | pass |
| Apex κ against the accelerometer | mean log ratio within ± 0.05 | −0.002 to −0.011; Motegi −0.025 | pass |
| Against the operators' drawings | left/right order exact; turning between long straights within 5°; no apex under 0.95 × the inside edge | order matches at 4 of 4; turning within 3.3° (Sodegaura); tightest apex 0.98 × | pass |
| Peak retention | reported | profile apex over the laps' own: median 0.93–0.96 per layout, lowest corner 0.88 | |
| Share of lateral heat under 0.004 /m | reported | Tsukuba 0.093, Sodegaura 0.105, Motegi 0.109, Fuji 0.139, Suzuka 0.229; day-split floor 0.0004–0.010 | |
| Right against left at the laps' own speed | reported against 0.02 | 15 of 16 car × layout rows within 0.013; KK-F-V2 at Tsukuba 0.026 (23 laps, one day) | |

#### B2a. Wet line

The road is shared but drivers may choose a different wet line.
Require a wet label and session best >1.05 to ≤1.30 × dry reference.
Apply B1's 1.05 and 1.02 pace tests within that population. Keep bases
disjoint. At least 30 wet laps over three days support a separate
`<layout>__wet.json`. Only Tsukuba qualified in the first experiment.
See D2 for whether to use it.

#### B2b. Road surface — `circuit.py`

Bank, grade, vertical curvature and the track limits come from the
surveyed circuit, one [`<layout_id>.npz`][survey] per layout. A fix or a
line is placed on it once, as `s` along the reference line and `d` to
its left, and everything is looked up by those two. Logged laps, the car
fit and the solver use the same lookup and the same formulas. The
driven line (B2) keeps its own curvature, from logged laps. A layout with
no survey is flat. A car more than 15 m from the reference line is taken
in the ground frame. Carry [the attribution](../data/lapsim/README.md)
through derived outputs.

The owner enabled bank wherever available. With b the lean into the
turn, θ grade angle, κ_v vertical curvature and μ effective grip,

    lateral held = V² |κ| cos b − g sin b
    normal load per mass = g cos θ cos b + V² (κ_v + |κ| sin b)
    V² (|κ| cos b − μ (κ_v + |κ| sin b)) = g (μ cos θ cos b + sin b)

For signed heat use V²κ cos b/g − sin b with left-high b. Keep
`Steps.lat_g` in ground coordinates and `lat_tyre_g` in the road plane.
Compare with flat via `Drive.bank = False`. The cross-slope transferred
between classes more reliably than per-corner speed corrections (C5).

#### B2c. Fuji GP — `survey-fuji`

The [Fuji survey history][fuji] covers prefectural LiDAR, painted-line
edges, pit joins, levelled strips and the photo registration. The
surface residual was 3.8 mm RMS before the strip refit. Keep the
inner side of the paint as the edge. Distinguish the surveyed pavement
from B2's line through logged laps. See the [survey guide][survey] for
source licenses, exceptions, reproduction commands and map exports.

#### B2d. Okayama — `survey-okayama`

[Okayama][okayama] combines an open orthophoto with public elevation
data. Follow [survey exceptions and attribution][survey], including
accepted misses and local pit geometry. The photo audit confirms the
original inner asphalt edges and refines all 22 visible kerb
footprints. A shared exit section resolves the pit-edge overlap,
and the blend line extends under the bridge to its transverse
stripe. The survey's geometry is checked by the source and map gates.
Survey coverage alone cannot supply the laps needed for a pressure entry.

#### B3. Shared track — `check-track-holdout`

Drive both profiles with the held-out group's median speed and fitted
shares. Compare the largest absolute log ratio of mean heat over four
tires to within-day, between-day and early/late splits. Require three
held-out days and 30 donor laps on three days. Both eligible layouts
passed the 0.02 shared-track threshold. None exceeded the 0.05 stop
threshold. Fuji class differences (0.006–0.007) matched day variation.
Tsukuba KK-F versus KK-SII reached 0.017 against 0.008 between days.
Carry this bias into E. No verdict at Suzuka, Sodegaura or Motegi.
See [geometry and bank tests][tracks] and [transfer tests][b3].

#### C0. Session frame — `check-frame`

`frame.ground_series` takes central 0.5 s differences V Δψ/Δt and
ΔV/Δt. Align and smooth the accelerometer before fitting each session's
lateral slope and offset and longitudinal zero. Keep longitudinal slope
as a diagnostic. GPS-only laps have no IMU record. Use `heat.bin_1s`
and `heat.lap_heat` on one-second means of speed and positive parts
for both signs of each axis. See #376 below for production.

#### C1. Sample tables — `check-envelope-samples`

`samples.py` uses B's dry and wet populations. Normalize throttle by
moving P1 to P99, with the top 5% full. Brakes engage above 5% of the
session P99.5. Hold change-logged channels for at most 2.5 s.

- Require full throttle from −0.8 to +0.25 s and no logged shift within
  0.3 s. Use dV/dt + g·grade. Below 0.15 g lateral is straight. Retain
  faster cornering samples to measure drag. Coasting needs 0.3 s closed
  and brakes off on a straight.
- Combine brake releases under 0.2 s and drop applications under 0.3 s.
  Without pressure use dV/dt < −0.3 g. Store grade-adjusted median and
  P95 deceleration, speed and lateral at peak. C2 removes drag.
- Store apex speed, track V²κ, independent Doppler and IMU peaks and
  road-frame readings. Mark grip-limited corners where P90 of peaks is
  within 15% of the car's highest corner at the layout.

`maneuvers.maneuver_windows` applies the same rules to every lap of
every session, out-laps and slow laps included, and returns one table of
coast, pull, shift, braking and turn windows. `just tire-lapsim
maneuver-windows` builds it into `workspace/lapsim/cache/` and counts
it by maneuver, turn type, layout and car. Join `lap_num` to the lap index for a
narrower population.

- A window lasts at least 0.3 s and holds no gap, rejected fix or missing
  reading of a channel it is found in. `reason` is null when it is
  eligible. `window_id` is the session, the kind and the first fix's time.
- A pull stays in one gear where the gear is logged. A coast that the
  tires push along by over 0.05 g is excluded as `driven`: idle creep or
  a failed throttle channel. A shift runs from 0.3 s before the old gear
  ends to 0.3 s after the new one starts. Readings of 0 or 100 in between
  belong to the shift. For KK-SII, `source=inferred` marks a shift from
  the last fix in one gear to the first in another, at most 1.5 s apart.
  Each gear must hold for 0.3 s within 3% of its speed per thousand rpm,
  using the day's ratios completed from days running the same gear set
  as in C2. Only these stable gears can supply KK-SII pulls.
- `source` is the channel read. Braking from `speed_ms` is by
  deceleration alone. Grade is zero on a layout without a survey.

#### C2. Chassis and powertrain — `check-car-fit`

The owner distinguishes chassis, engine and driver setup. Chassis
parameters include drag, cornering cost, braking, lateral limit and wet
scale. Keep engine curves, gearing and shift losses per powertrain.
KK-F-V2 shares the KK-F chassis. The Inferno 86 engine boundary is
2026-06-01 between logged visits. Final drive changed 4.3 → 4.1.
The October 2025 shift-light change affected the driver's shift point.
Published class masses include driver (495 kg KK-SII and 525 kg KK-F).
Inferno's 1,350 kg is a drag-prior placeholder.

- Standardize power to dry 99 kPa, 25 °C and 1.157 kg/m³ with SAE
  J1349. Return session air for simulation, scaling drag by density.
- Within day, powertrain and 250 rpm bin, regress a·V against V³ across
  gears. Slope is −c. This avoids attributing high-rpm power loss to
  drag. Without rpm use straight-bin fit. Bound by ±30% of published
  drag where available. Read `k_corner_drag` as median straight-minus-
  observed acceleration divided by lateral² above 0.5 g at full throttle.
- Store wheel power per mass against rpm, speed per 1,000 rpm and
  specific power for cars lacking rpm or gear. Scale the base curve for
  sparse replacement engines. Day levels compare power at equal rpm.
- Use median P99 full-throttle rpm in gears shifted out of for the day's
  shift point. Infer absent gears by clustering speed/rpm within 3%.
  Complete partial gear sets from compatible days. KK-SII's first
  Tsukuba day used Suzuka gears. Inferred gears inform setup and drag.
  `INFERRED_GEARS_DRIVE` stays off. Driving the inferred curve worsened
  the KK-SII trace in 19 of 22 folds, so it uses `p_specific`.

[Original fit and recovery][cars] set μ_y by a median pace convention.
C9 replaced that convention with a measured limit. Keep the driver's
use separate when comparing historical fits.

#### C3. Held-out days and layouts — `check-car-holdout`

Refit car tables leaving one day or one layout out. Drive each held-out
lap at its own time with that day's setup and air. This diagnostic can
use setup from that day's logs. §3.2a is stricter. S1 is RMS speed
error over the lap, S2 signed top-speed error averaged over straights,
S3 signed minimum-speed error at apexes. Controls include power ×0.85
and another car. The original S1 ≤ day variation + 0.4 m/s and absolute
S2/S3 ≤1 m/s remain diagnostics. C6 defines the owner's score.

#### C4. Braking shape and shift time

The owner enabled `BRAKE_SHAPE_DEFAULT` and `SHIFT_LOSS_DEFAULT` even
though gains varied across cars. For lateral fraction x, use

    fraction of μ_b = (1 − e)(1 − x) + e √(1 − x²).

Use P90 of straight braking peaks (x <0.2) after grade and drag.
Estimate e from the P90 braking level in lateral bands relative to
the diamond and ellipse. Original e was 0.69 / 0.52 / 0.63 for Inferno
86 / KK-SII / KK-F. See C7 for actual braking use.

`shift_s` measures missing acceleration across upshifts net of a
within-gear control. Apply P·shift_s lost work as 25% less power over
a speed band sized on flat road. This keeps lap time continuous in u.
Grade can distort the loss. Direct coasting matched Inferno speed errors
within 0.01 m/s. Keep brake onset off. It trimmed the peak while leaving
the curve displaced. See [C3 and C4 tests][brakes].

#### C5. Seven-reviewer findings

The [review record][review] is the only surviving record of the scratch
tests and their thresholds. These were measurements on the earlier car.

- Logged straight braking was 0.81–0.87 of simulated. Matching lap time
  hid 0.4–2.8 s of phase error. Braking use varied far more day to day
  than lateral use. Multiplying μ_b by 0.84 improved S1 on 21/31, 9/13
  and 17/19 days. Braking, onset and shape partly compensate each other.
- S1 explained 4% of heat error. Signed speed error weighted by lateral
  heating plus S2 explained 66%. Shape and shift improved repeatable
  speed error from 1.36 to 1.19 m/s on wet and SFJ laps while worst-tire
  heat error moved 3.4% → 3.5%.
- Carrying pace from other layouts raised per-tire error from 2.4% to
  5.9%. Held-out layouts wanted u of 0.92–1.07 on the old scale.
- Corner factors transferred within formula cars but worsened variance
  across classes. Bank repeated across classes. Its noise was
  0.003–0.004 rad at Fuji, Sodegaura and Tsukuba, 0.010 at Motegi
  and 0.019 at Suzuka. Interpolate bridges and nonplanar sections (B2b).

#### C6. Braking measure and attainment

Compare at the same track position without shifting traces. Where the
logged car slows ≥0.2 g, take RMS deceleration error in g using the
change in V² over 16 m centered on each 2 m node. Drop the old braking
point metric. At P75, P90 and P95 of pace, take each day's median lap
then the median across days. Compare with the three nearest logged laps
by time from other days and show same-day comparisons alongside.

One cell is car × layout × pace × measure (S1, absolute straight and
apex errors, braking). Count cells where simulation is as close as
another logged day. A one-day group has no score. Report counts and
distances. A whole car no longer receives a binary verdict.

#### C7. Driver braking use

`car_gate.set_use` measures logged force less drag and grade as a
fraction of available braking under load. Use ≥0.2 g nodes ≥0.5 s into
a stop. Fit A(1 − x) + B√(1 − x²) to median levels across lateral bands
of width 0.1 up to 0.9 with ≥200 nodes. Level = A+B, shape = B/(A+B).
Re-solve until level changes by <0.015. Read back within 2% for level
and 0.05 for shape. The first fit gave 0.80 / 0.85 / 0.84 at typical
pace and lifted attainment from 34 to 56 of 76. Keep a uniform pace
control until stint-level evidence supports varying it. Apex speed
remains weak (#313).

For another term, keep the [committee test][committee] and the
[driver design](lapsim_driver_model.md) together.

**The test a further step is held to** (the skeptic's, adjusted in the
debate): the rule and the expected cells written before the run, the
value from the logs with the count at ± 10 % of it beside; day folds and
layout folds; the gain above zero in 95 % of day resamples (about +5
cells), or, for a step too small for the count to decide, its own
statistic named beforehand with the count not below zero; a measure down
by 2 or more needs a named cause; the placebo beaten, and a blur of the
candidate's own traces must not gain; the planted wrong cars at least 10
(power ± 7 %) and 20 (power × 0.85, another car) cells below; heat at an
unseen layout no higher in the median and no fold worse by more than a
point, measured with the convention set under the change; the reading
returns a planted value within 2 %; nothing indexed by layout, corner or
node and nothing lent by another car; the two forms of the solver
identical.

#### C8. Other checks

The [#205 reports][c8] include apex speed by corner, the era ladder
of day levels and the comparison with another driver's class lap.
Use these to distinguish a known powertrain change from a driver effect.

#### C9. Limits and use (#312)

On grip-limited dry passes take the geometric mean of Doppler and
session-scaled IMU lateral peaks divided by load, in the tire frame.
Shrink spread for noise using one quarter of the within-corner/day
variance of their difference. For sorted x and n ≥2m use

    expected_best = Σ C(i−1, m−1) / C(n, m) × x_(i).

The car's `mu_y_limit` is the median across eligible corners. The
owner chose m = 20 with 10 and 50 reported. Read each sensor at its
own peak. Sampling where the other sensor peaks failed the test that
the max driver beat every best logged lap (Inferno at Fuji). The own
peaks can read 2.7 / 1.1 / 1.8% high. Keep the cross reading, track-line
estimate and stitched best segments as diagnostics. Keep μ_b at the
90th percentile of stop peaks. Best-of-m sustained braking was lower.

Use u as a share of the fixed car limit, q = −ln(use) in pace reports
(distinct from thermal q). Layout reference is median use on day-best
laps. Carry the median of those over layouts to a new one. Some reports
label pace relative to typical as `u` and absolute use as `use`.

The owner chose driven-axle traction for all three cars. Limit drive
to r √((μ_y G)² − lat²) for static rear share r. Rearward load transfer
is omitted and the formula-car evidence is confounded. At the close of
[the nine stages][limits], attainment rose 56 → 60 of 76 and unseen
layout heat error fell 3.0 → 2.6%. Max driver beat best logged laps in
10/10 cells and stitched laps in 9/9. These are historical fit values.

| | Inferno 86 | KK-SII | KK-F |
|---|---|---|---|
| the cornering limit `mu_y` (own peaks, m = 20) | 1.283 | 1.541 | 1.493 |
| typical use (q) | 0.918 (0.085) | 0.878 (0.130) | 0.936 (0.067) |
| the driver's braking share of `mu_b` at a use of 1 | 0.87 | 0.97 | 0.90 |
| drive share (the rear's) | 0.47 | 0.58 | 0.58 |

#### D1. Solver — `check-heat-chain` and `check-pace-table`

`drive_laps(profile, cars, use)` drives at the given use.
`solve_laps(profile, cars, lap_time_s)` finds the use for each target
time. Both return `Laps` with one row per lap. A line, car or input
with one row applies to the whole batch. Check `laps.ok` before reading
`laps.use` or `laps.lap_time_s`. Pass `nodes=False` to skip storing
node speeds when no step data is needed.

`Profile.from_circuit` samples lines from `circuit.along` at equal
intervals along each line. `Profile.from_track` takes a driven line.
`Cars.of` collects the car parameters in arrays and lets laps share
engine curves and gears. `laps.steps()` gives speed, time and g at
each step. An out-lap starts at the pit join speed on an open line.
Keep the steps up to the finish line for heat.

The solver applies B2b and C4–C9. Starting at the slowest apex on a
closed line, run forward drive and backward braking passes in V²
over 2 m steps. Pick the lowest gear below the shift point. Limit
drive by grip and P/V − k·lat². Subtract cV² and g·grade. Use
trapezoidal steps and bisect if four fixed-point iterations fail to
converge to 10⁻⁷ m/s near the envelope. Step mean speed times duration
must equal distance.

The owner's cap keeps lateral use at 1. Above u = 1 braking continues
up to min(μ_b · brake_use · u, μ_b). The end lap at u = 1/brake_use
keeps the driver's braking shape. The **max driver** instead uses all
limits without driver habits. Requests faster than the end lap have
no solution. §2.7 defines how the calculator clamps and flags requests.

Check reference ovals and closed forms, including a constant radius,
straight drive V³(s) = P/c + (V₀³ − P/c) exp(−3cs), braking with drag,
grade and crests. Require distance closure to 10⁻¹², Σ V·long·dt = 0,
start-node independence, sign reversal on mirroring, <0.05% time
change at half steps, combined-rule excess ≤0.005 and inverse solve to
10⁻⁶ on the solvable range. Node speeds stay within 10⁻⁹ m/s of those
saved in `tests/tire_model/lapsim/solver_speeds.json`.

The logged-lap heat check compares lap-based one-second bins to the
stint's rolling bins. Original worst-tire mean absolute log differences
were ≤0.0052 per lap (limit 0.01), ≤0.0017 per stint (0.003) and the P90
effect of a half-second shift ≤0.0111 (0.02). Check discarded windows
separately (§4).

`pace.py` stores node speeds for twelve laps evenly spaced in −ln(use)
from 0.40 to 1 use and two more through the end lap. Use latest
powertrain, its gears and shift point, standard air, road bank and
driver braking. Split heat with the **current fit's** shares. Read
use and heat log-log against time internally. Nine knots missed the
1% test (1.18%), twelve gave 0.89%. Binning phase alone makes the
direct response jagged. Retain the actual knots for linear calculator
interpolation. See [D1 reference and pace tests][solver].

#### D2. Wet simulation — `check-wet`

A given lap time identifies the combined grip, water and use effect.
The driver supplies no water level. Score the wet against other laps
of the **same day** by owner decision and report other days alongside.
With station weather, the baseline passed 11/48 same-day and 15/20
other-day cells. Separate braking won 7/10 car-days (9 required) and
the wet line 6/8 (7 required). Neither entered. Read the dry table at
wet pace and extend support to the slowest logged wet use at the
layout or across layouts. Wet thermal parameters still apply.

#### D3. Lateral heat by side

In C3's day folds compare log ratios of mean V·|lat| and right-turn
minus left-turn ratios. Use the logged lap's own Doppler lateral on
the bank. Using track curvature on both sides hides sign and profile
errors. The original comparisons passed 10/19 and 12/19 respectively.
Report these separately from C3's count. See [wet and cap decisions][wet].

#### Blind day-best laps (#806) — `just tire-lapsim check-blind --workers 12`

Take the fastest B1 dry build lap per car family, circuit and date. Rebuild
the lap selection, lines and car as in §3.2a without that date (all cars)
or without that family's sessions at that circuit (all dates). Use C9's
typical use across training circuits, C2's shift point and gears from the
training fit, and standard air. Assume dry running as in B1, including
two day-bests labelled wet by weather. Supply the raw car and date
(powertrain selection, falling back to the fitted default), and
the surveyed circuit and driven line. The comparison supplies the same
lap's time too. The committed tire-model shares are fixed weights for both
heat readings. Their transfer remains untested here.

Fix entry, apex and exit before scoring at the line's `s_in`, `s_apex`
and `s_out` nodes (start, peak absolute curvature and end of each turn
in `track.corner_table`). Project the logged lap onto that same line.
Report simulated minus logged speed in m/s, median over corners then days.
Time and tire-frame heat use 100 × |ln(simulated / logged)|, median over
days. For the controls change only μ_y after fitting use and take the
median time error across cells, giving both splits equal representation.

**Blind / given** for FL, FR, RL, RR and the three speeds, on days with
both laps. Time shows the blind error on all days since the comparison
targets the logged time. `own` means at least one line includes laps of
the car family from training. `other` means only other cars contributed.
† marks fewer than three paired days or a line with fewer than three days
or 30 laps. See the [survey credits](../data/lapsim/README.md).

The median time error across 22 cells was **0.991**. With grip 10% low
it was **2.788**, and with grip 10% high **2.653**. All 140 blind laps
solved. The circuit holdout could not match the Inferno 86's time at
Fuji on 2026-01-05, leaving 9/10 days for that paired comparison. Across
paired tire readings the mean absolute log error × 100 rose from 1.28
given the time to 3.42 blind on held-out dates, and from 1.39 to 4.01
on held-out circuits.

| split | car | circuit | days | line | time | fl | fr | rl | rr | entry | apex | exit |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| date | Inferno 86 | fuji_gp | 10 | own | 1.27 | 3.44 / 1.11 | 3.38 / 0.76 | 3.49 / 0.96 | 3.42 / 0.85 | -0.02 / -0.16 | -0.03 / -0.04 | 0.31 / 0.23 |
| date | Inferno 86 | motegi_full | 2† | own | 1.22 | 7.29 / 3.48 | 6.01 / 2.74 | 3.97 / 1.30 | 2.88 / 1.69 | 0.06 / 0.57 | -0.06 / 0.48 | -0.61 / -0.23 |
| date | Inferno 86 | sodegaura | 16 | own | 0.83 | 3.14 / 0.95 | 2.72 / 0.80 | 3.22 / 0.80 | 2.99 / 1.34 | 0.30 / -0.04 | 0.28 / 0.31 | 0.33 / 0.17 |
| date | Inferno 86 | tsukuba_2000 | 4 | own | 2.61 | 7.69 / 1.18 | 6.93 / 1.06 | 8.11 / 0.51 | 7.51 / 1.12 | 0.46 / -0.25 | 0.44 / -0.23 | 0.17 / -0.23 |
| date | KK-F | fuji_gp | 4 | own | 1.11 | 1.19 / 3.01 | 0.82 / 1.79 | 1.73 / 1.14 | 1.55 / 1.24 | 0.06 / -0.27 | 0.43 / 0.21 | 0.24 / -0.06 |
| date | KK-F | suzuka_full | 2† | own | 0.73 | 1.80 / 0.89 | 1.57 / 1.14 | 1.67 / 0.51 | 1.34 / 1.04 | 0.07 / 0.03 | -0.22 / -0.21 | 0.21 / 0.17 |
| date | KK-F | tsukuba_2000 | 9 | own | 0.83 | 5.13 / 1.23 | 2.79 / 0.40 | 3.80 / 1.40 | 1.31 / 0.62 | -0.08 / -0.07 | 0.22 / 0.29 | 0.00 / 0.00 |
| date | KK-SII | fuji_gp | 1† | own | 0.47 | 2.60 / 4.06 | 1.32 / 2.44 | 1.01 / 2.38 | 0.69 / 0.46 | -0.11 / -0.28 | -0.32 / -0.49 | 0.02 / -0.12 |
| date | KK-SII | motegi_full | 3 | own | 0.48 | 4.70 / 6.21 | 1.66 / 2.12 | 1.84 / 1.85 | 2.14 / 1.22 | -0.09 / -0.44 | 0.13 / -0.10 | -0.36 / -0.55 |
| date | KK-SII | suzuka_full | 7 | own | 0.63 | 4.53 / 1.77 | 2.86 / 0.30 | 3.61 / 1.24 | 2.25 / 0.39 | -0.22 / 0.22 | -0.45 / -0.10 | -0.12 / 0.05 |
| date | KK-SII | tsukuba_2000 | 12 | own | 0.83 | 4.00 / 1.40 | 1.86 / 1.30 | 3.21 / 0.94 | 1.39 / 1.32 | -0.03 / 0.08 | 0.20 / 0.29 | 0.05 / 0.16 |
| circuit | Inferno 86 | fuji_gp | 9/10 | other | 0.95 | 2.88 / 1.20 | 2.35 / 0.80 | 2.51 / 0.96 | 2.90 / 0.84 | -0.23 / -0.18 | -0.39 / -0.18 | 0.07 / 0.15 |
| circuit | Inferno 86 | motegi_full | 2† | other | 1.49 | 8.08 / 3.57 | 6.89 / 2.88 | 4.74 / 1.25 | 3.73 / 1.64 | -0.04 / 0.56 | -0.23 / 0.42 | -0.47 / -0.21 |
| circuit | Inferno 86 | sodegaura | 16 | other† | 1.45 | 6.04 / 1.01 | 6.39 / 1.00 | 4.45 / 1.07 | 4.41 / 1.14 | -0.63 / -0.24 | -0.39 / -0.01 | -0.30 / 0.00 |
| circuit | Inferno 86 | tsukuba_2000 | 4 | other | 2.90 | 8.95 / 1.17 | 8.03 / 1.11 | 9.18 / 0.54 | 8.43 / 1.25 | 0.51 / -0.27 | 0.51 / -0.24 | 0.24 / -0.23 |
| circuit | KK-F | fuji_gp | 4 | other | 1.10 | 0.92 / 2.95 | 0.22 / 1.68 | 2.13 / 0.89 | 2.11 / 0.90 | 0.11 / -0.28 | 0.44 / 0.21 | 0.31 / -0.03 |
| circuit | KK-F | suzuka_full | 2† | other | 0.38 | 0.74 / 0.81 | 0.23 / 1.17 | 0.76 / 0.43 | 0.67 / 1.03 | 0.11 / 0.08 | -0.18 / -0.28 | 0.19 / 0.15 |
| circuit | KK-F | tsukuba_2000 | 9 | other | 0.98 | 5.73 / 1.36 | 2.20 / 0.56 | 4.71 / 1.55 | 2.06 / 0.75 | -0.29 / -0.13 | 0.17 / 0.32 | 0.01 / -0.07 |
| circuit | KK-SII | fuji_gp | 1† | other | 1.18 | 0.24 / 4.25 | 1.16 / 2.50 | 1.22 / 2.36 | 2.90 / 0.28 | 0.17 / -0.27 | 0.53 / -0.22 | 0.21 / -0.14 |
| circuit | KK-SII | motegi_full | 3 | other | 0.66 | 4.10 / 6.21 | 1.49 / 2.29 | 2.37 / 1.73 | 2.63 / 1.19 | 0.06 / -0.40 | 0.17 / -0.18 | -0.31 / -0.58 |
| circuit | KK-SII | suzuka_full | 7 | other | 1.31 | 6.38 / 1.14 | 6.17 / 1.30 | 5.20 / 0.81 | 5.28 / 0.81 | -0.53 / 0.13 | -0.78 / -0.18 | -0.34 / 0.02 |
| circuit | KK-SII | tsukuba_2000 | 12 | other | 1.00 | 4.40 / 0.94 | 1.61 / 1.40 | 3.34 / 0.73 | 1.01 / 1.64 | -0.20 / -0.02 | 0.06 / 0.17 | -0.01 / 0.21 |

#### Gate E. Transfer of per-tire heat (#207)

The owner deferred E0 and replaced fixed percentage gates with C6's
paired comparison for each tire at each pace. [E1 and E2][transfer]
used the earlier sensor frame. These results motivate keeping the
typed lap time and reporting performance where no pace is supplied.

- Holding out days or layouts at the actual pace gave median errors of
  1.4% and 1.5% versus 1.3% across logged days. Other cars' parameters
  were distinguishable. A 15% power reduction was difficult to detect.
- With car and track both built outside the cell, 25/40 passed at
  given pace. Without the time only 4/40 passed. Median time error of
  0.8% became 4.6% heat error. Slower laps also had more side bias.
- Wet same-day comparisons passed 27/48. There was no unseen-car wet
  test. The passing fraction alone cannot establish transfer.

#### Gate F. Cold recommendations — `check-pressure` (#208)

Run `check-pressure --yardstick` to measure repeatability. The first
[Gate F study][gatef] left a pooled car × track out of each fit and
placed candidate entries in copies of the fold model. It compared
recommendations with the day's own logged heat at flying lap 5 (also
10), using the same hot target, pit-exit temperature, weather, K, τ,
shares and calculator interpolation. This measure needs no observed
hot pressure. Score actual hot pressure separately (§3).

At given time the simulation passed 13/20 tire cells with median
distance 3.4 mbar against 4.4 between logged days. With no time it
passed 10/20 at 6.9 versus 7.6. Five groups underlie the twenty cells.
A wrong heat by 5% showed up. A 15% power deficit did not. The first
wet comparison was 9/12 against same-day runs but no group had three
days. Four chronological first visits gave results close to the cell
folds for recommendation distance, with poorer TPMS errors where few
prior sessions informed the constants.

In the [table versus direct simulation test][direct], 128 sessions gave
+0.7 ±0.3 and +0.8 ±0.3 mbar per session against logged entries.
Direct minus table was +0.1 ±0.1 mbar. The day's air, gears and shift
point did not resolve a gain. Neither thinning training data nor
testing faster targets established an extrapolation advantage.

#### Tire-frame heat (#376)

The owner promoted `tyres` on 2026-11-26. The earlier sensor correction
needed a logger verdict unknown before driving. With logs and simulated
laps on the road plane, the served factor is 1 for every tire.
The source survives as a reporting label.

- In `tyres_frame.py` place fixes on the surveyed circuit (B2b), use
  Doppler V·Δψ/Δt/g with bank correction and ΔV/Δt/g plus grade. Include
  the pit lane and out- and in-laps. Set vehicle acceleration to zero at
  standstill. Beyond 15 m from the reference line or on a layout lacking
  a survey, use ground coordinates with zero grade and bank.
- A session's heat does not depend on the fold: each is converted once
  per run.
- Interpolate gaps ≤1 s and hold edges for ≤1 s. Longer gaps and marked
  GPS spikes remain holes. No layout or GPS geometry excludes a session
  from this fit. Record `heat_input.frame_fallbacks`. A missing sessions
  table raises `HeatFrameError`.
- An absent model frame means sensor (a model fitted before #376); the
  fits and the holdout are in the tyres' frame alone. `attach_lap_heat`
  reads the supplied model. Cache by
  frame, survey bytes and implementation. Do not score mismatched folds.
  See [switch, checks and effects][frame].

#### Cutover and shipping rules

`just tire-lapsim export-entries` writes car models and one-second
flying and out-lap bins together. A retrain uses the committed export
to compute heat under the new shares. Keep the attribution and index.
Check the shipping arm against `lapsim/served.py` and §2.7.

1. In dry conditions read the table at the predicted typical use and
   write its knots, support and lap time.
2. Run the wet car at its representative wet use. Estimate use from the
   median flying lap of each wet session, then take the median across
   sessions at the layout. For an unseen layout take the median across
   the raw car's layouts. A car without wet observations can borrow the
   car model's estimate. Recompute these estimates inside each fold.
   A typed time replaces the prefill when scoring pressure.
3. Simulate the out-lap from the pit exit join to the line at warm-up
   use (#377). Match the time over the same final distance on measured
   out-laps. Prefer the raw car's layout and condition, then its other
   layouts and then the other cars sharing its model. If there is no
   estimate use the flying setting. No measured out-lap replaces the run.
4. Read the exact simulated cell (§2.7). Pooled FJ and layouts without
   a simulation have no prediction.

The [cutover test][cutover] on 5,651 common rows (2026-11-27) gave
36.15 logged and 36.08 shipped mbar versus 42.40 before the fix series.
Most improvement came from the anchor and clock. Seven pairs had only
simulation coverage. Use strict folds for subsequent decisions.

#### Surveyed circuits (#789)

Both sims moved from a bank and grade estimated from elevation tiles and
logged laps to the surveys (B2b), with the tire and car models refitted
in every fold. The rows are the same before and after.

| Hot-pressure MAE (mbar) | Rows | Standing before | After | By date before | After |
|---|---:|---:|---:|---:|---:|
| All | 5,927 | 35.680 | 35.764 | 37.010 | 37.106 |
| FJ, Fuji | 117 | 31.95 | 31.99 | 32.24 | 32.27 |
| FJ, Suzuka | 324 | 34.57 | 34.39 | 33.49 | 33.45 |
| FJ, Tsukuba 2000 | 2,882 | 28.54 | 28.56 | 28.87 | 28.92 |
| Inferno 86, Fuji | 740 | 44.98 | 45.03 | 48.92 | 49.10 |
| Inferno 86, Sodegaura | 1,536 | 42.82 | 43.11 | 42.44 | 42.60 |
| Inferno 86, Tsukuba 2000 | 328 | 46.41 | 46.46 | 61.37 | 61.55 |

C6 attainment fell from 62 to 56 of 88 cells, seven of them at Tsukuba.
With the old bank, grade and vertical curvature put back in the new code
it is 63, and with only one of them 60, 59 and 60. The survey has about
1° more bank at Tsukuba's two hairpins, where the simulated cars were
already too fast. `mu_y` fell to 1.251 / 1.481 / 1.477 (Inferno 86,
KK-SII, KK-F).

The limit was +0.5 mbar on both splits. The change was made to have one
circuit for logged and simulated laps, and circuits without laps, not to
lower the error.

#### Simulation-only calculator (#547)

Strict standing holdout against the shipped rules on d585458e (#547).
Both runs answer 131 of 131 sessions on 48 dates. All 5,927 measured
lap and corner rows match across 16 folds, including observed pressure
and lap time. Seed 0, two sessions per bucket, no leaked inputs.

| Hot-pressure MAE (mbar) | Rows | Before | After | Change |
|---|---:|---:|---:|---:|
| All | 5,927 | 35.618 | 35.680 | +0.062 |
| Dry | 5,078 | 35.711 | 35.763 | +0.052 |
| Wet | 849 | 35.063 | 35.185 | +0.122 |

Weighting sessions equally gives +0.035 mbar with standard errors of
0.070 by session and 0.075 by date. The new model was closer to TPMS
on 52 of 131 sessions. The wet change per session was +0.104 mbar
with a date-clustered SE of 0.242. The 20 wet sessions span eight dates
and four combinations already simulated on master. None of the 13
newly simulated wet combinations entered this draw. The test uses
the session's pace and does not validate the wet prefill.

## 3. Validation

### 3.1 Which test answers which question

- `just tire-predict-validate` checks consistency against notes. Those
  cold settings reflect the driver's judgment and may be in training.
- `just tire-predict-holdout` diagnoses the thermal fit using logged
  entries or measured inputs. Full-data compound inference can supply
  missing labels. Use the strict holdout for calculator accuracy.
- `just tire-lapsim check-pressure-holdout` scores the shipped rules on
  strict folds. Compare saved runs on the same sessions and rows. Use [calculator evaluation](calculator_evaluation.md) for
  the full comparison, reporting and commit sequence.

### 3.2 Folds and driver inputs

Use (track, car, condition) buckets with ≥10 dry or ≥3 wet sessions.
Sort session IDs, take disjoint slices of two until exhausted and
record exclusions. Changing condition labels changes folds unless
explicitly held fixed. Mask blacklisted corners in training and scoring.
Skip stint index 0 and laps at or before the anchor, including a
first-lap anchor's own lap.

Calculator inputs substitute the session's 25th-percentile flying
time for driver pace. Use fold heat and out-lap and start from the
pit-exit reading. Without a pit-exit anchor omit the out-lap stage and
count laps from the reading's boundary. At the start of the stint's
first lap the end of lap index N is N+1 laps away. At its end it is
N laps away (#374). Oracle mode instead gives measured heat and time.
This tests thermal response and need not give lower error.

#### 3.2a Strict holdout and uncertainty (#448)

Since the owner's 2026-12-15 ruling, remove held-out sessions from all
of the following in each fold.

- Rebuild affected driven lines from remaining verdicts and laps
  including curvature and pit join. If insufficient laps remain, there is
  no simulated entry. The surveyed circuit is a fixed input.
- Rebuild sample tables, limits, use, shift point and gear sets without
  held-out logs. Preserve the driver's inputs including air and powertrain.
- Compute the drift threshold over training tires only. Use a human or
  seeded compound for evaluation. Otherwise score the car K with
  `compound_known` false.

`--held-out-leak tracks cars compounds cleaning` restores old inputs
only to measure leakage. Sensor comparisons need the tracks option.
All earlier historical results predate this boundary.
`--draws 16 6:3` evaluates 16 draws holding out two sessions per bucket
and six holding out three. Seed 0 is standing order. Other seeds shuffle
within bucket. The same sessions recur, so separate fold SD from
session and date uncertainty. See [strict-fold report][strict].

### 3.3 Hot-pressure residual

Score predicted minus observed, speed-corrected hot pressure at lap end
in bar. Predicted absolute pressure is P_start_abs × T_hot_K/T_start_K.
Report MAE and signed bias per corner, car, condition, cell and pooled.
Temperature residuals refer to the pressure-implied gas (§2.2a).

### 3.4 Cold-pressure sensitivity

At target 1.9 bar gauge, air 18 °C and gas 50–60 °C, the magnitude of
the derivative (P_hot + 1) × T_cold_K/T_hot_K² is about 0.025 bar/°C.
Two degrees of hot prediction error give about 0.05 bar in the setting.

## 4. Results and limits of comparison

On 2026-12-16 the strict holdout covered 131 sessions. Hot-pressure
MAE in mbar across 16 draws with two held out per bucket was as follows.

| arm | all | dry | wet | compound known |
|---|---|---|---|---|
| calculator | 35.67 ± 0.25 | 35.47 ± 0.17 | 36.86 ± 1.30 | 34.40 ± 0.27 |
| served | 35.79 ± 0.25 | 35.66 ± 0.17 | 36.54 ± 1.32 | 34.46 ± 0.28 |

The row-weighted paired gap was +0.12 mbar with SD 0.01 over draws.
Weighting each session once gave +0.16 mbar with SE 0.11 by session
and 0.13 by date. The data do not distinguish the two arms. With three
per bucket wet logged MAE was 46.69 ±11.30, too variable to interpret
on its own.

On 2026-12-20 the #247 rebuild added IMU coverage to 210 laps without
TPMS, and independently refreshed Fuji from 248 to 261 build laps.
C3 stayed at 62/88. The paired comparison against a92aea147 gave
these hot-pressure errors in mbar.

| Test | Rows | Before | After |
|---|---:|---:|---:|
| Five folds, calculator | 2,884 | 34.9971 | 34.9969 |
| Five folds, observed heat and time | 2,884 | 35.5161 | 35.5157 |
| Standing holdout, logged calculator | 5,927 | 35.5000 | 35.5000 |
| Standing holdout, shipped rules | 5,927 | 35.6207 | 35.6181 |

The standing holdout covered 131 sessions in 16 folds. With shipped rules
the mean paired change in absolute error was −0.00156 ± 0.00187 mbar
per session and −0.00147 ± 0.00281 mbar per date (one standard error).
There is no clear improvement in prediction. The B1 path-length check
still fails on 3.23% of build laps. D1 still returns heat for 16 of 28
laps with a discarded window (#748). Both results match the baseline.

### 4.0b Historical share model

On 106 October sessions the bounded shares matched the geometry split
on known circuits (49 / 51 / 50 / 52 mbar MAE at FL / FR / RL / RR)
and improved unseen-circuit MAE from 64.1 to 59.5 mbar. See [earlier
results][old] for the initial-condition, per-lap and per-second tests.

## 5. Limitations

Warm starts, anchor errors, gas loss and long low-speed intervals can
dominate thermal refinements. Wet estimates from other layouts and sparse compounds
carry extra uncertainty. Pay attention to `pace_status` outside the
logged range. Lap-time agreement can conceal compensating errors in
grip, power, braking and line. Report individual cells and paired
differences alongside the pooled pressure measure.

## 6. Commands

~~~bash
just tire-sensor-audit
uv run python -m motorsports_data_notebook.tire_model.cli infer-compounds
just tire-build-warmup-table
just tire-predict --track tsukuba_2000 --car KK-SII --lap 5 --ambient 15 \
    --condition wet --hot-all 1.5
just tire-predict --track sodegaura --car "Inferno 86" --lap 5 --ambient 22 \
    --compound A052 --hot-fl 1.95 --hot-fr 1.95 --hot-rl 1.90 --hot-rr 1.90
just tire-predict --track tsukuba_2000 --car KK-SII --lap 5 --ambient 15 \
    --cold-tire-temp 25 --track-temp 35 --target-lap-time 60 --hot-all 1.7
just tire-pace-check
just tire-predict-validate
just tire-predict-holdout --n-folds 20 --inputs calculator
just tire-predict-holdout --inputs oracle
just tire-lapsim check-pressure-holdout
just tire-sim-compare
~~~

Use `--cloud-cover` without a measured road temperature.
`--outlap-time-s` or `--no-outlap` changes the first segment.
`--g2-typ` and `--lap-time-s` override typical inputs. Use
`--target-lap-time` for pace. See §1.0b for track reconciliation.

### Heat-input / cooling experiments

```
uv run python -m motorsports_data_notebook.tire_model.heat_experiment \
    --form g2 --form sliding --form "sliding:glim=1.15" --form "power:p=2.5" \
    [--p-mode anchor|instant] [--p-exp N] [--cool-mode speed] [--cool-beta B] \
    [--split-compound] [--car FJ] [--n-folds 5] [--out-dir DIR]
```

Form specs: ``g2``; ``sliding`` (``V·g²``), ``sliding:glim=<mult>`` (×
the car's p99.5 g) or ``sliding:glim=FJ:2.2,Inferno 86:1.5``,
``sliding:rr=<G²>``; ``power:p=<exp>``. See the experiments in §2.6.

### Two-node tread + carcass experiment

```
uv run python -m motorsports_data_notebook.tire_model.twonode \
    [--mode per_corner|shared|shared_speed] [--car "Inferno 86"] [--n-folds 5] [--out-dir DIR]
```

Prints the IR gate counts and reasons, the held-out single-node vs
two-node pressure/tread residuals, and the fitted constants per fold. See
§2.6.

## 7. Implementation and parity

Under `src/motorsports_data_notebook/tire_model/`, `energy_balance.py`
implements the physics, `statespace.py` integrates the fit,
`warmup_table.py` builds the artifact and `predict.py` is the prediction
reference. Mirror prediction changes in the calculator ports. Regenerate
fixtures after prediction changes and retraining.

~~~bash
uv run scripts/regen_tire_predict_fixture.py
just tire-web-test
~~~

[survey]: ../data/lapsim/survey/README.md
[history]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md
[packets]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L334-L492
[imu]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L597-L920
[controls]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L921-L1073
[ablation]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L114-L285
[raw]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L1312-L1421
[heat]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L1510-L1841
[sensors]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L2305-L2330
[rotate]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L2340-L2403
[fuji]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L2967-L3627
[okayama]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L3628-L3716
[tracks]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L2404-L2966
[b3]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L3717-L3797
[cars]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L3798-L4276
[brakes]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L4277-L4657
[review]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L4658-L4803
[committee]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L4804-L5399
[c8]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L5400-L5468
[limits]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L5469-L5971
[solver]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L5972-L6317
[wet]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L6318-L6572
[transfer]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L6573-L6836
[gatef]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L6837-L7330
[direct]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L7331-L7614
[frame]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L7615-L7836
[cutover]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L7837-L8093
[strict]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L8094-L8298
[old]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/tire_model.md#L8299-L8559
