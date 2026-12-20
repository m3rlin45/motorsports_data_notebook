# Lap simulation data

What the lap simulation (`src/motorsports_data_notebook/tire_model/lapsim/`,
`docs/tire_model.md` §2.12) produces that other code is built from. The
gates' reports and caches are not here: they go to `workspace/lapsim/`.
`exports/` (the simulated laps the pressure model's simulated entries are
made from) and `cars/` (the car models they are made from) are written
together by `just tire-lapsim export-entries` (`lapsim/sim_export.py`).

## `tracks/`

One file per layout, written by gate B2 (`just tire-lapsim check-track-truth`):
the reference line, the curvature the heat chain reads
(`kappa_heat_1_per_m`), altitude and grade from the logs, the corners, the
pit exit's join (`meta.pit`) and the road's bank (`bank_rad`, `bank_flag`,
`meta.bank`). `<layout>__wet.json` is the line driven on wet days, where a
layout has the laps for one. A track is rebuilt by running the gate; the
tracks of gate B3's folds (built from some cars' laps only) are caches and
stay in `workspace/lapsim/tracks/folds/`.

| file | layout |
|---|---|
| `fuji_gp.json` | Fuji Speedway, Grand Prix course |
| `motegi_full.json` | Mobility Resort Motegi, road course |
| `sodegaura.json` | Sodegaura Forest Raceway |
| `suzuka_full.json` | Suzuka Circuit, full course |
| `tsukuba_2000.json` | Tsukuba Circuit, Course 2000 |
| `tsukuba_2000__wet.json` | the same, the line driven in the wet |

### Attribution: the road's bank

The bank (the cross-slope of the road at each node of a track) is derived
from the elevation tiles of the Geospatial Information Authority of Japan
(GSI): the 5 m elevation model, read across the driven line and processed
into an angle (`lapsim/bank.py`, `lapsim/dem.py`).

- 出典：国土地理院ウェブサイト（地理院タイル：https://maps.gsi.go.jp/development/ichiran.html）
- 「地理院タイル（標高タイル（基盤地図情報数値標高モデル））を加工して作成」
- Source: GSI Tiles (elevation tiles, Fundamental Geospatial Data digital
  elevation model), Geospatial Information Authority of Japan; processed by
  this project. The tiles themselves are not redistributed here.

Everything else in a track file comes from the cars' own logs. A lap
simulated on these tracks, and anything computed from one (a pace table, a
simulated entry of the tire pressure model), carries the bank in it and
the same attribution.

## `exports/`

`just tire-lapsim export-entries` solves pace tables on the committed
tracks using the car models fitted on the full dataset. Each
`<raw_car>__<layout>.json` uses the raw car's latest powertrain and
contains the flying lap and out-lap in one-second bins, the fed use, the
supported pace range and the solver assumptions. The numbers are rounded
to seven significant digits. A retrain reads the export as it stands and
computes heat from the bins using the newly fitted force shares.

`index.json` lists the files and records the export's date, commit and
dataset size. It carries the Japanese and English GSI attribution for
the processed elevation tiles used to bank the tracks.

## `cars/`

One file per car, `<car>.json` (`Inferno_86.json`, `KK-F.json`,
`KK-SII.json`), written by `just tire-lapsim export-entries` in the same
run as `exports/`: the car model every export of the car's raw cars is
solved with (the car fitted on all its laps, with its
cornering limit, the driver's braking use, the typical use and the logged
ranges of use put on it). A car here is a family: the KK-F-V2 is a
powertrain of the KK-F, so `KK-F.json` holds both and an export names the
powertrain it is solved for (`assumes.powertrain`). The files are not
edited by hand: a change to the car fit lands by running the command
again, and a retrain shows as a diff of these files. Numbers are to 7
significant digits, as the export's, and keys are sorted.
`CarModel.load` (`lapsim/car.py`) reads a file; nothing else reads them
yet. Solved again from its file (`pace.build_table`), a car gives its
exports again within the rounding: the lap time at the fed use the same
to 0.0001 s on every export, and about 2 % of the binned numbers moved,
most in the last digit and a few bins by up to 0.003 (m/s or g), as any
change of one part in 10⁷ to the car moves them (a sample falls into the
next one-second bin).

| key | what it holds |
|---|---|
| `car`, `raw_car` | the car (the family; the two are the same here) |
| `mass_kg` | the mass with the driver, where one is published |
| `grip` | the limits: `mu_y` (cornering, as the solver takes it; set to the limit), `mu_y_limit`, `mu_b` (braking), `brake_ellipse`, `onset_s`, `drive_share` |
| `power` | `c_drag`, `k_corner_drag`, `rho_ref`, `engines` (per powertrain: specific power, curve, gears, shift point and time), `default_engine` (the latest powertrain), its `p_specific`, the pooled `a_ft_by_v` and the day-to-day spread `day_sd` |
| `wet` | `grip_scale`, the wet laps' grip as a share of the dry |
| `driver` | how the car is driven apart from its limits: `brake_use`, `brake_use_ellipse`, `use_ref` (the typical use) |
| `support` | the speed ranges the sample tables cover |
| `ref_u` | per layout, the use of the day's best laps |
| `meta` | the fit's workings: the limit (`limit`, `mu_y_apex_table`, `braking_best`), the typical use (`use_ref`), the logged ranges of use per layout (`use_range`, `use_range_wet`: an export's support), what it was `fitted_from`, and where each number came from |
| `made` | the export run it belongs to: `at_utc`, `commit`, `dataset_sessions`, the same as `exports/index.json`'s and every export file's |
| `exports` | the export files solved with this car |

`index.json` lists the files (per car its raw cars and exports), with the
run's `made` and GSI's attribution (above: a car's limit and use are read
on the banked tracks). It is the cars' own: the export's index is what a
retrain reads, and it is not changed by the cars.

Gate C2 (`check-car-fit`) writes its own car files to
`workspace/lapsim/cars/`; those are the gate's (each car fitted for that
gate's report) and are not these.

## `survey/`

Two circuits surveyed from public open data. Fuji Speedway's GP course and
pit lane as surveyed from the air (#251):
`fuji_gp.csv` and `fuji_gp_pit.csv`, one row per metre of a reference line
with the asphalt's edges, the track limits, kerbs, height, grade and bank.
Written by `just tire-lapsim survey-fuji`; not edited by hand. Derived from
VIRTUAL SHIZUOKA 2019 LiDAR, Shizuoka Prefecture (静岡県), CC BY 4.0,
processed. Okayama International Circuit's full course and pit lane
(#558): `okayama_gp.csv` and `okayama_gp_pit.csv`, the same formats,
written by `just tire-lapsim survey-okayama`; edges from the Okayama iBox orthophoto (Okayama
Prefecture, CC BY 4.0, edited), heights from GSI's elevation tiles
(出典：国土地理院ウェブサイト, 加工して作成); OpenStreetMap only seeds the search.
The columns, the full attribution and the rules for working on them are in
[`survey/README.md`](survey/README.md).
