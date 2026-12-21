# Weather sources for the tire dataset

The owner chose JMA AMeDAS wherever it measures on 2026-12-11 (#448).
Use the same record in the pressure fit, scoring and lap simulation.
The [moisture study](track_moisture.md) explains the dry/wet decision.
See [dataset storage](../data/tire_dataset/README.md) for caches,
quality flags and time stamps.

出典：気象庁ホームページ (https://www.data.jma.go.jp/stats/etrn/).

## Where weather enters the model

- `warmup_table._attach_weather` linearly interpolates air temperature
  at session midpoint between station readings within 30 minutes.
  Adjust to circuit altitude at 6.5 K/km. Fall back to the start hour
  of the circuit record, then the track median. Retain `t_air_source`.
- `tire_model/weather_record.py` uses the archive's hour grid and
  replaces quantities independently. Use six complete 10-minute gauge
  intervals for rain, the thermometer at circuit altitude, measured
  humidity and 10-minute mean wind converted from m/s to km/h.
  Preserve archive cloud, pressure and wind direction. Fall back to
  the archive where station readings are absent.
- `wetness.py` and `lapsim/geometry.session_conditions` use this
  hourly series with `condition_overrides.yaml`. Cloud enters the
  road-temperature proxy at the start hour. Air gets 80% of the
  thermal sink and road 20%. `lapsim/car.air_state` uses the nearest
  hour for moist-air density and SAE J1349 correction.

## What was compared

The [2026-12-11 study](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/weather_sources.md#L1-L66) covered 196 usable sessions from
2025-07-06 to 2026-11-25 on 68801e34fb0b. Open-Meteo archive
`best_match` matched 9 km ECMWF IFS here. Comparisons included ERA5,
ERA5-Land, forecasts including 5 km JMA MSM, Himawari satellite
irradiance and 500 AMeDAS station-days.

| Circuit | Station (AMeDAS no.) | Distance | Station / circuit altitude (approx.) |
|---|---|---|---|
| tsukuba_2000 | 下妻 Shimotsuma (40281) | 3 km | 20 / 24 m |
| sodegaura | 牛久 Ushiku (45291) | 5.5 km | 30 / 98 m |
| fuji | 御殿場 Gotemba (50136) | 7.5 km | 472 / 570 m |
| suzuka | 亀山 Kameyama (53091) | 8 km | 70 / 45 m |
| motegi | 常陸大宮 Hitachi-Omiya (40091) | 12 km | 95 / 155 m |

Pressure was checked against the staffed stations 水戸, 千葉, 河口湖 and
四日市, reduced to the circuit's altitude.

## Air temperature

Compare against the Inferno 86's median `AmbientTemp` above 80 km/h.
Remove one offset (about 7 °C low). The channel resolves 1 °C.
Twelve sessions with temperatures noted by hand gave too little
resolution. “Production” below is the old archive baseline.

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

The archive's RMSE against AMeDAS over 190 sessions was 1.56 K, with
a maximum error of 5.3 K. Session-mean pressure residuals rose about
6.6 mbar per K of archive-minus-station temperature. A paddock
thermometer's extra value remains unmeasured.

## The holdout

The research harness replaced temperature, cloud or condition after
weather attachment in training and scoring. Keep 15 fixed folds,
129 sessions and 5,703 lap × tire rows. The original logged calculator
baseline was 36.19 mbar. Changes below are MAE differences in mbar
with paired SE by session and date.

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

The first AMeDAS comparison corrected altitude at Fuji. In the build
correcting every circuit, station temperature alone moved logged MAE
36.19 → 35.36 and shipped MAE 36.12 → 35.29 on the same rows.
The station covered all 168 training sessions. Archive interpolation
can follow the wrong hour of a storm. Satellite sun and sunshine
duration made little measurable difference. Sun contributes at most
2 K to the sink. Dash `Luminosity` correlated 0.61 with satellite
irradiance and remains outside extraction.

## Rain and the condition label

The old three-state rule on 39 known sessions matched 20 labels
exactly with IFS and 29 with the station's hourly rain. A ten-minute
balance gave 25. Gauge tips are 0.5 mm, equal to the old wet
threshold. Station rain resolved the dry Fuji day and the Sodegaura
snow flurries. Damp still mixed dry and wet behavior. Adding measured
humidity under the old balance gave 32 wet sessions, six at dry pace.
The [drying study](track_moisture.md) led to a daylight solar term,
wind at 2 m, Penman rate and near-full storage threshold.

## The two changes apart and together

The [factorial study](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/weather_sources.md#L203-L260) replaced weather inputs and
labeling independently. The emulated baseline scored 36.09 mbar.
Differences use session SE on fixed folds.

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

The interaction was −3.35 ±1.27 mbar. The combined improvement
was −2.00 ±0.84 on FJ and −2.79 ±1.23 on Inferno. Tsukuba accounted
for the clearest circuit effect (−3.71 ±1.11). All 13 noted wet
sessions and 25 of 26 others were classified correctly.
Redrawing folds after label changes exposed a separate wet compound
lookup error. See [moisture results](track_moisture.md) §8.2 for
the corrected 34.7 mbar standing result and the changed rows.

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

## Decisions and open work

Keep the station-plus-archive record. The study did not justify
switching to MSM, satellite or paid irradiance, paid grids or a
barometer. Rain radar (#518), station pressure (#520) and on-site IR
road temperature remain research questions. The Kyoto RISH archive
was restricted to educational and research institutions and was
not downloaded. See [original decisions](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/weather_sources.md#L288-L335).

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

