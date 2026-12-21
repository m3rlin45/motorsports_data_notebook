# Track moisture and the tire model

The owner chose two conditions on 2026-12-12 (#395, #448). Use a
surface water balance over the [circuit weather record](weather_sources.md)
in both training and lap simulation. Read the station where it measures,
Open-Meteo elsewhere. Dry and wet are the only calculator choices. A
saved damp setting loads as dry. Apply the owner's track-day evidence
in `condition_overrides.yaml` after calculating the film.

The [original study](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/track_moisture.md#L1-L660) used a research harness outside the
repository. Its 168 training sessions included 39 with known conditions
on 12 dates, 13 each wet, damp and dry. The dry group included two snow
flurries at dry pace and nine Fuji sessions confirmed dry by the owner.
“Exact” compares labels to notes. “Dry-or-not” separates dry from the
rest. Historical pressure comparisons use mbar MAE on 15 fixed folds,
129 sessions and 5,703 lap × tire rows unless stated otherwise.
Paired uncertainties are SE by session and then by date. See
[current evaluation](calculator_evaluation.md) before comparing runs.

## 1. The balance as built

```
film(t + 1h) = clamp(film(t) + P − E, 0, SURFACE_STORAGE_MM)
E   = EVAP_COEFF_MM_PER_H_KPA · VPD · (1 + 0.54 · u_2m)                [mm/h]
u_2m = u_10m · WIND_10M_TO_2M
VPD = e_sat(T_surface) − RH/100 · e_sat(T_air)                         [kPa]
T_surface = T_air + 10 K · (1 − cloud/100)   while the sun is up
          = T_air                             otherwise
```

`P` is the hour's precipitation, `E` the bulk evaporation, `e_sat` the Tetens
saturation pressure. "The sun is up" is the solar elevation at the middle of
the hour (`ts − 30 min`, Open-Meteo's hourly values being of the hour that ends
at `ts`) above 0 at the circuit's coordinates. Nothing in the balance is
fitted.

| Constant | Value | Source |
|---|---|---|
| `EVAP_COEFF_MM_PER_H_KPA` | 0.109 mm/h per kPa | Penman (1948), open water: 0.35 mm/day per mmHg (0.35 / 0.13332 kPa / 24 h). The same number is Shuttleworth's form of the aerodynamic term, 6.43 (1 + 0.536 u₂) MJ/m²/day per kPa, over 2.45 MJ/kg and 24 h |
| wind factor | 0.54 per m/s of the wind at 2 m | Penman (1948), (1 + u₂/100) with u₂ in miles/day; 1 m/s is 53.7 miles/day |
| `WIND_10M_TO_2M` | 4.87 / ln(67.8 · 10 − 5.42) = 0.748 | FAO-56 eq. 47, the logarithmic profile from a 10 m anemometer |
| sun excess | 10 K × (1 − cloud/100), by day only | the thermal model's `T_road` proxy, unchanged; a prior, not a measurement |
| `SURFACE_STORAGE_MM` | 1.0 mm | unchanged prior: the water the texture holds before the rest runs off. Dense asphalt has a sand-patch texture depth of 0.4 to 0.8 mm (above 0.7 mm for stone mastic); RoadSurf's pore store is 1.0 mm |
| `WET_FILM_MM` | 0.98 mm | the store full or within 0.02 mm of it: section 4.6 |
| `RUN_MARGIN_S` | 600 s | unchanged: a session's film is the maximum over the hours that overlap [start, end + 600 s] |
| `LEAD_IN_HOURS` | 48 h | two JST days of history; below |

Reset dry at the first hour and after a gap over an hour. Keep the two
preceding JST days in both caches (UTC D−3 through D for the archive).
Warn if the lead-in falls short. In the station study all 168 sessions
had the same film to three decimals starting blocks at 0, 0.5 or 1 mm.
The previous gaps had hidden 27 mm of rain the day before Fuji.

## 2. Earlier constants

| | Before | Now |
|---|---|---|
| Evaporation coefficient | 0.2 mm/h per kPa | 0.109 (Penman) |
| Wind in the factor | the 10 m wind | the 2 m wind (× 0.748) |
| Sun term | at all hours | while the sun is up |
| Wet | run-maximum film ≥ 0.5 mm | ≥ 0.98 mm |
| Damp | 0.05 mm up to wet | none |

The old evaporation rate was a prior. Raising it to 0.6 lowered MAE
but required 420 W/m² at night and exceeded absorbed sun on 88% of
wet daytime hours. Remove nighttime solar warming. See [heat balance
and energy limits](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/track_moisture.md#L96-L138).

## 3. Drying study

With station humidity and old constants, 32 sessions became wet,
six at dry pace. The [drying comparison](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/track_moisture.md#L139-L208) tested
Penman, pavement heat transfer and drainage variants. Moving the wet
threshold close to full storage produced 35–37 exact matches out of 39
across formulations. A 50% change in a Penman coefficient changed
the count by at most two. Storage and threshold mattered more.
Pressure MAE ranged from 33.98 to 37.29, with individual sessions
driving rankings. Retain physically sourced rates. Hourly steps with
2 m wind and daylight sun gave 37 exact and 39 dry-or-not matches
under the then-current three-state rule.

## 4. Why two states

### 4.1 Independent grip check

Use GPS Doppler V·dψ/dt smoothed over 0.5 s, P95 absolute lateral per
lap and P75 over ≥3 laps. Require full matched laps, plausible fixes,
no GPS gap over 1 s and length within 3% of cell median. Normalize by
chassis/layout P90 over ≥4 sessions on two dates, pooling KK-F-V2
with KK-F. Call this ratio G. Above or equal to 0.93 is dry-like and
below 0.87 wet-like. Of 253 sessions, 195 and 38 fell into those
groups. On 97 certainly dry sessions none was below 0.87.
`k_ratio` is the session median implied K relative to the clean-dry
median for that car, track and tire at measured heat and clock.

### 4.2 Film and grip

Station film against the independent grip sample and 61 noted sessions
in the broader telemetry study gave these results.

| Film, mm | Sessions (dates) | G median | Dry-like | Wet-like | k_ratio (n) | Noted wet / damp / dry |
|---|---|---|---|---|---|---|
| 0 | 177 (67) | 0.976 | 0.90 | 0.02 | 1.00 (88) | 0 / 3 / 15 |
| 0 to 0.2 | 7 (5) | 1.000 | 1.00 | 0.00 | 1.00 (2) | 0 / 0 / 0 |
| 0.2 to 0.5 | 13 (10) | 0.980 | 0.77 | 0.15 | 0.99 (4) | 1 / 2 / 1 |
| 0.5 to 0.8 | 13 (11) | 0.979 | 0.85 | 0.15 | 1.04 (9) | 1 / 5 / 0 |
| 0.8 to 0.9 | 4 (4) | 0.896 | 0.50 | 0.50 | 0.93 (2) | 1 / 1 / 0 |
| 0.9 to 0.95 | 5 (3) | 0.983 | 0.80 | 0.20 | 0.79 (5) | 0 / 5 / 0 |
| 0.95 to under 1 | 7 (6) | 0.799 | 0.14 | 0.71 | 0.61 (5) | 3 / 3 / 0 |
| full (1.0) | 27 (12) | 0.790 | 0.04 | 0.85 | 0.67 (12) | 20 / 0 / 0 |

Below 0.8 mm the 33 sessions with positive film had median G 0.98.
At full storage the median fell to 0.79. The 13 noted wet sessions
in the smaller known set all reached 0.98–1 mm.

### 4.3–4.5 Damp combined different populations

Of 19 noted damp sessions, 12 had dry-like and four wet-like grip.
Five Inferno sessions on three dates combined dry grip with cooler
tires. They cannot support an independent class. In the station
three-state test the damp class had 41.25 mbar MAE against 32.99 dry
and 32.16 wet. The error changed sign around 0.9 mm or three daylight
hours since rain. Moving the threshold or restricting damp by time
did not resolve it. See [variants and sample sizes](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/track_moisture.md#L283-L353).

### 4.6 The decision

**Two states, by the owner's decision of 2026-12-12.** Damp is removed from
the label, the fit and the calculators. Wet starts at a film of 0.98 mm, the
store full or within 0.02 mm of it: raining, or just stopped. On station
inputs the two-state rule finds 13 of 13 noted-wet sessions and gets 25 of
26 noted not-wet right, where the three-state build had 11 of 13 and 26 of 26;
the miss is Tsukuba 2025-12-14 12:44, noted "misting" (damp), at 1.10 of dry
pace, which ran 81 mbar colder than a dry prediction.

The rule of #395 stands: the label is still the water balance over the
weather, pace and grip relabel nothing, and the owner's word goes in
`condition_overrides.yaml`.

## 5. Physical interpretation

A leave-date-out emulator over 41 non-dry sessions suggested wet
steady rise per unit heat about 0.69 of dry (0.67–0.72 over dates).
Pace carried roughly 40% of the fall and lower gain the rest.
Tsukuba alone suggested 0.67 and Fuji 0.80 on one date. Inferno
used the same tires in both conditions but supplied just four wet
sessions on three dates. The FJ changes tires. Continue fitting by
condition. The shared 0.69 estimate is exploratory.

## 6. Alternatives tested

Dew never reached 0.05 mm in 3,205 track-nights. Traffic spray at
published rates moved one of 168 labels. Session film typically
changed little. Per-lap condition, continuous depth and a rain
clock lacked evidence of benefit. The nearest gauge predicted rain
across gauges more accurately than the maximum of two (93.57% vs
92.58%). Pace can mislabel slow drivers. See [controls](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/track_moisture.md#L394-L434).

## 7. Limits and open work

- Hourly totals can include later rain. Tsukuba 2026-05-13 14:44
  finished at 15:05 JST and a 15:50 gauge tip labeled it wet.
  A causal ten-minute variant changed only this label of 168 and
  shifted MAE by −0.05 ±0.14 mbar. It remains unadopted.
- The gauge misses drizzle below a 0.5 mm tip. Radar (#518) needs
  suitable redistribution terms and a fresh threshold check.
- The chosen 0.98 mm cutoff rests on three sessions over two dates
  seen during selection. Roughly 0.96–0.99 moves the same three.
  Grip disagreement could nominate owner review but never relabel.
- Historical dry Fuji Inferno predictions ran 21 mbar cold. Wet
  laps 8–12 drifted +18 mbar across 11 sessions. Both remain open.

## 8. Measured

### 8.1 Archive inputs

The two-state rule gave 143 dry and 25 wet on archive weather, with
35.91 versus 36.09 mbar on fixed folds (−0.18 ±0.75). See [archive
tests](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/track_moisture.md#L490-L567) and the weather source comparison.

### 8.2 Station inputs

Replacing station inputs and the label rule together gave 33.76 mbar
on fixed folds (−2.33 ±0.71 by session, ±0.88 by date). The fit
had 146 dry and 22 wet, five changes from the archive. The lap
simulation had 290 dry, 34 wet and four unknown, 14 changes.

Standing folds regrouped sessions by label. These historical MAEs
precede the stricter 2026-12-15 holdout.

| | Folds | Sessions | Rows | Calculator | Served |
|---|---|---|---|---|---|
| Three states, archive (before) | 15 | 129 | 5,703 | 36.2 | 36.1 |
| Two states, archive | 16 | 130 | 5,719 | 35.9 | 35.8 |
| **Two states, the record (built)** | 16 | 131 | 5,927 | **40.7** | **41.2** |
| The same without two sessions of one fold | | 129 | 5,695 | 34.1 | 34.3 |
| The record, with the K lookup of 2026-12-12 | 16 | 131 | 5,927 | 34.7 | 34.8 |

One fold held out both wet Inferno A052 sessions at Tsukuba. Using
dry compound K gave 232 rows about 201 mbar too high. The corrected
lookup takes fitted wet car K times the multiplier before dry compound
K ([tire model](tire_model.md) §2.11). Those sessions moved from 194.8
and 202.8 to 23.9 and 53.2 mbar. Gate F was unchanged. B1 and D1
kept their earlier failures. Tsukuba remained the only wet track.
Neither wet braking nor a wet line passed D2's entry rule. See
[the full rebuild](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/track_moisture.md#L568-L660).
