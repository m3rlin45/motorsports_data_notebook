# Track moisture: how the tire model reads a wet track

This page records why the condition label is what it is: a water balance over
the circuit's hourly weather record (the nearest AMeDAS station where it
measures, the Open-Meteo archive elsewhere), read as one of two track states,
dry or wet. It
covers the balance's constants, the drying study of 2026-12-11, the moisture
study of 2026-12-12 and the owner's decision of 2026-12-12 to drop the damp
state (#395 is the condition-label issue, #448 the weather and moisture
programme). The research was run outside the repository; this page is its
record.

**Two kinds of input appear below, and every figure says which it was
measured on.**

- *Archive inputs*: the Open-Meteo hourly archive (`tire_etl/weather.py`,
  `data/tire_dataset/weather_hourly/`; at these five circuits the archive's
  `best_match` is ECMWF IFS, 9 km) alone. The label was computed on it until
  the model adopted the station record; the record still takes the archive's
  cloud cover and surface pressure, and all of the archive where the station
  has no hour.
- *Station inputs*: the JMA AMeDAS station nearest each circuit (3 to 12 km
  away): its rain gauge (0.5 mm tips, 10-minute rows), thermometer, hygrometer
  and anemometer, with the archive's cloud cover. Most of the research ran on
  a record built that way. **The model is built on station inputs**: the
  circuit's hourly weather record (`tire_model/weather_record.py`, the cache
  `data/tire_dataset/weather_amedas_10min/`, `docs/weather_sources.md`) is
  what the label, the fit and the lap simulation read.

**Terms.** *The 39 known sessions* are the fit's sessions whose condition is
written down: 13 noted wet, 13 noted damp and 13 dry (2 noted dry, 2 noted
"snow flurry" that ran at dry lap times, and the owner's 9 dry sessions of Fuji
2026-11-25), on 12 dates; 13 noted wet on 5 of them. *Exact* is the count of
the 39 whose label equals the note; *dry-or-not* counts dry against anything
else. *The holdout* is the pressure holdout on master's standing folds (15
folds, 129 sessions, 5,703 lap × tyre rows, calculator inputs) with each
session's condition replaced, and in some runs its air temperature and cloud
cover; MAE in mbar, paired differences ± SE by session / by date. Its noise is
about 1 mbar. *The fit's sessions* are the 168 the warm-up fit trains on.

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

**The record.** The archive cache holds every track day and the two JST days
before it: JST day D and the two before it lie in UTC days D − 3 … D. It
fetches one request per contiguous run of missing days and never changes an
hour it already holds. The station cache holds the same days
(`tire_etl/amedas.py` reads the lead-in from `tire_etl/weather.DAYS_BEFORE`).
The record's hours are the archive's; in each, the station's rain (the sum of
the hour's six 10-minute rows when all six are there), temperature (carried
to the circuit's altitude at 6.5 K/km), humidity and wind replace the
archive's where the station gives them, each on its own.

The balance starts from a dry track at the first hour of the series and again
after any hole of more than an hour in the hourly record, so a film is never
carried across a gap. Before this, the cache
started some track days at 00:00 UTC (09:00 JST) of the day itself and the
balance ran across gaps of weeks; a record with holes hid the 27 mm that fell
at Fuji on 2026-11-24 from the next day's balance. Two days are enough: on
station inputs, starting each block dry, at 0.5 mm or at 1.0 mm gives the same
film to three decimals at all 168 sessions. A session with under
`LEAD_IN_HOURS` of record before it is logged with a WARNING.

**The label.** A session is **wet when its run-maximum film is at least
`WET_FILM_MM` = 0.98 mm, and dry otherwise.** There is no damp state. The
owner's word on a track day still goes over the computed label through
`data/tire_dataset/condition_overrides.yaml` (values `dry` or `wet`), applied
wherever the label is made (#395). The calculators offer Dry and Wet; a saved
"damp" loads as dry.

## 2. The constants before, and why they were not physical

| | Before | Now |
|---|---|---|
| Evaporation coefficient | 0.2 mm/h per kPa | 0.109 (Penman) |
| Wind in the factor | the 10 m wind | the 2 m wind (× 0.748) |
| Sun term | at all hours | while the sun is up |
| Wet | run-maximum film ≥ 0.5 mm | ≥ 0.98 mm |
| Damp | 0.05 mm up to wet | none |

- **0.2 mm/h per kPa was a prior**, chosen when the balance was built
  (2026-10) and never fitted or sourced. A first-principles heat and mass
  transfer calculation (a pavement slab with Chilton–Colburn transfer, at
  15 °C and 1013 hPa) gives 0.15 mm/h per kPa with 0.52 per m/s of the 10 m
  wind, so 0.2 was right to about 30 %; Penman's open-water value is 0.109.
- **0.6 was considered and cannot be physical.** On station inputs it
  repaired the holdout (37.29 mbar at 0.2, 35.36 at 0.6) by drying tracks
  sooner. The heat balance does not allow it. On station inputs, on hours when
  the modelled track is wet and it is not raining, the old formula at 0.2
  evaporates 0.33 mm/h by day and 0.21 by night where the slab's heat balance
  allows 0.16 and 0.04; at 0.6 the latent heat exceeds the absorbed sunlight
  on 88 % of wet daytime hours and needs 420 W/m² at night. A Penman
  combination (radiation and aerodynamic terms, FAO-56 coefficients) over
  about 30,000 station-covered 10-minute steps gives median night rates of
  0.003 to 0.036 mm/h, where the old formula at 0.6 gives 0.09 to 1.07; by day
  nearly all its drying is the radiation term.
- **The sun term was on at night.** `T_air + 10 K · (1 − cloud/100)` warmed
  the track by up to 10 K under a clear night sky. On station inputs that
  dried Fuji 2025-11-01 by morning after heavy rain until 03:00 JST with the
  hygrometer at 97 to 99 % until 08:00: grid cloud of 36 to 78 % between 03:00
  and 06:00 made the track 2 to 6 K warmer than the air in the dark, and both
  sessions, noted "road surface drying; slightly damp", came out dry.
- **Penman's wind factor is of the wind at 2 m.** The archive's wind is at
  10 m (the record reads the station's anemometer as the same), which
  overstated the wind's part of the term by about a third. The
  correction is of form: on station inputs, scaling the wind by 0.75 or 1.5
  changes no exact count by more than one.
- **Wet at 0.5 mm was one tip of the gauge** half-filling a 1 mm store. On
  station inputs a single tip in an hour of no evaporation made a session wet.
  In the pavement literature a water film is counted from the top of the
  texture (WFD = h − MTD); with the store about a texture depth, the store
  full is the only state with a film in that sense.

## 3. The drying study (2026-12-11)

With the hygrometer in the record (station inputs), the old balance labelled
32 of the fit's 168 sessions wet, six of them at dry pace, and lost 1.9 mbar
on the holdout. Four formulations of the drying physics were compared on the
39 known sessions and the holdout, all on station inputs except the first
row:

| Labels from | Fitted | Exact | Dry-or-not | Holdout MAE |
|---|---|---|---|---|
| Old balance, archive inputs (master's labels; station air temperature) | 0 | 20 | 26 | 35.36 |
| Old balance (k_e 0.2, wet at 0.5 mm) | 0 | 29 | 37 | 37.29 |
| The same, k_e 0.6 | 1 | 30 | 35 | 35.36 |
| The same, k_e 0.8 | 1 | 31 | 35 | 34.85 |
| Penman combination, 10-minute, store 0.7 mm | 1 | 31 | 37 | 35.27 |
| The same, store 1.0 mm | 0 | 27 | 36 | not run |
| Pavement slab heat balance + Chilton–Colburn, wet at 0.5 mm | 0 | 30 | 37 | 36.31 |
| The same, wet at 0.9 mm | 1 | 35 | 37 | 34.98 |
| Old balance k_e 0.2, wet at 0.9 mm | 1 | 35 | 37 | not run |
| Store 0.6 mm, 12 h drain to 0.2 mm (NORTRIP), k_e 0.109, 10-minute | 0 | 33 | 36 | 33.98 |
| The same, hour's rain, no sun term at night | 0 | 35 | 39 | 36.00 |
| 10-minute, tips spread back, wet at the store's limit, k_e 0.2 | 0 | 37 | 39 | 35.91 |
| The same, k_e 0.109 | 0 | 37 | 39 | 34.37 |
| Hourly, k_e 0.109, 2 m wind, sun by day, wet at the store's limit | 0 | 37 | 39 | 34.51 |

What the comparison showed:

- **The label score is set by where "wet" starts, not by the drying rate.**
  Every family that moved wet up to the store's limit, or to 0.9 mm, reached
  35 to 37 exact; the old balance with only its wet threshold moved to 0.9 mm
  scored as well as the slab with it (35 / 37), so the slab's gain was the
  threshold's. In the 10-minute reading with wet at the store's limit, k_e
  from 0.1 to 0.2 all give 37 / 39.
- **The label score cannot tell the rate's coefficients apart.** In the
  Penman combination every coefficient moved by ±50 % changed the exact count
  by 2 at most; only the store and the wet threshold moved it more.
- **The holdout cannot rank the formulations.** They span 33.98 to 37.29, and
  each lead rests on a few sessions: two-thirds of the drainage family's
  −1.39 mbar against 35.36 is one session (Tsukuba 2025-10-25 10:59), and its
  sibling that agrees better with the notes (35 / 39) scores 36.00 because
  five borderline labels move it by 2 mbar. k_e 0.109 against 0.2 at 10
  minutes is −1.54 ± 0.56, from seven relabelled sessions with no note and a
  knock-on through the pooled fit; it is not evidence about evaporation.
- **The holdout prefers dry labels.** k_e 0.8 beats 0.6 for that reason; the
  sessions the notes call damp and that ran at dry pace are where notes and
  holdout disagree. That question is section 4.

Why the literature constants were kept: nothing in the data can fit a
coefficient, and the numbers that were fitted did not hold. The store of
0.7 mm scores 31 in sample and 28 leaving one date out; a fitted wet
fraction of the store scores 38 in sample and 35 to 36 leaving one date out;
a fitted drainage time or retention scores below the literature values.
Penman's coefficient, the 2 m wind and a sun that sets have a source and no
knob to turn towards the holdout's preference.

The night rule was kept on physical grounds. The one pair of runs that
differs in it (the drainage family, 36.00 with the rule against 33.98
without) also changed the rain input, and most of the difference was on
Inferno 86 dry sessions at Sodegaura and Fuji whose label did not change; the
two changes could not be separated.

Not built, and why:

- **Drainage** (NORTRIP's store and drain): as good on the holdout, two
  fewer labels right, a new term and a 10-minute step. It is the candidate if
  the film depth itself is ever needed, because its film is believable where
  this one's is not: the built film stands near 1 mm through humid nights
  while cars lap at dry pace. That film is not to be read as a depth.
- **A 10-minute reading of the film**: section 7.

## 4. Why two states

### 4.1 Grip from the cars' own data

**G is a session's cornering level relative to what the same chassis has
shown at the same layout.** No weather label enters it.

- Per lap: the 95th percentile of |lateral acceleration| in the ground frame,
  `V·dψ/dt`, from the GPS Doppler speed and the logger's course rate (25 Hz,
  0.5 s box mean). GPS only, so one sensor chain serves every car.
- Laps: full laps matched to the layout, no implausible fix, no GPS gap over
  1 s, length within 3 % of the cell's median (2,973 laps of 295 sessions).
- Per session: the 75th percentile over its laps, with at least 3 laps.
- Reference: per chassis × layout (the KK-F-V2 counted with the KK-F), the
  90th percentile of the session values, with at least 4 sessions on 2 dates:
  1.19 to 1.29 g on the Inferno 86 and 1.50 to 1.60 g on the formula cars.
- Classes: dry-like G ≥ 0.93, wet-like G < 0.87, between is "greasy". The
  formula cars change to rain tyres in the wet, so their wet G is the rain
  tyre's.

Validation:

- On 97 certainly dry sessions on 41 dates (no film, no rain in 48 h) G has
  median 0.977 and sd 0.024; 2 of 97 are under 0.93 and none under 0.87. Air
  temperature, lap count and hour show no slope.
- On every session with a note (61 on 24 dates: 26 wet, 19 damp, 16 dry),
  noted wet is 0.52 to 0.88 and noted dry 0.95 to 1.05: no overlap. Of the
  19 noted damp, 12 are dry-like, 3 greasy and 4 wet-like.
- Over all 253 sessions with a G (88 dates), G is nearly two-valued: 195
  dry-like, 38 wet-like, 20 between.

The tyre's side is `k_ratio`: the gain K a lap needed (from its measured heat
and clock) over the median of the same car, track and tyre on clean-dry
sessions, as a session median (127 fit sessions on 49 dates; clean-dry sd by
session 0.12).

### 4.2 The film acts as a switch

Run-maximum film against grip, tyre and the notes. The film is the balance
as built, **on station inputs**, as the three-state build of 2026-12-11
computed it (the same balance; only the label rule differs).
The last column counts the 61 noted sessions.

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

- Below 0.8 mm the depth says nothing: the 33 sessions with a film above 0
  and under 0.8 mm have a G median of 0.98, 28 are dry-like, and their
  k_ratio is 1.02 (15 sessions).
- Fitted leaving one date out, the threshold for "not dry-like" is 0.93 to
  0.95 mm on the fit's sessions and 0.86 to 0.94 on all; for the tyre
  (k_ratio under 0.85) 0.82 to 0.90.
- By the clock (station gauge's last tip; pace within 3 % of the car's dry
  reference as dry-like): of sessions the three-state balance called damp,
  23 of 25 ran dry-like 3 or more daylight hours after the last tip, and 6 of
  18 under 3 hours.
- The 13 noted-wet sessions among the 39 have a run-maximum film of 0.98 to
  1.00 mm, 11 of them exactly at the store's limit; the noted-damp ones sit at
  0.3 to 0.99.

The balance works as a switch: the store has just been full and under about
0.1 mm has evaporated since. **By the cars' own telemetry a session runs at
dry grip or at wet grip, and a film below about 0.9 mm predicts neither grip
nor tyre temperature.** This matches the friction literature, which has a
30 to 40 % drop at the first thin film and then a plateau.

### 4.3 The damp class held two populations

On station inputs, the three-state build called 46 of the 253 sessions damp
(28 of the fit's). By G, 32 of the 46 ran dry-like, 2 greasy and 12 wet-like
(fit: 22 and 5). By pace, 29 of 43 damp at roll-out were within 3 % of dry.
About two-thirds of the class ran dry and a third ran wet.

- What separated them before the session (medians): film at roll-out 0.88
  against 0.51 mm, 1 against 7 hours since rain, 6 against 0 mm in the 6 h
  before, humidity 95.5 against 83 %. Cloud, sunshine, wind and air
  temperature did not.
- The wet-running ones are within 2 h of rain, or before 09:00 at 95 %
  humidity or more. A track rained on last night that looks damp at 10:00 is
  dry for the tyre.
- One small group is neither: 5 sessions on 3 dates, all Inferno 86, at dry
  grip with a cooled tyre (k_ratio 0.57 to 0.82; tyre surface 9 to 49 K
  colder than a dry lap of the same heat). Grip does not see them; the tyre
  does. They are too few to be a state.

### 4.4 The damp class carried all of the excess error

On the holdout of the three-state build (station inputs, 34.51 mbar):

| Label | Sessions / dates | Rows | MAE | SD of session bias |
|---|---|---|---|---|
| dry | 88 / 33 | 4,006 | 32.99 | 23.6 |
| damp | 25 / 11 | 1,108 | 41.25 | 39.0 |
| wet | 16 / 7 | 589 | 32.16 | 29.0 |

Damp cost 8.3 mbar over dry on its rows, 1.60 mbar of the pooled figure; wet
cost nothing. No class was biased on average; damp was scatter of both signs,
split by the same switch:

- by film: 0.05 to 0.90 mm, 15 sessions predicted 11.7 mbar too cold; 0.90
  to under 1 mm, 10 sessions 25.2 mbar too hot;
- by clock: under 3 daylight hours since the last tip (or a tip during the
  run), 10 sessions +33.9 mbar; later, 15 sessions −15.2 mbar.

In the committed warm-up table the damp gain was nearly the dry one (FJ 5.27
against 5.31, Inferno 86 10.75 against 11.62), and a damp factor on the gain
fits to 0.99 (estimated): damp was dry, holding wet-running sessions it then
predicted too hot.

### 4.5 Keeping damp: every variant, and why none made a fittable cell

Holdout runs on station inputs, against the three-state build:

| Variant | MAE | Against the build |
|---|---|---|
| Three states as built (damp from 0.05 mm, wet at the store's limit) | 34.51 | 0 |
| Damp from 0.90 mm (three states) | 35.23 | +0.72 ± 0.65 / 0.81 |
| Damp only within 3 daylight hours of the last tip | 34.53 | +0.02 ± 0.65 / 0.82 |
| Damp read as dry | 34.39 | −0.12 ± 0.45 / 0.61 |
| **Two states, wet from 0.98 mm** | **33.76** | **−0.75 ± 0.59 / 0.77** |
| The same, plus wet when the gauge tips during the run | 33.95 | −0.56 ± 0.57 / 0.62 |
| Everything dry | 36.62 | +2.11 ± 1.16 / 1.42 |

- **Damp from 0.90 mm** made a damp bucket of 11 sessions over two cars and
  three circuits; its centre was right and its session biases ran from −47 to
  +117 mbar.
- **Damp by the clock** removed both halves' bias and none of the error: the
  15 moved sessions gained 3.5 mbar, the 10 kept damp lost 3.1, and the
  Inferno 86's dry sessions at Sodegaura lost 2.1.
- **Damp read as wet** was measured before: across 18 earlier runs, 15 of the
  damp sessions scored 42.1 mbar as damp and 71.4 as wet.
- A damp cell is fitted from few days. Sodegaura's was built from the other
  sessions of 2026-08-15; with that date left out it is empty and the
  answer is the dry cell's (estimated).
- On archive inputs (the factorial of section 8), the new balance kept with
  three states scores 37.96 and with two states 35.91.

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

## 5. What the wet state is physically

On a wet road the steady temperature rise per unit heat is **about 0.69 of
the dry one**, the same for the Inferno 86 on road tyres and the formula cars
on rain tyres. **This is an estimate, and it is not built**: the fit keeps
its constants per condition.

- How it was made: an emulator of the calculator on the 41 non-dry held-out
  sessions (station-input labels; 1,697 rows, 15 dates), dry constants and
  dry cells with the pace curve, one factor on the gain fitted leaving one
  date out. It is not a holdout figure.
- Stable: 0.67 to 0.72 over the 15 dates; the wet error is flat from 0.60 to
  0.75. Fitted on the FJ alone 0.694, on the Inferno 86 alone 0.692.
- Between circuits it is less sure: Tsukuba alone wants 0.67 (11 sessions, 6
  dates), Fuji alone 0.80 (5 sessions, one date).
- Of the wet reduction in the steady rise, the lap time carries about 40 %
  (heat fed × 0.79 at the median wet session) and the wet state the other
  60 % (gain × 0.69).
- Independent readings agree in size: k_ratio of 0.67 on wet sessions (12),
  log k_ratio = −1.80 × (1 − G) over 127 sessions; the fitted model's own
  wet K over dry, 0.47 to 0.81 (mean 0.62 over 8 car-corners); the observed
  rise over air 42 to 48 % of dry.
- The Inferno 86 runs the same tyres wet and dry and wants the same factor,
  which points at the road rather than the rain tyre; that rests on four wet
  sessions on three dates.

## 6. What was found not to matter

- **Dew.** On station inputs, over 3,205 track-nights, dew alone never
  reaches 0.05 mm (largest 0.04 mm) and never lasts to 09:00; the slab sits
  0.7 to 1.0 K above the air before dawn. Switching dew off changes no label.
- **Traffic spray.** At NORTRIP's published rate, 10 to 30 cars at these
  lap speeds remove 1 to 4 % of the film in a 20-minute session; applied
  while sessions run it changes 1 of 168 labels (station inputs). At a rate
  that would matter (0.1 to 0.6 mm/h) it lowers agreement with the notes and
  dries sessions noted "Rain" in drizzle the gauge cannot see.
- **A per-lap or per-stint condition.** The film does not move within a
  session: among 47 not-dry sessions the start-to-end change is −0.005 mm in
  the median, and 7 of the 10 sessions that change state during the run
  flicker at the store's limit. The excess error of wet and damp is a
  session-level offset: with each lap's measured heat and clock it is the
  same (damp 41.58, wet 31.73 mbar). Only 6 wet or damp held-out sessions
  have two stints. Reading the film at the start, end or time-mean instead
  of the run maximum scores 31 to 34 of 39 against 37 (station inputs).
- **Film depth as a covariate.** Gain × (1 − c × film) is worse than two
  states, +4.3 ± 2.9 mbar on the non-dry rows (estimated, station-input
  labels); film⁴ +1.8 ± 2.7. A rain clock, gain × (1 − c × e^(−h/1.5 h)),
  is −2.1 ± 2.8: inside the noise, and a new input the driver would have to
  give.
- **More gauges.** On station inputs, the second-, third- and fourth-nearest
  AMeDAS gauge alone score 34, 34 and 28 exact against 37 for the nearest.
  Combinations of gauges reach 39 of 39 only through the two Tsukuba
  2026-04-04 sessions, and fail a cross-validation on the gauges themselves:
  over 10,441 daytime hours, each of 30 gauges predicted by the others, the
  nearest alone is right in 93.57 % of hours and the maximum of two in
  92.58 %. Nearer prefectural gauges scored worse than the AMeDAS gauge in
  use (Tsukuba 10 to 11 of 15 against 13; Sodegaura 2 of 6 at 5.8 and 7.0 km
  against 6). Moving a gauge from 12 km to 3 km is worth about 4 points of
  hourly rain detection. Where one gauge records an hour of rain, a second
  one records none about 24 % of the time even at no distance (fitted on 136
  pairs of Chiba's prefectural gauges): that is the tip and the hour
  boundary, not distance.
- **Lap pace as a label.** Noted wet runs at a median 1.114 of the dry
  record and "pace ≥ 1.08 is wet" is right on 37 of 39 leaving one date out,
  but under #395 pace relabels nothing: a slow driver on a dry day would read
  wet.

## 7. What is open

- **Closed on 2026-12-12: a compound with no wet laps was predicted with
  its dry K in the wet.** The predictors took the compound's K down the
  condition chain (wet, then dry) before the car's K of the condition, so
  where a compound had no wet bucket the dry heating was used, about twice
  the car's wet K on the Inferno 86. The standing holdout on the record
  showed it on one fold (section 8.2: two sessions 201 mbar too high); the
  car's wet K times the compound's multiplier, taken first, brings them to
  24 and 53 mbar. The predictors and the holdout now take the compound's
  own wet K, else the car's fitted wet K times the compound's multiplier,
  else the compound's dry K (docs/tire_model.md §2.11).
- **The look-ahead of the hourly reading.** The record's hourly
  precipitation is the preceding hour's sum (the archive's convention; the
  station's six 10-minute rows are summed the same way), and the run's hours
  include those that end after the run starts (and up to 600 s after it
  ends), so rain that fell after a session can label it. On station inputs
  the footprint is 6 of 253 sessions with a run maximum over 0.05 mm too
  high and one label of the fit's 168: Tsukuba 2026-05-13 14:44, which ended
  at 15:05 JST, ran at 0.986 of dry pace and is wet because of a first tip
  stamped 15:50. A causal reading (the hourly film at the last stamp before
  roll-out, then the station's 10-minute rows with each tip spread back up
  to an hour) removes it and changes no other label of the 168. The station
  rows it needs are built, so it can be built too. Measured on station
  inputs: −0.22 ± 0.21 mbar on the three-state build, and on the two-state
  rule −0.05 ± 0.14 mbar (33.71 against 33.76), within the noise; it is
  left for a change of its own. Its footprint on archive inputs was not
  measured.
- **Rain radar (#518).** No radar archive for the past dates can be had under
  terms a public project can use; JMA's public tiles hold five days, and two
  JMBSC discs (¥13,420) cover 10 of the 12 known dates. The wet threshold was
  validated on a gauge that cannot see drizzle under one 0.5 mm tip (Tsukuba
  2026-04-04 15:42 and 16:05, noted "Rain", have no tip after 14:40), so radar
  labels would need the threshold checked again before use.
- **The shared wet factor** (section 5): not built. Whether 0.69 is the road
  or the FJ's rain tyre cannot be separated on the FJ; whether it holds at
  Suzuka, Sodegaura or Motegi has no wet data; it is fitted on lap-end
  pressures, not inside the per-second fit.
- **The 0.98 mm threshold** rests on three sessions on two dates (Tsukuba
  2025-12-14 12:44, 2026-04-04 15:42 and 16:05) and was chosen after seeing
  which sessions gain. On station inputs any threshold from about 0.96 to
  0.99 moves the same three; 0.9 is estimated to lose (+2.0 ± 3.8 mbar on
  the non-dry rows), although by the tyre alone a split at 0.90 described
  k_ratio as well as any rule. Half of the measured gain is knock-on in the
  fitted constants: take it as probably 0.3 mbar.
- **G as a standing check of the labels.** A session whose label and G
  disagree would go to the owner as a candidate for `condition_overrides.yaml`;
  grip nominates, it relabels nothing. Not built.
- **Not moisture.** The Fuji Inferno 86 is predicted 21 mbar too cold when
  dry (16 sessions, 8 dates; station-input holdout), which was most of what
  had been read as a damp problem at Fuji. Wet stints drift to +18 mbar at
  flying laps 8 to 12 (11 sessions), unexplained.

## 8. Measured

### 8.1 On archive inputs

The two-state rule was first built on the archive alone, before the model
adopted the station record. The research's factorial crossed the label rule
with the weather inputs on the holdout. The harness replaces each session's
air temperature, cloud cover and condition; the archive cells take master's
air temperature and cloud cover, and its emulated master cell scores 36.09
where master scored 36.19 (+0.09 ± 0.17). Labels in the archive cells come
from the study's own run of the balance over the committed archive cache.
The whole factorial is in `docs/weather_sources.md` ("The two changes apart
and together").

| Inputs | Balance | States | MAE | Against master's cell |
|---|---|---|---|---|
| archive | old | 3 (master) | 36.09 | 0 |
| archive | old | 2 | 36.24 | +0.15 ± 0.74 / 0.85 |
| archive | new | 3 | 37.96 | +1.87 ± 0.97 / 1.07 |
| archive | new | 2 | 35.91 | −0.18 ± 0.75 / 0.87 |
| **station** | **new** | **2 (built)** | **33.76** | **−2.33 ± 0.71 / 0.88** |

On archive inputs:

- The two-state rule labels the fit's 168 sessions **dry 143 / wet 25**,
  where master has dry 126 / damp 14 / wet 28.
- It finds **13 of 13** noted-wet sessions and gets **21 of 26** noted
  not-wet sessions right (master 18 of 26).
- On the holdout it scores **35.91 mbar against 36.09** for master's labels,
  −0.18 ± 0.75 by session: **neutral on pressure.**

**Through the built code, on the archive alone**

Everything that reads a condition was rebuilt on the commit that built the
two-state rule on the archive (2026-12-12): the track models, the car
models, the heat tables, the export, the pressure fit and the parity
fixture.

**Labels.** The fit's 168 sessions are dry 143 / wet 25, the same label as
the study's on every session. The lap simulation's lap index (328 sessions)
is dry 278 / wet 46 / unknown 4; before it was dry 248 / damp 18 / wet 50 /
unknown 12.

**The standing holdout** (`lapsim check-pressure-holdout`, both arms; MAE in
mbar).

| | Folds | Sessions | Rows | Calculator | Served |
|---|---|---|---|---|---|
| Before (three states) | 15 | 129 | 5,703 | 36.2 | 36.1 |
| Two states, archive | 16 | 130 | 5,719 | 35.9 | 35.8 |

The folds are drawn per (track, car, condition), so the two runs do not hold
out the same sets together; the two-state run holds out one session more (FJ,
Tsukuba, dry). On the 129 sessions both hold out, the calculator scores 36.19
before and 35.92 after: −0.09 ± 0.58 mbar by session, +0.35 ± 0.84 by date.
**Neutral on pressure, as the study's cell said.**

| Label before → now | Sessions | Before | Now | By session |
|---|---|---|---|---|
| dry → dry | 101 | 35.0 | 35.2 | +0.2 ± 0.6 |
| wet → wet | 21 | 40.3 | 41.5 | +1.0 ± 1.5 |
| damp → dry | 4 | 42.8 | 32.0 | −7.9 ± 5.5 |
| wet → dry | 3 | 44.9 | 35.7 | −8.7 ± 0.9 |

Per car: the FJ 31.1 → 30.0, the Inferno 86 43.2 → 44.0.

**The lap-simulation gates** keep their verdicts. B2, B3, C0, C1, C2, C3,
the pace table, the export and F pass (F: 17 of 17 folds bit for bit, 13,647
rows). B1 fails its path-length row (96.74 % of build laps inside 0.3 %) and
D1 its row on laps with a hole (27 laps hold a discarded window; the chain
gives 12 of them no heat); both rows read the same to the digit before it. What moved:

- B2: 5 layouts have wet laps where 4 had; Tsukuba's is still the only wet
  track (30 wet-basis laps on 3 days).
- D2: the null reaches 15 of 52 same-day cells (14 before) and 7 of 8
  other-day cells (13 of 16): fewer wet days are left to pair. Neither wet
  term meets its entry rule, as before.
- C2 and C3 move in the third digit; the pace table's worst cell is 0.0087
  (0.0089).

### 8.2 On station inputs: what is built

The gain comes with better rain. The same rule on the station record scores
**33.76 mbar (−2.33 ± 0.71)** in the factorial, measured with the station's
rain, temperature, humidity and wind; neither change pays without the other
(`docs/weather_sources.md`). By car against master's cell: FJ −2.00 ± 0.84,
Inferno 86 −2.79 ± 1.23; by circuit Tsukuba −3.71 ± 1.11, and Sodegaura
−1.05, Fuji −0.67 and Suzuka +1.08 inside their noise. These are the
research harness's figures on fixed folds; the standing holdout picks its
folds per (track, car, condition) bucket and redraws them when labels change.

- **Labels through the built code:** the fit's 168 sessions are **dry 146 /
  wet 22**, the factorial's labels. They differ from the archive's on 5
  sessions: 4 archive-wet are station-dry (Tsukuba 2025-10-25 10:09 and
  10:59, films 0.97 and 0.94; Sodegaura 2026-02-07 09:31 and 10:30, the
  "snow flurry" day, film 0) and 1 the reverse (Tsukuba 2025-10-26 14:37).
  The sessions wet under both score 39.5 mbar with archive labels and 30.7
  with station labels.
- **Against the notes:** 13 of 13 noted-wet sessions found, 25 of 26 noted
  not-wet right (the miss is Tsukuba 2025-12-14 12:44, section 4.6), and 13
  of 13 dry right (archive 11, master 6).
- **The lap simulation's** lap index (328 sessions) is dry 290 / wet 34 /
  unknown 4. 14 sessions change from the archive's labels: 13 wet to dry
  (Fuji 2, Motegi 4, Sodegaura 3, Suzuka 1, Tsukuba 3) and 1 dry to wet
  (Tsukuba). The wet sessions are at Tsukuba (22), Fuji (6) and Sodegaura (6).
- With the rain alone replaced in the three-state balance on station inputs,
  the archive's rain labels 26 of 39 exact and 30 dry-or-not where the
  station gauge gives 37 and 39.

**Through the built code, on the circuit's record**

Everything that reads a condition or the air was rebuilt again on the
commit that adopts the record (2026-12-12).

**The standing holdout** (`lapsim check-pressure-holdout`, both arms; MAE in
mbar).

| | Folds | Sessions | Rows | Calculator | Served |
|---|---|---|---|---|---|
| Three states, archive (before) | 15 | 129 | 5,703 | 36.2 | 36.1 |
| Two states, archive | 16 | 130 | 5,719 | 35.9 | 35.8 |
| **Two states, the record (built)** | 16 | 131 | 5,927 | **40.7** | **41.2** |
| The same without two sessions of one fold | | 129 | 5,695 | 34.1 | 34.3 |
| The record, with the K lookup of 2026-12-12 | 16 | 131 | 5,927 | 34.7 | 34.8 |

**The pooled figure is worse, and the cause is the K lookup, not the
weather.** Two sessions of one fold carry it: the Inferno 86 at Tsukuba in
the wet on 2025-10-25 08:08 and 2025-10-26 14:37, 232 rows predicted 201 mbar
too high. On the record they are the only two wet sessions on the A052 (the
two later runs of 2025-10-25 are dry by the gauge, films 0.97 and 0.94), and
the fold holds out both. With no wet K for the compound, the lookup takes the
compound's dry K (about 11 K per g²) before the car's wet K (about 6.7), and
the predicted temperature rise doubles. The shipped predictors looked K up
in the same order (`predict._lookup_compound_k` before `_lookup_k`): a
compound with no wet laps was predicted with its dry K in the wet (the
Inferno 86 on the A050, and the FJ on its DRY compound).

Built on 2026-12-12: the car's wet K times the compound's multiplier is
taken before the compound's dry K, in the predictors and in the holdout
(section 7). On the built lookup the same folds score **34.7 (calculator)
and 34.8 (served)**, and only those two sessions move (194.8 → 23.9 and
202.8 → 53.2 mbar); a scratch run before it was built gave the same rows.
Against the two-state rule on the archive alone, on the 128 sessions both
hold out, that is 35.59 → 33.85: −1.85 ± 0.74 by session, −2.29 ± 1.13 by
date (FJ −0.85 ± 0.40 on 76 sessions, Inferno 86 −3.30 ± 1.72 on 52; wet
on both 39.6 → 30.3 on 19). Gate F is unchanged, row for row.

On the sessions held out both here and on the archive alone (128), the
calculator is 35.59 on the archive and 35.07 on the record: −0.51 ± 1.41
by session. Without the 08:08 session (the other is held out only here) it
is 35.54 and 33.92, **−1.71 ± 0.74 by session and −1.92 ± 1.10 by date**,
the size the factorial gave.

| | Sessions | Archive | Record | By session |
|---|---|---|---|---|
| FJ | 76 | 30.1 | 29.0 | −0.85 ± 0.40 |
| Inferno 86, without the 08:08 session | 51 | 43.6 | 41.2 | −3.00 ± 1.73 |
| dry on both | 109 | 35.1 | 34.3 | −0.74 ± 0.54 |
| wet on both, without the 08:08 session | 18 | 39.4 | 30.7 | −7.6 ± 3.8 |

**The lap-simulation gates** keep their verdicts. B2, B3, C0, C1, C2, C3,
the pace table, the export and F pass (F: 17 of 17 folds bit for bit, 13,647
rows); B1 and D1 fail on the same rows, to the same digits, as before the
two-state rule. What moved from the archive's labels:

- B2: 3 layouts have wet laps (5 on the archive); Tsukuba's is still the
  only wet track (30 wet-basis laps on 3 days; 0.9 m rms from the dry line,
  0.7 on the archive).
- C3: 60 of 80 cells (61 on the archive, 60 before; inside its noise of 2).
- D2: the null reaches 11 of 48 same-day cells (15 of 52) and 15 of 20
  other-day cells (7 of 8). The braking term is nearer on 7 of 10 car-days
  (9 needed) and the wet line on 6 of 8 (7 needed): neither meets its entry
  rule.
