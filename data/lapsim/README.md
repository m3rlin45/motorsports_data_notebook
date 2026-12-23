# Lap simulation data

See [the model](../../docs/tire_model.md) §2.12 and the
[evaluation workflow](../../docs/calculator_evaluation.md). Reports,
raw tiles, fold tracks and caches belong under `workspace/lapsim/`.

## `tracks/`

One file per layout, written by gate B2 (`just tire-lapsim check-driven-line`):
the reference line, the curvature the heat chain reads
(`kappa_heat_1_per_m`), altitude and grade from the logs, the corners, the
pit exit's join (`meta.pit`) and the road's bank (`bank_rad`, `bank_flag`,
`meta.bank`). `<layout>__wet.json` is the line driven on wet days, where a
layout has the laps for one. A track is rebuilt by running the gate; the
tracks from restricted sets of laps stay under `workspace/lapsim/tracks/folds/`.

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

Everything else in a track file comes from the cars' own logs. Nothing
reads this bank or the logged grade: both sims take them from the
[surveys](survey/README.md).

### Attribution: simulated laps

A lap simulated on a surveyed circuit, and anything computed from one (a
pace table, a simulated entry of the tire pressure model), carries the
survey's attribution: GSI's photos and elevation tiles, and at Fuji also
VIRTUAL SHIZUOKA, (c) Shizuoka Prefecture, CC BY 4.0. The text is
`ATTRIBUTION` in `lapsim/sim_export.py`.

## `exports/`

`just tire-lapsim export-entries` solves pace tables on the committed
tracks using the car models fitted on the full dataset. Each
`<raw_car>__<layout>.json` uses the raw car's latest powertrain and
contains the flying lap and out-lap in one-second bins, the fed use, the
supported pace range and the solver assumptions. The numbers are rounded
to seven significant digits. A retrain reads the export as it stands and
computes heat from the bins using the newly fitted force shares.

`index.json` lists the files and records the export's date, commit and
dataset size. It carries the surveys' attribution in Japanese and
English.

## `cars/`

`just tire-lapsim export-entries` writes the full fit and exports
together. The KK-F family includes KK-F-V2 as a powertrain.
`CarModel.load` reads the sorted, seven-significant-digit JSON.
Rebuilding from a rounded model can move a sample across a bin.
Never edit these files by hand.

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

Seven course and pit surveys feed map assets. See [survey conventions,
rebuild commands and credits](survey/README.md). Fuji uses processed
VIRTUAL SHIZUOKA 2019 LiDAR, Shizuoka Prefecture (静岡県), CC BY 4.0.
Okayama uses edited Okayama iBox orthophotos, Okayama Prefecture,
CC BY 4.0, and GSI heights. OpenStreetMap contributors (ODbL) provided
search seeds. Sodegaura, Suzuka, Motegi, Tsukuba and Sugo use processed GSI
photos and elevation tiles (出典：国土地理院ウェブサイト, 加工して作成).
Retain each survey's full attribution on derived outputs.
