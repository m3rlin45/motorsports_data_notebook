# Weather sources for the tire dataset: what each is worth

Issue #448 listed higher-accuracy sources for the tire dataset's weather
(AMeDAS 10-minute observations, JMA MSM, satellite irradiance, 解析雨量,
paid grids, on-site sensors). This page records what was measured on
2026-12-11, on the dataset as of master 68801e34fb0b (196 ok sessions,
2025-07-06 to 2026-11-25, five circuits), so that the question does not
have to be asked again from nothing.

**In one line:** AMeDAS 10-minute air temperature is worth about 0.7 mbar
(2 %) on the calculator's holdout and is the only change that shows a gain
outside the noise. A rain gauge makes the dry / damp / wet label agree with
the run notes more often, and under that label rule it does not lower the
pressure error. JMA MSM, satellite irradiance and a better barometer are
worth nothing that can be measured. With the label read as dry or wet and
the drying constants from the literature (`docs/track_moisture.md`), the
station's whole record is worth 2.3 mbar ("The two changes apart and
together"), and the model reads it everywhere it reads weather.

## Where weather enters the model

| Quantity | Read by | From (before this work) | From now |
|---|---|---|---|
| Air temperature `t_air_c` | the sink `T_eff` of the fit and of every prediction (`warmup_table._attach_weather`) | Open-Meteo archive, the value of the hour the session starts in | AMeDAS, the station's reading at the session's middle (linear between the 10-minute readings, each within 30 minutes) less 6.5 K/km to the circuit's altitude; where that is missing, the circuit's hourly record (below) at the start hour |
| Cloud cover | the track-temperature proxy `T_air + 10 K·(1 − cloud/100)`, weight 0.2 in `T_eff` | the same hour | the archive, the same hour (no station measures cloud) |
| Precipitation, T, RH, wind, cloud | the surface water balance and the condition label (`wetness.py`, in the fit and in `lapsim/geometry.session_conditions`) | the hourly series | the circuit's hourly record (`tire_model/weather_record.py`): the AMeDAS gauge (the six 10-minute rows of the hour), thermometer (at the circuit's altitude), hygrometer and anemometer (m/s to km/h) wherever the cache covers the hour, each on its own; the archive's cloud cover; the archive elsewhere |
| Surface pressure, T, RH | the lap simulation's air (`lapsim/car.air_state`: density, SAE J1349) | the nearest hour | the same record's nearest hour: AMeDAS temperature and humidity where the cache has the hour, the archive's pressure always |

At these five circuits Open-Meteo's archive `best_match` is ECMWF IFS
(9 km): the two series are identical value for value.

## What was compared

- **Open-Meteo archive**, `models=` `best_match` (production), `era5`,
  `era5_land`, `ecmwf_ifs`.
- **Open-Meteo historical forecast**, `models=jma_msm` (JMA MSM, 5 km),
  `jma_seamless`, `ecmwf_ifs025`.
- **Open-Meteo satellite radiation** (`satellite-api.open-meteo.com`,
  `satellite_radiation_seamless`; Himawari over Japan). Free; it had no
  data yet for the last two weeks of 2026-11.
- **JMA AMeDAS 10-minute observations** from the 過去の気象データ検索
  pages (`etrn/view/10min_a1.php`, `10min_s1.php` for staffed stations),
  for every track day and the two days before it: 500 station-days.

| Circuit | Station (AMeDAS no.) | Distance | Station / circuit altitude (approx.) |
|---|---|---|---|
| tsukuba_2000 | 下妻 Shimotsuma (40281) | 3 km | 20 / 24 m |
| sodegaura | 牛久 Ushiku (45291) | 5.5 km | 30 / 98 m |
| fuji | 御殿場 Gotemba (50136) | 7.5 km | 472 / 570 m |
| suzuka | 亀山 Kameyama (53091) | 8 km | 70 / 45 m |
| motegi | 常陸大宮 Hitachi-Omiya (40091) | 12 km | 95 / 155 m |

Pressure was checked against the staffed stations 水戸, 千葉, 河口湖 and
四日市, reduced to the circuit's altitude.

References that are at the circuit:

- **The Inferno 86's `AmbientTemp`** (68 sessions), read as its median
  above 80 km/h. It is logged in 1 °C steps and reads about 7 °C under
  every source, so only its scatter is used, with one offset removed.
- **The run notes' track condition** (13 wet, 13 damp, 2 dry, 2 "snow
  flurry") and the owner's word on 2026-11-25 at Fuji (9 dry sessions):
  39 sessions with a known condition.
- The notes' ambient temperature is one hand-noted value per day (12
  sessions) and is too coarse to rank sources.

## Air temperature

Scatter against the on-car sensor (RMSE, K, the sensor's offset removed;
the sensor's own 1 °C steps are in every figure):

| Source | All 68 | Fuji (26) | Sodegaura (29) |
|---|---|---|---|
| Production (archive, hour of the start) | 1.90 | 2.04 | 1.59 |
| Archive, interpolated to the session's middle | 1.84 | 2.01 | 1.49 |
| ERA5 | 1.91 | 1.48 | 2.02 |
| JMA MSM | 1.67 | 1.68 | 1.48 |
| AMeDAS, nearest station (Fuji: Gotemba less 6.5 K/km to the circuit) | 1.48 | 1.00 | 1.42 |
| Fuji: 山中 Yamanaka (11 km, 992 m) | | 1.48 | |

Against the AMeDAS thermometer, over 190 sessions, production is 1.25 K
off in the mean (RMSE 1.56, largest 5.3 K), with a bias of −1.5 K at
Motegi, −1.0 K at Sodegaura, −0.5 K at Fuji, −0.3 K at Suzuka and
+0.4 K at Tsukuba. ERA5 is nearer the stations than IFS at Fuji, Motegi,
Suzuka and Tsukuba and 2.4 K cold at Sodegaura (a coastal cell).

The baseline's own residuals show the error: over the 129 held-out
sessions the session-mean residual rises with (production's temperature
less the AMeDAS one) at +0.76 K per K, 6.6 mbar per K, r = 0.30. That
slope is what the model's physics gives a sink that is wrong by that
much.

## The holdout

The calculator model's k-fold holdout (`validate._fit_fold`,
`_prepare_fold_laps`, `_score_fold_laps`; 15 folds, 129 sessions, 5,703
lap × tyre rows; the tyres' frame; calculator inputs) with a session's
`t_air_c`, `cloud_cover` or `condition` replaced after
`_attach_weather`, in the fit and in the scoring alike. Every arm is on
the baseline's folds, so the rows pair. Baseline: **36.19 mbar** (the
standing figure, 0.0362 bar). This is the calculator arm of
`tire-lapsim check-pressure-holdout`; the `served` arm was not run.

Arm less baseline, mean absolute error per lap and tyre, mbar, ± SE by
session / by date:

| Arm | Pooled | FJ | Inferno 86 | Fuji | Tsukuba |
|---|---|---|---|---|---|
| AMeDAS air temperature | **−0.68 ± 0.35 / 0.41** | −0.99 | −0.26 | −1.24 | −0.96 |
| ERA5 air temperature | −0.53 ± 0.33 / 0.36 | −0.16 | −1.03 | −2.55 | −0.02 |
| JMA MSM air temperature and cloud | −0.30 ± 0.31 / 0.33 | −0.17 | −0.50 | −1.59 | −0.09 |
| Archive interpolated to the session's middle | +0.52 ± 0.40 / 0.42 | +1.30 | −0.57 | −1.29 | +1.60 |
| Satellite irradiance as the sun term | −0.12 ± 0.21 / 0.23 | +0.06 | −0.36 | −0.60 | −0.02 |
| AMeDAS temperature + satellite sun | −0.77 ± 0.40 / 0.45 | −0.84 | −0.67 | −2.00 | −0.96 |
| AMeDAS temperature + sunshine minutes as the sun term | −0.77 ± 0.39 / 0.44 | −0.88 | −0.61 | −1.64 | −1.09 |
| Condition from the AMeDAS gauge | +0.84 ± 1.44 / 1.74 | −0.07 | +2.09 | +2.34 | +2.07 |
| AMeDAS temperature + satellite sun + gauge condition | −1.18 ± 1.05 / 1.23 | −1.59 | −0.62 | −1.52 | −1.06 |
| Condition from the run notes where known, else production's | +1.52 ± 1.02 / 0.91 | −0.51 | +4.32 | +6.94 | +0.03 |
| Condition from the run notes where known, else the gauge's | −0.09 ± 0.86 / 1.01 | −0.30 | +0.21 | +6.09 | −1.47 |

With the oracle inputs (the lap's measured heat and clock) the AMeDAS
temperature is worth −0.62 ± 0.33 and the other arms move the same way.

How to read it:

- **Temperature.** Every other temperature source is better than IFS at
  Fuji; AMeDAS is the best overall and the only one near two standard
  errors. Sodegaura and Suzuka do not move. Interpolating the archive in
  time is no gain: its hour-to-hour steps carry the model's weather (a
  storm an hour early at Tsukuba on 2026-05-13 drops it 7 K inside the
  session).
- **How much there is to win at all.** Taking every session's mean
  residual away, whatever its cause, leaves 29.7 mbar. Temperature is a
  tenth of that gap.
- **Sun.** Production's cloud-cover proxy has a correlation of 0.37 with
  the satellite's irradiance over the session; the archive's own
  `shortwave_radiation` has 0.94 (RMSE 100 W/m²). Neither the satellite
  nor the sunshine minutes moves the holdout. The sun term is at most
  2 K of `T_eff` and the dataset cannot see errors in it
  (docs/tire_model.md §2.0 found the same from the other side). Solcast
  or AMATERASS would measure the same thing more finely.
- **Condition labels.** Changing labels moves the holdout by ±1.5 mbar
  with standard errors of 1 to 1.7: nothing can be told. See below for
  why even the notes' labels do not help.

## Rain and the condition label

The production water balance with only its hourly rain replaced by the
gauge's hourly sums, against the 39 sessions with a known condition:

| Rain from | Exact label | Dry or not dry |
|---|---|---|
| Production (IFS) | 20 | 28 |
| ERA5 | 24 (it never says damp) | 33 |
| JMA MSM | 23 | 27 (3 of 13 wet sessions called dry or damp) |
| AMeDAS gauge, hourly balance | 29 | 34 |
| AMeDAS gauge, the balance at 10-minute steps | 25 | 34 |

What the gauge puts right: the five damp labels on the dry Fuji day of
2026-11-25 (the entry in `condition_overrides.yaml`); the rain at
Sodegaura on 2026-08-15, which the archive missed (four sessions the
notes call damp); the "snow flurry" day at Sodegaura (2026-02-07, wet in
production, dry lap times); and Tsukuba on 2025-10-26 (damp in
production, 13.5 mm in the twelve hours before and 1 mm during the run).
At 10-minute steps it also clears Tsukuba on 2026-05-13, where the rain
began within the hour after the session and the hourly bin cannot say so. The
10-minute balance calls drying sessions wet more often, because one tip
of the gauge is 0.5 mm, which is the wet threshold; its thresholds would
need their own setting.

What no gauge sees: mist and spitting rain under 0.5 mm, and how long a
track stays damp after rain (the "drying" sessions are damp in the notes
and wet in every balance). Twelve of 168 sessions change label between
production (with the override) and the gauge.

**Why better labels do not lower the pressure error.** The sessions the
notes call damp are not one thermal state. Labelled damp, some are
predicted 90 mbar low (they ran as on a dry track) and some 120 mbar high
(they ran as in the wet); the Inferno 86 has too few of them to fit a
damp bucket; and two drying sessions that stay "wet" in the gauge arm
lose 50 and 100 mbar when the wet bucket around them becomes purer. The
limit is the damp class, not the rain source (the class the model no longer
has: `docs/track_moisture.md` section 4). On this evidence a 1 km
rain product (解析雨量, WxTech) is not worth buying for the pressure
model. A calculator's user picks the condition by eye, so labels that
agree with what a person would call the track are still worth having for
their own sake.

Kyoto University's RISH archive holds JMA's 1 km composite radar at
5-minute steps for these dates. It is offered to education and research
institutions and was not downloaded.

## The drying study (2026-12-11)

With the hygrometer in the record, the balance at its old constants hardly
dried (the station reads 95 to 100 % humidity on nights and mornings after
rain) and labelled 32 of the fit's 168 sessions wet, six of them at dry
pace. The drying study that followed, the constants the balance now takes
from the literature, the moisture study, and the owner's decision of
2026-12-12 to read the track as dry or wet are recorded in
`docs/track_moisture.md` (sections 1 to 4).

## The two changes apart and together

The station record and the new label (the literature's drying constants
and two states, `docs/track_moisture.md`) were measured apart and together
in a factorial on the pressure holdout. The harness is the one of "The
holdout" above, on master's fixed folds (15 folds, 129 sessions, 5,703
rows), with each session's air temperature, cloud cover and condition
replaced; the archive cells take master's air temperature and cloud cover.
MAE in mbar; the difference is paired against the emulated master cell,
± SE by session. The emulated master cell scores 36.09 where master scored
36.19.

| Inputs | Balance | States | MAE | Against master's cell |
|---|---|---|---|---|
| archive | old | 3 (master) | 36.09 | 0 |
| archive | old | 2 | 36.24 | +0.15 ± 0.74 |
| archive | new | 3 | 37.96 | +1.87 ± 0.97 |
| archive | new | 2 | 35.91 | −0.18 ± 0.75 |
| station | old | 3 | 37.29 | +1.19 ± 0.98 |
| station | old | 2 | 36.80 | +0.71 ± 0.98 |
| station | new | 3 | 34.51 | −1.58 ± 0.87 |
| **station** | **new** | **2 (built)** | **33.76** | **−2.33 ± 0.71** |
| station air temperature only, archive labels | old | 3 | 35.36 | −0.73 ± 0.34 |

- **Neither change pays alone.** The new label rule on the archive's rain
  is neutral (−0.18 ± 0.75); the station's inputs under the old rule are
  worse (+1.19 ± 0.98); together they gain 2.33 ± 0.71. The interaction
  (both, less the sum of each alone) is −3.35 ± 1.27. The new rule given
  the station's inputs is worth −3.53 ± 1.27; the station's inputs given
  the new rule, −2.15 ± 0.81.
- **Labels.** The fit's 168 sessions are labelled dry 126 / damp 14 / wet 28
  by master, dry 143 / wet 25 by the new rule on the archive, and dry 146 /
  wet 22 by the new rule on the station's record (what is built).
- **Against the 39 known sessions** (13 noted wet, 26 not wet of which 13
  dry): master, the new rule on the archive and the new rule on the station
  each find all 13 noted wet. Noted not-wet sessions right: 18, 21 and 25 of
  26; dry sessions right: 6, 11 and 13 of 13.
- **Where it comes from**, the built cell against master's: by car FJ
  −2.00 ± 0.84, Inferno 86 −2.79 ± 1.23; by circuit Tsukuba −3.71 ± 1.11,
  Sodegaura −1.05, Fuji −0.67 and Suzuka +1.08, the last three inside their
  noise.

These figures are the research harness's on fixed folds, not the standing
holdout's: `tire-lapsim check-pressure-holdout` picks its folds per
(track, car, condition) bucket, so it redraws them when labels change.

On the built model the standing holdout is 40.7 mbar (calculator; 16
folds, 131 sessions, 5,927 rows) against 35.9 for the two-state rule on the
archive alone and 36.2 before either change. Two sessions of one fold are
201 mbar too high, and the cause is the K lookup, not the weather: they are
the only wet sessions on their compound on the record, the fold holds out
both, and the lookup then took the compound's dry K before the car's wet
K. Without them it is 34.1. On the sessions held out both here and on the
archive alone, without the one of the two they share, the record is
−1.71 ± 0.74 mbar by session (−1.92 ± 1.10 by date); with it −0.51 ± 1.41.
With the lookup corrected (2026-12-12) the built model scores 34.7, and
−1.85 ± 0.74 by session against the archive alone on every session both
hold out (`docs/track_moisture.md` section 8.2).

## Pressure and humidity

- The grid's surface pressure is within about 1 hPa of the staffed
  stations' pressure reduced to the circuit (0.2 to 1.0 hPa scatter by
  circuit). There is nothing to win.
- The Inferno 86's `Baro` is logged in steps of 0.01 bar (10 hPa). It is
  not a better source than the grid, contrary to #448.
- Relative humidity: the archive is 8 % RH from the AMeDAS hygrometer in
  the mean (RMSE 11.5), ERA5 and MSM 6.5. Hitachi-Omiya (Motegi) published no
  humidity in 2025, so Motegi is in that figure only from 2026-11.
- The J1349 factor from AMeDAS temperature and humidity with station
  pressure differs from production's by 0.5 % (one standard deviation;
  2.5 % at most). `air_state` reads the circuit's hourly record: the
  station's temperature and humidity where it has the hour, the archive's
  surface pressure always (a JMA barometer station is #520).

## Other things found

- The dash's `Luminosity` channel (ambient light, logged by every car's
  dash, not extracted) has a correlation of 0.61 with the satellite's
  irradiance over the session: a crude sun sensor that is already on the
  car.
- The on-car ambient sensor still scatters 1.0 to 1.5 K around AMeDAS.
  How much of that is the sensor is not known, so what a thermometer at
  the paddock would add beyond AMeDAS could not be measured.

## Decisions taken from this

- **Build the AMeDAS 10-minute source** (temperature, humidity, rain,
  wind, sunshine), free and usable with attribution to JMA. Air
  temperature for the model first. **Built:** the cache
  (`tire_etl/amedas.py`, `weather_amedas_10min/`), and the model's
  `t_air_c` read from it where it covers a session (the table above;
  `t_air_source` on the laps says which source each session got; on the
  committed dataset it covers all 168 of the fit's sessions).
  **Measured on a build with the station's air temperature alone**
  (2026-12-11; the standing holdout,
  `tire-lapsim check-pressure-holdout --arms calculator served`, the same
  15 folds, 129 sessions and 5,703 rows before and after, paired; mbar,
  ± SE by session / by date): the calculator 36.19 → 35.36
  (−0.82 ± 0.35 / 0.40), the shipped `served` arm 36.12 → 35.29
  (−0.83 ± 0.35 / 0.40). Served, by car: FJ −1.01, Inferno 86 −0.58; by
  condition (master's three): dry −0.60 ± 0.37, wet −2.48 ± 0.87, damp
  +0.92 ± 2.74 (4 sessions); by circuit: Fuji −1.72, Tsukuba −0.97,
  Sodegaura −0.23, Suzuka +0.34 ± 0.97. It is a little more than the −0.68
  of the table above, which carried the temperature to the circuit's
  altitude at Fuji only.
- **AMeDAS everywhere it measures** (the owner's decision of
  2026-12-11). The model reads the weather of a circuit as one hourly
  record (`tire_model/weather_record.py`, the table above): the station's
  rain, temperature, humidity and wind wherever the cache covers the
  hour, the archive's cloud cover and pressure, the archive elsewhere.
  That decides the label question: the condition label is the water
  balance over that record, read as dry or wet
  (`docs/track_moisture.md`), in the fit and in the lap simulation alike,
  with `condition_overrides.yaml` over it as before (#395). On the
  committed dataset the fit's 168 sessions are dry 146 / wet 22 (on the
  archive with the same rule, dry 143 / wet 25; 5 change), and the lap
  simulation's 328 sessions dry 290 / wet 34 / unknown 4 (on the archive,
  dry 278 / wet 46 / unknown 4; 14 change). The one override day (Fuji
  2026-11-25) is dry on the record without its entry. A three-state build
  on the same record was measured on 2026-12-11 and superseded; its
  figures are in `docs/track_moisture.md` section 4.
  The standing holdout on the built model is 40.7 mbar, 34.1 without two
  sessions of one fold that the K lookup then predicted with a compound's
  dry K in the wet (above); the lap-simulation gates keep their verdicts
  (`docs/track_moisture.md` section 8.2).
- **Not taken:** the switch to JMA MSM, satellite or paid irradiance,
  paid grids, a barometer.
- **Open:** rain radar at the circuit (解析雨量 and the nowcast, 1 km and
  finer) for the label, which is #518; surface pressure from a JMA
  barometer station for the lap simulation's air, which is #520; an IR
  track temperature sensor, which nothing here could evaluate.

## Method notes for doing it again

- Compare sources at the session, not over whole days: the value at the
  middle of the run for temperature, the mean over the run for
  irradiance.
- JMA's 10-minute rows are stamped at the end of their interval, in JST,
  and the last row of a day is 24:00.
- Keep two days of history before every track day in every hourly
  source, and do not let a water balance run across a hole: the archive
  cache once started some track days at 00:00 UTC (09:00 JST) of the day
  itself and carried the film across gaps of weeks. Fetch by UTC day:
  JST day D and the two before it lie in UTC days D − 3 … D.
- Open-Meteo's hourly precipitation and radiation are of the preceding
  hour.
- A grid's surface pressure is at the grid cell's elevation; reduce a
  station's pressure to the circuit with the hypsometric equation before
  comparing.
- The committed tracks' `alt_m` are GPS heights above the ellipsoid,
  about 36 to 41 m above sea-level heights at these circuits.
- Changing condition labels changes the folds (the buckets are per
  condition). Keep the baseline's folds for every arm or the rows do not
  pair.
