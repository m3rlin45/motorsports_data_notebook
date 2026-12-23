# Circuit surveys (`data/lapsim/survey/`)

Circuit surveys from public open data, in one table format (format
3, read by `lapsim/survey_path.py`'s `SurveyTrack.load()`):

| table | circuit | built by | sources | heights | edges |
|---|---|---|---|---|---|
| `fuji_gp.csv` (and `fuji_gp_pit.csv`) | Fuji Speedway, GP course | `just tire-lapsim survey-fuji` (`lapsim/survey.py`) | VIRTUAL SHIZUOKA 2019 LiDAR (Shizuoka Prefecture) | the LiDAR's ground points | the points' return intensity |
| `okayama_gp.csv` (and `okayama_gp_pit.csv`) | Okayama International Circuit, full course | `just tire-lapsim survey-okayama` (`lapsim/survey_okayama.py`) | Okayama iBox orthophoto and ground model (Okayama Prefecture); GSI's elevation tiles | GSI's 1 m model | the orthophoto's colour |
| `sodegaura.csv` and `sodegaura_pit.csv` | Sodegaura Forest Raceway, full course and pit lane | `lapsim/survey_sodegaura.py` and `survey_sodegaura_pit.py` | GSI June 2024 seamless aerial imagery and GSI DEM1A | GSI's 1 m model | the aerial imagery's colour |
| `suzuka_full.csv` and `suzuka_full_pit.csv` | Suzuka Circuit, full car course and pit lane | `lapsim/survey_suzuka.py` and `survey_suzuka_pit.py` | GSI Oct–Dec 2023 imagery, GSI DEM5A and B2 GPS | 5 m grid, GPS profile on raised spans | image contrast and fitted gaps |
| `motegi_full.csv` and `motegi_full_pit.csv` | Mobility Resort Motegi, road course and pit lane | `lapsim/survey_motegi.py` and `survey_motegi_pit.py` | GSI May–July 2022 imagery and DEM5A | 5 m grid with fitted underpasses | image contrast and fitted gaps |
| `tsukuba_2000.csv` and `tsukuba_2000_pit.csv` | Tsukuba Course 2000, four-wheel course and pit lane | `lapsim/survey_tsukuba.py` and `survey_tsukuba_pit.py` | GSI May 2021 imagery and DEM5A | 5 m grid | image contrast and fitted gaps |
| `autopolis.csv` and `autopolis_pit.csv` | Autopolis International Racing Course and pit lane | `lapsim/survey_autopolis.py` and `survey_autopolis_pit.py` | GSI May 2021 imagery and Forestry Agency 2016 LiDAR | ground points on a 0.5 m grid with fitted crossings | photo markings, verges and fitted gaps |
| `sugo.csv` and `sugo_pit.csv` | Sportsland SUGO, four-wheel course and pit lane | `lapsim/survey_sugo.py` and `survey_sugo_pit.py` | GSI July 2022 imagery and DEM1A | 1 m grid | image contrast and fitted gaps |

## Working on the surveys

Run the relevant builder from the repository root. Build the track before
its pit lane. Regenerate both maps with terrain after any table change.
Keep generated tables and assets reproducible byte for byte. Never
edit them by hand. Leave raw inputs under `workspace/lapsim/`. Preserve
source and processing credits in headers, assets, figures and exports.

Use `survey-build` for a complete local asset build, for example:

~~~sh
just tire-lapsim survey-build sugo --offline
just tire-lapsim survey-build sugo --from-source --terrain --offline
~~~

The first command builds both maps from the committed course and pit
surveys. The second rebuilds both survey tables before building the maps,
including the terrain. The layout is the table's stem, such as `fuji_gp`
or `suzuka_full`. Omit `--offline` to fetch missing source tiles. The
source cache is the same one used by the individual builders described
below. Cache and report locations follow the global `--workspace` option.
The global `--tracks-dir` option selects the B2 seeds used by the
applicable source builders.

The default output is `workspace/lapsim/survey-build/LAYOUT/`, with the
2D `LAYOUT.json` and `3d/LAYOUT.json`. With `--terrain` it includes
`3d/LAYOUT_terrain.npz`, and with `--from-source` it includes the CSV
pair and Fuji's surface residual grids. Use `--out-dir PATH` to choose
another directory. The build preserves the committed tables and assets by
default. It reports the source checks (where provided) and the 2D and 3D
checks together in `workspace/lapsim/reports/SB_survey_build_LAYOUT.md`.
The individual commands below are also available.

Column definitions, precision, flags and reference systems belong in the
CSV headers. Keep readers NumPy-only for Pyodide. SciPy belongs in the
builders. Label laps shifted with `fit_to_outline` as aligned to the survey.

## Format 3 and coordinate conventions

Each track has a smooth reference fitted to the measured center, with
about one station per metre. `s_m` increases along the route. Wrap from
last station to first without duplicating the first. Lap length equals
station count times spacing. Pit tables (`*_pit.csv`) are open, each
with its own s. The header states the plane and direction. Suzuka
crosses itself, lower road first.

- **Signs.** `kappa_1_per_m` is positive in a **right** turn (the lap
  simulation's sign) and `heading_rad` mathematical (counter-clockwise from
  east, unwrapped); `bank_rad` and `cross_slope` are positive where the
  **left** side is higher; `grade` is positive uphill, `kappa_v_1_per_m`
  positive in a sag; `centre_m` and the blend lines are offsets positive to
  the left; `left_m`, `right_m`, the limits, kerbs and islands are distances
  outward from the reference line.
- **Between two stations** the reference line is a clothoid (curvature
  linear in `s`) that the stations' heading and curvature agree with
  (`SurveyTrack.reference(s)`), and the road across a station is a plane,
  height `z_m + d·tan(bank_rad)`.

### The circuit files: `<layout_id>.npz`

`lapsim/circuit.py` reads a circuit from one file per layout, which
`survey-map` writes from the table (`survey_path.write_circuit`). A line is
its offset `d` from the reference line at every station.

- `surface` has one row per station: curvature, grade, vertical curvature,
  the tangent of the bank, the limits to the left and right (m), and the
  change per meter of the curvature and of that tangent. Signs are the
  table's.
- `gps` has latitude, longitude and height at each station as `a + b·d`.
- `ds` is the stations' spacing in the map plane and `scale` the ground
  meters per meter of it, 7 to 10 parts in 100,000 over 1.
- `along` gives the curvature, grade, vertical curvature, bank and distance
  to each limit under a line, `at` the same at any point, and `to_circuit`
  and `to_gps` go between GPS and `(s, d)`. A distance to a limit is
  negative when over it.

Preserve the physical edge at the inner side of the paint, kerb or verge.
A blend line inside an opening is a marking (`*_blend_m`, `*_open`).
`width_m` includes the merge area. `width_lines_m` measures between lines.
Keep fitted gaps visible in `*_bridged` and weak observations in
`*_edge_weak` where provided.

| `*_limit_type` | Distance in `*_limit_m` |
|---|---|
| `paint` | Edge plus `*_paint_m`, measured where possible or assumed 0.26 m |
| `kerb` | Kerb's outer side (`*_kerb_m`) |
| `island` | Outside of edge paint, excluding the island (`*_island_m`) |
| `merge` | Physical asphalt edge plus paint beyond the blend line |
| `mouth` | Taper closing the opening without paint |

`*_limit_assumed` flags assumed paint and mouth closures. These limits
describe the survey date. They do not establish current racing rules.
Subtract the corresponding `left_m` or `right_m` from a kerb distance
for its footprint including any painted margin. A blank is unknown.

Pit `track_s_m` is the nearest track station. Use `join_track_s_m` with
`left_join` or `right_join` for shared edges. The side names refer to
the pit lane in the direction of travel. Where available, `working_lane`
includes the apron, `lane_line_m` separates it from the fast lane,
`left_wall` or `right_wall` marks the pit wall and `line_s_m` / `line_kind` describe
transverse markings. Unidentified marks cannot establish speed limits.

## Fuji GP: `fuji_gp.csv`, `fuji_gp_pit.csv`

~~~sh
just tire-lapsim survey-fuji
just tire-lapsim survey-map fuji_gp
just tire-lapsim survey-map-3d fuji_gp --terrain
~~~

JGD2011 VIII (EPSG:6676). The 2019 dataset was flown here on
2020-01-04/05. No lap logs enter the survey. Cache 16 sheets under
`workspace/lapsim/vshizuoka/` (2.1 GB compressed, about 5 GB unpacked).
Inspect `figures/` there and `workspace/lapsim/reports/SV_survey_fuji.md`.

- Locate asphalt at the half-rise of LiDAR intensity. Fit piecewise
  quadratic curvature, downweighting openings and bridges. At openings
  carry the ordinary width through for the center fit. Close the right
  edge across each mouth with a 1 in 4 taper from the island tip.
  Right s 1564–1578 m varies ±0.3 m with seed (`*_uncertain_m`).
- Level flight strips before measuring sections. Exclude paint, kerbs,
  one metre inside each edge and asphalt beyond the blend. Retain the
  ground model's long-range datum and `cross_rms_m`. Fit piecewise
  parabolic height and piecewise linear bank. Height spans 544.3–581.3 m.
- Recompute `photo_shift` each build and translate the photo origin
  before all reads (#572). The original lay 0.48 m west and 0.08 m
  south. Require residual offset below 0.1 m. Keep nearest-pixel reads.
- Require red beyond the edge. The last red pixel over ±5 stations plus
  half a bin tends to overestimate width. `*_kerb_kind` and heights
  `*_kerb_mid_m`, `*_kerb_top_m`, `*_kerb_beyond_m` use 10 m pieces
  relative to adjacent asphalt, with the low point up to 0.8 m beyond.
  At Dunlop the 1.55–1.65 m footprint reaches a verge beyond 1.3 m of
  paint. The top reads +6.9 cm against +3.4 cm (#627, accepted miss).
- The 747 m pit follows the island lines and wall on the left and
  guardrail line or garage frontage on the right. Bridge the garage
  passage. The inward step near s 645 m is real. At narrow mouths fit
  across 4 m including track asphalt. Join heights agree within 1 cm.
  See [Fuji checks and exceptions][fuji].

### The surface off the plane: `*_residual.npz` (optional)

`survey-fuji` writes track and pit grids beside their CSVs.
`SurveyTrack.load()` sets `residuals` to None if absent. All readers
must support the plane alone.

- **What a cell is.** Row `i` is station `i` of the table: the metre
  centred on it, so the rows wrap on the closed track. Column `j` is
  `d = d0_m + j·dd_m`, 0.5 m wide, positive left. The axis is uniform:
  −13.0 to +12.5 m on the track (the widest limits, kerbs, islands and
  merge areas) and −10.5 to +8.0 m on the pit lane.
- **What a cell holds.**
  - `residual_mm` (int16): the median height of the ground points in the
    cell above the plane `z_m + d·tan(bank_rad)` at the point's own
    `(s, d)`. The empty marker is −32768. A cell is empty off
    the surface (beyond the outermost limit, kerb or island) or with fewer
    than 5 points.
  - `count` (uint8, capped at 255) and `spread_mm` (uint8: the points'
    1.4826·MAD about the median).
  - `kind` (uint8, by the cell's centre): 0 asphalt, 1 painted line,
    2 raised kerb, 3 flat kerb, 4 painted island, 5 merge area (beyond a
    pit lane's blend line), 255 off the surface.
  - `meta`: UTF-8 JSON with the format (`motorsports_data_notebook.survey_residual/1`),
    the axis, the plane's and the cell's definitions, the noise figures
    and the attribution.

- **Reading it.** Use `SurveyTrack.residual(s, d)` (bilinear between
  cells' centres, renormalised over the cells that have a value; NaN off
  the grid, in an empty cell or with no grid). `track.residuals` is the grid (`ResidualGrid`: `d`,
  `kind_mask("asphalt")`, `meta`). `survey_path.read_residual(path)` reads
  a file on its own (numpy, no pickles).

Split-half precision of the median is 1.6 mm on the track and 2.3 mm
in the pit. Treat features smaller than a cell or roughly 5 mm high
with caution. See [levelling and residual checks][residual].

### Attribution: VIRTUAL SHIZUOKA

The table is derived from Shizuoka Prefecture's open point cloud data
(静岡県, VIRTUAL SHIZUOKA 静岡県 富士山南東部・伊豆東部 点群データ, 2019
airborne laser survey: the `Ground` LAS tiles and the 0.5 m `Grid`
model; the 0.2 m `Ortho` images for the kerbs and the figures), published at
https://www.geospatial.jp/ckan/dataset/shizuoka-2019-pointcloud and
https://registry.opendata.aws/virtual_shizuoka/ under a dual licence,
CC BY 4.0 or ODbL. This project uses it under **CC BY 4.0**
(https://creativecommons.org/licenses/by/4.0/):

- Source: VIRTUAL SHIZUOKA 静岡県 富士山南東部・伊豆東部 点群データ,
  © Shizuoka Prefecture (静岡県), CC BY 4.0.
- Changed: the asphalt edges, centre line and a smooth reference line,
  width, track limits, cross-slope, bank, elevation, grade, painted-line
  width, kerbs and their heights were derived from it by this project
  (`lapsim/survey.py`), and the ground points' heights off the
  per-station plane gridded (`lapsim/survey_residual.py`, the
  `*_residual.npz`, whose `meta` carries this attribution). The tiles
  themselves are not redistributed here.

The search was seeded with OpenStreetMap way 148622740 (version 9), and
the pit lane's with way 148621414 ("Pit lane", version 8), © OpenStreetMap
contributors, ODbL. The seed only says where to look: every coordinate in
the tables comes from the LiDAR, none from OSM.
Anything shipped that carries the table's numbers carries this
attribution.

Use these map credits with the processed assets.

- Track outline: VIRTUAL SHIZUOKA 2019 LiDAR (c) Shizuoka Prefecture, CC BY 4.0, processed
- Track and terrain: VIRTUAL SHIZUOKA 2019 LiDAR (c) Shizuoka Prefecture, CC BY 4.0, processed
- Terrain: VIRTUAL SHIZUOKA 2019 LiDAR ground model (c) Shizuoka Prefecture, CC BY 4.0, processed

## Okayama International Circuit: `okayama_gp.csv`

~~~sh
just tire-lapsim survey-okayama
just tire-lapsim survey-map okayama_gp
just tire-lapsim survey-map-3d okayama_gp --terrain
~~~

Use JGD2011 V (EPSG:6673), the full four-wheel course and the painted
control line in front of the tower. Exclude the motorcycle chicane.
Cache `workspace/lapsim/okayama_ibox/` (590 MB compressed, 1.5 GB
unpacked). Inspect its `figures/` and `workspace/lapsim/reports/SVO_survey_okayama.md`.

- Read edges and alternating kerb blocks from the 0.25 m photo.
  The 22 outer footprints now include the white end tapers and painted
  margins visible in iBox and confirmed where clear in registered GSI.
  At right s 2235–2291 m and left s 3312–3406 m the alternating blocks
  adjoin a continuous outer red band, with combined widths up to
  1.85 m. At right s 2314–2327 m keep only the portion meeting the
  course edge, and at Mike Knight use the kerb's taper beside the pit
  separator. Map widths retain the traced station values and appear
  on the extended road plane in 3D.
- Acquisition date is unknown and absolute registration uncertain by
  about 0.5 m. Use GSI's 1 m DEM on the 2024 datum for heights. The
  iBox check grid (geoid 2011, 0.1 m rounding) is 0.28 m higher,
  only 0.18 m explained by the datum change. Keep its undocumented flag.
- Leave measured paint width, kerb kind and heights, seed uncertainty
  and surface residuals unavailable. Assume 0.26 m paint. At the right
  junction between the kerbs ending near s 2291 m and starting
  near s 2314 m, the road edge follows the paint across the mouth.
  The adjacent kerb's continuation on the joining road is separated
  from the course by asphalt. No sector paint was resolved near
  962 or 2520 m.
- The line is 3,695.3 m against 3,703 m published. See [source checks
  and bridged intervals][okayama]. Preserve the original comparison
  lists. Neither the height tolerance nor every kerb test was blind.

The photo audit measures the first half-rise of local contrast on
both edges along the entire lap. On the native iBox photo, 3,686
(left) and 3,657 (right) of 3,695 stations have usable contrast;
signed median offsets are +0.002 and −0.012 m, and absolute P90
offsets are 0.058 and 0.067 m. The coarser aligned GSI photo has
signed medians −0.166 and −0.175 m and absolute P90 0.292 and
0.280 m. The largest iBox deviations are at the intended pit
mouth. Retain the iBox inner asphalt edges. Across 240 five-metre
sections of 19 ordinary kerbs, the absolute median/P90 distances
from the fitted iBox white outer transition fall from 0.155/0.259 m
to 0.026/0.068 m. This measures same-image agreement. The two
adjoining red margins and detached joining-road kerb require
visual interpretation, and are excluded from that statistic.
The source gate retains its original red-block comparison and
reports the footprint spans and widths separately.

Reproduce the full-lap and pit overlays, edge offsets and five-metre
kerb comparisons with Noto Sans CJK JP installed (`fonts-noto-cjk`
on Debian). Save the unrefined table before rebuilding if comparing
with the previous widths.

~~~sh
sl cat -r e86a0f010a31 data/lapsim/survey/okayama_gp.csv > /tmp/okayama_before.csv
uv run --extra app --extra tire-etl --extra tire-model python \
  scripts/survey_okayama_audit.py --offline \
  --before /tmp/okayama_before.csv \
  --out workspace/lapsim/okayama-audit
~~~

The imagery cache and its alignment procedure are described in
[Okayama photo comparison](../../../docs/okayama_registration.md).
Omit `--before` to inspect the current table and its two photo overlays.

### The pit lane: `okayama_gp_pit.csv`

The 725.2 m open lane has 726 stations. At track s 3015–3067 m the
left edge shares the dashed separator even through faded paint.
The track stays full width with no opening. Mike Knight's kerb
at 3067–3107 m belongs to the track. At the exit the pit joins the
track at s 79.1–91.3 m, where the mouth closes across the lane.
Exclude pavement beyond the right line. The right-side opening spans
72–159 m. Bridge the blend line under the footbridge and follow it
to the transverse stripe at s 152 m. The taper shares the track
edge from the first intersecting pit section. Narrow ends share
track height samples. The join planes agree within 0.90 cm.
Minimum distances to the track edge outside the joins and to
Mike Knight's kerb over the original test interval are +0.04 m and
+0.47 m (formerly −0.13 m and −0.22 m). Over the full refined kerb
footprint the minimum clearance is +0.37 m. The first eight center
stations map to neither surface and the final six to track.

In the working area (pit s 358–643 m) the right edge can wander 5 m
near the booth and 4 m at the tower. Keep the #737 garage-shadow
correction at 585–602 m with a bridge at 586–590 m. The broader
Sodegaura trial worsened pit edges. `left_wall` includes false marks
at s 198 and 653–711 m. The six crossings have no confirmed control
or speed labels. See [pit joins, gaps and trial measurements][pit].

### Accepted misses

`KNOWN_MISSES` in the two builders records the owner's accepted bounds.
Report each as a known miss, keep the original threshold and fail for
any new miss or worsening outside report rounding. A resolved miss can
leave the list. Besides Fuji's Dunlop reading, Okayama has three.

| Test | Exception |
|---|---|
| Width | Median 11.57 m inside paint vs drawing 12–15 m. Accepted P5 ≥11.43 m and P95 ≤15 m. |
| Red-block detector | All 22 found. Right ends near 1259, 2305 and 3073 m miss by 4.5, 6.8 and 5.8 m against 3 m. |
| Pit crossings | At 1 m tolerance, 3300 m missed and 3301.8 m extra. |

### Attribution: Okayama iBox, GSI, OpenStreetMap

- **Okayama iBox**: おかやまインフラボックス（おかやまiボックス） / Okayama
  Infrastructure Box (Okayama iBox), Okayama Prefecture (岡山県), the
  0.5 m ground model (05mcsv) and the orthophoto,
  https://i-box.pref.okayama.jp/datasets/251, licensed **CC BY 4.0**
  (https://creativecommons.org/licenses/by/4.0/; terms:
  https://i-box.pref.okayama.jp/pages/terms). **Edited**: the edges, the
  centre line and reference line, width, limits and kerbs were derived from
  the photo by this project, the ground model used only as a check. The
  tiles are not redistributed here.
- **GSI**: 出典：国土地理院ウェブサイト
  (https://maps.gsi.go.jp/development/ichiran.html);
  地理院タイル（標高タイル（基盤地図情報数値標高モデル））を加工して作成 (the
  heights, grade, cross-slope and bank).
- **OpenStreetMap**: way 177330893 (version 7) for the track and way
  267173063 (version 8) for the pit lane, © OpenStreetMap contributors,
  ODbL, seed the search only. **No OSM coordinate is in either table**:
  every coordinate comes from the photo.

The table's first line carries this attribution; anything shipped from it
carries it too.

Okayama's assets (`okayama_gp.json`, `3d/okayama_gp.json`,
`3d/okayama_gp_terrain.npz`) are made from `okayama_gp.csv` in plane
rectangular V and carry its attribution (Okayama iBox, GSI, the OSM seed) in
their `attribution` field; every figure drawn from them shows "Track
outline: Okayama iBox (c) Okayama Prefecture (岡山県), CC BY 4.0, processed;
heights: 出典：国土地理院ウェブサイト,
地理院タイル（標高タイル（基盤地図情報数値標高モデル））を加工して作成" (in
3D "Track: ...", and "Terrain: 出典：国土地理院ウェブサイト, ...を加工して作成"),
one source to a line.

## GSI photography and kerbs

For the next five circuits keep the table's processed image and height
credit in all derived assets.

出典：国土地理院ウェブサイト (https://maps.gsi.go.jp/development/ichiran.html)
地理院タイル（全国最新写真（シームレス）、標高タイル（基盤地図情報数値標高モデル））を加工して作成

`survey_kerbs.py` samples both asphalt edges at 0.25 m along and
0.10 m across, interpolating roughly half-metre imagery. Display kerbs
on the extended road plane. Leave type, profile, height and actual paint
width unknown. Keep `*_limit_assumed`. The [detector checks][kerbs]
measure image agreement, with no independent ground truth.

- Suzuka uses repeating green-channel brightness out to half strength.
  Sodegaura uses longer blocks. Motegi restricts the search to visually
  selected runs and interpolates gaps up to 22 m.
- Tsukuba uses wide bright bands and red-channel contrast with ≥60%
  usable samples. Treat all 13 strips as low confidence. Near station
  476 m the same underlying photo processed differently changes the
  fitted width up to 0.67 m.
- Sugo uses repeating changes in green-channel brightness between
  stations 250 and 2980 m. Exclude the grid and pit-entry chevrons.
  Supplement the detector with outer-boundary picks in plane X at T1,
  the T2 and T4 exits, T5, T6 and the final bend. The picked strips
  include tapered tips and the double-width sections of the exit kerbs.
  Preserve the break at the motorcycle diversion. The survey resolves
  13 strips on each side.

Build each GSI pair with its module suffix and layout. The example
builds Sodegaura. For Sugo set both variables to `sugo`. For the others
use `suzuka` / `suzuka_full`, `motegi` / `motegi_full` or `tsukuba` /
`tsukuba_2000`. Motegi and Tsukuba also use plane IX. Source tiles stay in
`workspace/lapsim/<suffix>/`. Add `--offline` to reuse cached tiles.

```sh
suffix=sodegaura
layout=sodegaura
uv run --extra tire-etl --extra tire-model --extra app python -m \
  "motorsports_data_notebook.tire_model.lapsim.survey_${suffix}"
uv run --extra tire-etl --extra tire-model --extra app python -m \
  "motorsports_data_notebook.tire_model.lapsim.survey_${suffix}_pit"
just tire-lapsim survey-map "$layout"
just tire-lapsim survey-map-3d "$layout" --terrain
```

### Fit a visible bright kerb band on any circuit

Select the circuit, side in the direction of travel, start and end
stations in metres on the survey reference line (end exclusive), and
an approximate band width. The input is the same source cache as the
aerial viewer, with its default photo and the same georeferencing.

~~~sh
uv run --extra app --extra tire-etl --extra tire-model \
    python scripts/survey_kerb_widths.py okayama_gp left 300 320 1.05 --offline
uv run --extra app --extra tire-etl --extra tire-model \
    python scripts/survey_kerb_widths.py sugo right 775 820 1.9 --source raw --offline
~~~

`--section-m` changes the default 5 m fitting interval. Use `--source`
to choose a photo layer from the viewer, `--table` for a different survey
CSV and `--cache` for a different circuit source cache. The SUGO
historical batch command below retains its original station-index
convention for reproducibility.

The fit samples along each section every 0.10 m and across the edge
at 0.05 m intervals. The profile is the 90th percentile of grey
brightness along the section. An error-function fit estimates the
inner and outer half-height transitions together. Both are signed
distances outward from the survey edge, and the width is their
difference. The table width is the median kerb distance beyond the
edge over the section, or `unknown` if the table lacks that measurement.

Inspect the photo to establish that the fitted bright band corresponds
to the kerb. The reported grid spacing, blur, residual and contrast
indicate measurement limitations. `bound` means at least one fitted
parameter reached its constraint, `no-bright-band` means the fitted
band is no brighter than its surroundings, and `under-two-pixels`
flags a width less than twice the photo grid spacing. Fine sampling
and a precise numeric fit do not recover detail below the native photo
resolution. The command reports the measurements for review and leaves
the survey tables as they are.

## Sodegaura Forest Raceway: `sodegaura.csv`

The closed main course in JGD2011 plane rectangular IX (EPSG:6677).
The [GSI seamless imagery](https://maps.gsi.go.jp/development/ichiran.html)
is served at zoom 18, about 0.49 m per pixel locally. GSI's
[photo metadata](https://maps.gsi.go.jp/xyz/seamlessphoto_spec/11/1820/808.geojson)
dates the area to June 2024. The builder projects the imagery onto a
0.5 m raster. GSI DEM1A (`dem1a_png`, zoom 17) supplies all cross-sections
on the 1 m source elevation grid. Its absolute alignment with the photo
has yet to be independently measured.

- **Geometry.** 2,430 stations about 1 m apart, 2,429.51 m total.
  The edge-to-edge width is 13.85–17.34 m (5th–95th percentile
  14.07–17.25 m). The [operator](https://sodegaura-forest-raceway.com/course/index.html)
  publishes 2,436 m and nominal widths of 15–18 m. The fitted edges
  aim for the asphalt side of the marking, kerb or verge.
- **Road plane.** Heights are 92.94–106.89 m, about 13.95 m of relief.

See [edge checks and source limitations][sode].
Grade reaches +5.55% against 4.2% published. B2 gives the timing gate
and approximate route. It can leave the pavement near s 225–303 m.
Carry the main loop across the bridge, shortcuts, apron and pit entry.
The right apron at 1362–1478 m depends on the opposite verge.

The 410.80 m pit takes the closest branch, shares the course edge at
2038–2061 m and wraps across zero to about 50 m (`join_track_s_m`).
Include exposed working space. Exclude roof, parking and paddock road.
The access and bridge are `right_bridged`, with `covered` at the deck.
The hidden edge and line purposes remain unknown.

`--overview PATH` draws a credited photo overlay for inspection.

The map commands build the package's outline, 3D road and 5 m terrain mesh.
The terrain fills one roughly 4,900 m² lined infield reservoir at 86.81 m.
The CSV and generated assets carry GSI attribution.

## Suzuka Circuit · full four-wheel course

The road and pit lane use station distances along separate reference lines in
JGD2011 plane rectangular VI (EPSG:6674). The start is the approximate B2
timing gate. The [operator's 5,807 m lap](https://www.suzukacircuit.jp/eng/course_s/)
and the 5,755 m median dry driving line follow different paths. The latter
comes from 164 laps over 11 days and guides the search for the edges.
The survey leaves the simulator's driving line and tyre model unchanged.

**Photo date and edge checks.** The [GSI image index](https://maps.gsi.go.jp/xyz/seamlessphoto_spec/11/1800/812.geojson)
dates the local government photography to October–December 2023. At zoom 18
each displayed pixel spans about 0.49 m. The [2025 FIA event notes, section 25](https://www.fia.com/system/files/decision-document/2025_japanese_grand_prix_-_race_directors_event_notes_v3.pdf#page=7)
describe changes to the exit markings at turns 1, 2, 8, 9, 13, 14 and 15.
The [2026 notes, section 29](https://www.fia.com/system/files/decision-document/2026_japanese_grand_prix_-_race_directors_competition_notes_.pdf#page=8)
also record resurfacing from turns 7 to 17. Treat the photo edges as
historical estimates. No current race limits or kerb heights are inferred.

The lower road after Degner follows DEM5A. The upper road approaches
130R. For four `raised=1` spans tie smoothed B2 GPS to both approaches.
Centerlines differ by about 6.4 m in height. Clearance and thickness
are unknown. Resolve the crossing by sample order.

Fit the left stripe separately around the front straight's direction
change near 350 m. Keep gate, reference and right edge fixed. Exclude
the pit access road. The blend marking continues beyond pit pavement.
No pit speed line is known.

## Mobility Resort Motegi · road course

The unscaled B2-gate reference measures 4,793.74 m with 30.30 m relief
against [4,801.379 m and 30.4 m published](https://www.mr-motegi.jp/course_m/).
Use the inner stripe at turns 3–4 in the
[GSI imagery from May–July 2022](https://maps.gsi.go.jp/xyz/seamlessphoto_spec/11/1821/800.geojson).
Fit the left stripe independently opposite pit entry at 4280–4330 m
with blends to 4256 and 4344 m. Weak or fitted edges affect 3,355
of 4,794 stations.

Model only the lower road beneath the oval. Interpolate height and
bank across 1730–1845 and 4105–4190 m (`height_interpolated`).
Keep raw DEM5A samples. Terrain fills a pond. The 600.50 m pit
includes the apron and excludes access roads. Both joins share the
track edge. Pit speed lines remain unknown.

## Tsukuba Circuit · Course 2000

The [four-wheel route](https://www.tsukuba-circuit.jp/guide/guidemap.html)
goes directly from Dunlop towards 80R and skips the motorcycle chicane.
The reference line measures 2,116.86 m. That is 71.86 m longer than the
[2,045 m published lap](https://www.tsukuba-circuit.jp/race/tsukuba-series/pdf/ts_regulations2025.pdf#page=1).
The discrepancy is unresolved. A path near inside edges gives 2,047 m.
Retain unscaled distances from the approximate B2 gate.

GSI's May 2021 photos cover the [west](https://maps.gsi.go.jp/xyz/seamlessphoto_spec/11/1819/803.geojson)
and [east](https://maps.gsi.go.jp/xyz/seamlessphoto_spec/11/1820/803.geojson)
of the course. Follow the car side of the blue island. Weak or fitted
edges affect 1,362 of 2,117 stations. Shadows obscure garages along
the 575.79 m pit lane. No speed line is known. Relief is 5.13 m and
the 5 m grid limits pit bank estimates.

## Autopolis · International Racing Course

Use `suffix=autopolis` and `layout=autopolis` in the [build commands](#gsi-photography-and-kerbs).
Install 7-Zip (`7zz` or `7z`) for the initial build. The builder checks the
[2.36 GB ground archive][ap-archive] and streams sheets `02jd891` through
`02jd894` from quarter sheet `02JD4` into a local cache. Keep the archive,
grid and GSI tiles in `workspace/lapsim/autopolis/`.

The course runs clockwise in JGD2011 plane II (EPSG:6670). Station zero
approximates the [control line][ap-map] by the tower. The starting grid
has a separate line farther down the straight. The [operator][ap-course]
lists 4,674.003 m, 12–15 m width and 52 m of relief. The fitted
reference measures 4,660.06 m in plan and 4,665.17 m along the surface.
Keep the measured distances. The difference from the published length
is unresolved. Elevation ranges from 769.36 to 820.57 m. Grade reaches
+7.43% and −10.72% against the published +7.2% and −10%.

The distance between the inner edges of the markings or kerbs is
11.34–15.13 m. The fitted straight follows the two stripes past the grid
boxes and pit wall. At least one edge is weak or fitted at 1,987 of 4,660
stations. Restrict the search for repeating kerb blocks to visible runs
to exclude pit chevrons. The 39 strips describe footprints only. Paint
widths and kerb heights remain unknown. Add `--overview PATH` to the
course builder to check the edges against the aerial photo.

The 598.28 m pit lane is on the driver's left. Its `right_join` marks
where the pit's right edge meets the track's left edge. The `right_wall`
flag follows the wall by the garages. The two tapers share the course
edge at 4,530–4,589 m and 399–465 m. Use the edges at the narrow tips, where the smoothed
reference can leave the lane. The apron is included and the chevron
islands are excluded. Treat the shadowed garage frontage as approximate.
No pit speed lines are inferred.

**Source dates and gaps.** [GSI’s photo index][ap-photo] places the course
in the May 2021 polygon. The [Hita survey report, table 3.2][ap-report]
gives a flight window of 9 September to 9 October 2016. The ground points
carry coordinates and elevation only. The median density in 5 m squares
along the course is 15.1 points/m². The builder smooths height sums and
point counts separately on a 0.5 m grid before dividing them. Where
three access roads pass below the circuit, the ground points follow
the lower road. A bridge also obscures the track. Retain raw cross-sections and use the adjoining
road to fit height and bank through all four spans (89 stations marked
`height_interpolated`). The 5 m terrain mesh fills interior gaps within
100 m by averaging neighbouring heights, including gaps at the pond.
Both sources predate [scheduled April 2026 surface work][ap-work] over
510 m around turn 8. The fitted profile describes the historical surface.

**Attribution.** 出典：国土地理院ウェブサイト
(https://maps.gsi.go.jp/development/ichiran.html)
地理院タイル（全国最新写真（シームレス））を加工して作成.
出典：[林野庁][ap-source]（平成28年熊本地震・グラウンドデータ）,
[PDL1.0](https://www.digital.go.jp/resources/open_data/public_data_license_v1.0).
Following the [agency’s credit guidance][ap-credit], motorsports_data_notebook
processed the photos for the road and pit boundaries and the ground
points for the road profiles and terrain. Raw data stays out of the repo.

[ap-course]: https://autopolis.jp/ap/facility/course-map/main-course/
[ap-map]: https://autopolis.jp/ap/wp-content/uploads/2025/01/2025-2-map.pdf
[ap-photo]: https://maps.gsi.go.jp/xyz/seamlessphoto_spec/11/1769/824.geojson
[ap-work]: https://autopolis.jp/ap/wp-content/uploads/2026/03/2026_kaishu.pdf
[ap-source]: https://www.geospatial.jp/ckan/dataset/h28_kumamoto_earthquake_aerial_laser
[ap-archive]: https://gsic-opendata.s3.ap-northeast-1.amazonaws.com/national-gov/maff/forestry-agency/forest-data/2016/h28_kumamoto_earthquake_aerial_laser/GD_H28_kumamoto_jishin/ground_data_02jd4_2025.7z
[ap-report]: https://www.geospatial.jp/ckan/dataset/9540bc6d-ecf6-46e1-85f3-cbb2bede0948/resource/148dd44a-a1b0-4e00-b5e7-09f7b32dda8c/download/28.pdf#page=11
[ap-credit]: https://www.geospatial.jp/ckan/dataset/9540bc6d-ecf6-46e1-85f3-cbb2bede0948/resource/779b346f-b19b-4110-92fc-b96234833aeb/download/important_notes_on_public_data_usage_rinya_-laser_terms_v1.0.pdf

## Sportsland SUGO · International Racing Course

The [four-wheel route](https://www.sportsland-sugo.co.jp/assets/docs/course/c-racing/2026_racing-course_layout.pdf)
continues through the final right-hander without taking the motorcycle
chicane. The pit lane follows the car exit on the inside of turns 1 and 2
and rejoins before turn 3. The [operator](https://www.sportsland-sugo.co.jp/course/c-racing/)
publishes a 3,586 m lap, 10–12.5 m width and 69.83 m of elevation change.

Use JGD2011 plane rectangular X (EPSG:6678). The guide points and
approximate timing gate at the control tower come from the
[July 2022 aerial photo](https://maps.gsi.go.jp/xyz/seamlessphoto_spec/11/1824/788.geojson).
There is no logged B2 line for Sugo. GSI DEM1A supplies the road
profiles and the heights for the 5 m terrain mesh.

For a closer check of the kerbs, [Miyagi Prefecture's 2023 orthophoto
index](https://miyagi.dataeye.jp/resources/1522) lists four sheets covering
the circuit, `10QD8841` through `10QD8844` ([CC BY 4.0](https://creativecommons.org/licenses/by/4.0/)).
Load each TIFF with its accompanying world file in EPSG:6678. The pixels
measure 20 cm on the ground. The stripes can differ in position by several
tenths of a metre between the two photos. We checked the kerb extents at
turns 1, 2, 4–6 and the final bend against the Miyagi imagery. At the
T4 exit and final bend, we measured kerb widths across the white blocks
and applied them relative to the GSI road edges. This keeps the course
and pit lane in the same frame. The widths are recorded in the builder,
so rebuilding the map does not require the Miyagi TIFFs.

The unscaled reference line measures 3,577.17 m, 8.83 m shorter than
the published lap. Elevation ranges from 207.27 to 277.88 m, a change
of 70.61 m. Grade reaches +10.68% on the climb to the main straight.
The distance between the inside edges of the markings, kerbs or verges
ranges from 9.07 to 14.41 m. At 2,229 of 3,577 stations at least one
edge is weak or fitted. Across the chicane openings the fit follows
the inside arc and assumes a 9.6 m width. Read local stripe and verge
picks through turns 1–6 and use both sides of the final bend's exit to
blend the arc smoothly into the grid. T1 widens beyond the operator's
nominal 12.5 m width in the July 2022 photo. The measured edge-to-edge
distance there includes the flared asphalt up to the inner markings.
The right verge has low contrast near the end of the final bend.
Use `--overview PATH` on the course builder to inspect the edges
against the photo.

The 874.64 m pit shares the right course edge around track stations
3,211–3,357 m and 529–562 m. Include the working aprons along both
garage blocks. Interpolate beneath the footbridge and across access
roads. Treat bank on the narrow tapers as approximate. The smooth
pit reference can fall outside the pavement near the tips. Use the
two edges to locate the drivable strip. No speed lines or lane
divider are identified.

The terrain fills two adjacent gaps totalling 1,600 m² near the
pond south of SP-Out. Each takes the lowest height on its boundary.
The flythrough joins its 8 m terrain grid to the surveyed road and
kerb edges to keep the hillside clear of the downhill back straight.

### Register the 2023 photo to GSI for visual comparison

Run both commands from the repository root.

~~~sh
uv run --extra app --extra tire-etl --extra tire-model python -m motorsports_data_notebook.tire_model.lapsim.survey_sugo_miyagi --report workspace/lapsim/sugo_registration.json
uv run --extra app --extra tire-etl --extra tire-model python scripts/survey_sugo_kerb_widths.py --offline
~~~

The first command fetches the four original ZIP files from the URLs in the
[publisher's resource index](https://miyagi.dataeye.jp/resource_download/1522)
(175 MB total, pinned SHA-256 checksums), plus the GSI zoom-18 JPEG tiles
needed along the course. It uses `workspace/lapsim/sugo/miyagi_2023/` and
`workspace/lapsim/sugo/photo/seamlessphoto/18/` respectively. Supply
`--cache-dir PATH` to either command for another Sugo cache. Use `--offline`
with both commands to require local source files. The GSI seamless layer
can change as the agency replaces photos. Retain the July 2022 JPEG cache
for this historical comparison. Compare the report's
`gsi_reference_raster_sha256` with the original raster checksum
`f2724da8283660ed0570429e8fb7d5591d1b2057c20c927d914bc828d0d4e7b6`.
The second command repeats the original
raw-Miyagi bright-band fits in five-station sections, reporting the inner
and outer half-height transitions, fitted width, table width, blur and
fit error. The measured widths and manually chosen endpoint anchors
remain in `survey_sugo.py`.

The registration uses the existing GSI 0.5 m plane-X raster and native
0.20 m Miyagi sheets, with the TIFF origins taken at the centres of pixels
from their world files. Every fifth station on the track and pit lane
locates candidate 10.5 m square photo windows on the left, centre and
right. After blurring the finer photo to approximately match GSI and
subtracting local background brightness, the matcher searches both
images over ±1 m in each axis with normalized cross-correlation at 0.1 m
steps. Reject weak texture, ambiguous peaks and incompatible matches.
The best two-dimensionally constrained patch at each station is used.
The pit entry bridge, shadow and part of the grid pit wall are excluded.
The survey coordinates locate the search windows and define the lateral
direction for validation. The displacement itself comes from matching
pixel features in the two photographs.

Fit a regularized Matérn-3/2 displacement field about the shared mean of
the measured Miyagi source displacements. Solve the kernel system with
a 75 m length scale and a diagonal ridge of 0.5, once per set of matches.
For comparison retain the earlier Gaussian-weighted mean with its 25 m
length scale and global mean prior of weight 0.25. Evaluate the Matérn
field on a 2 m grid in EPSG:6678, interpolate bilinearly to output pixel
centres, and sample the native Miyagi RGB mosaic there. Positive east or
north displacement means sampling the original Miyagi photo farther
east or north than the GSI point. The TIFF sheets are joined before
resampling to avoid seams. GSI defines the target frame for the photo
comparison and continues to define the track, pit and DEM geometry.

Of 2,676 candidate windows before exclusions, the same 297 road and
13 pit matches are retained for all methods. Hold each patch out together
with every match within 20 m, including the other lane. Refit the shared
mean and all local coefficients using only the remaining observations.
The resulting relative registration errors between photo features are
in metres below.

| method | 2D median | 2D P90 | 2D RMS | 2D max | lateral median | lateral P90 | lateral RMS | lateral max |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Raw Miyagi | 0.316 | 0.510 | 0.364 | 0.721 | 0.220 | 0.439 | 0.274 | 0.654 |
| Uniform translation | 0.282 | 0.503 | 0.329 | 0.748 | 0.163 | 0.427 | 0.246 | 0.672 |
| Gaussian baseline | 0.184 | 0.348 | 0.230 | 0.668 | 0.088 | 0.261 | 0.154 | 0.544 |
| Matérn-3/2 | 0.177 | 0.338 | 0.224 | 0.697 | 0.086 | 0.250 | 0.149 | 0.540 |

The reduction is modest, and the largest 2D holdout error increases
from 0.668 to 0.697 m. Median errors by preview region are below; the
JSON report includes all four statistics for both 2D and lateral errors
for each method. Station intervals match the photo comparison panels
and may overlap. The pit covers its full station range.

| region | station range (m) | matches | Gaussian 2D | Matérn 2D | Gaussian lateral | Matérn lateral |
|---|---|---:|---:|---:|---:|---:|
| T1 | 225–355 | 17 | 0.319 | 0.269 | 0.196 | 0.144 |
| T2 | 345–485 | 22 | 0.187 | 0.231 | 0.105 | 0.091 |
| T4 | 700–855 | 29 | 0.113 | 0.110 | 0.059 | 0.054 |
| T5–T6 | 840–995 | 27 | 0.320 | 0.279 | 0.261 | 0.207 |
| Back straight | 1380–1810 | 19 | 0.158 | 0.147 | 0.091 | 0.063 |
| Final entry | 2550–2730 | 28 | 0.165 | 0.160 | 0.074 | 0.063 |
| Final inside | 2710–2970 | 22 | 0.177 | 0.160 | 0.105 | 0.108 |
| Final exit | 2950–3200 | 3 | 0.246 | 0.277 | 0.102 | 0.146 |
| Pit | All | 13 | 0.117 | 0.113 | 0.077 | 0.063 |

On the sampled grid around the course, the largest fitted displacement
is 0.54 m and the inverse transform's Jacobian determinant spans
0.992–1.011. The 2 m grid interpolation changes the field at the control
centres by at most 0.35 mm.

This validation compares held-out image correspondences. Model selection
also uses these comparisons. The numbers describe relative
registration between photos. Absolute geodetic accuracy remains unknown.
Matches are sparse on the main straight around s 20–220 m, the back
straight around s 1620–1985 m, and the garage frontage. Away from local
matches the fit tends towards its global mean. Paint changes, buildings,
shadows and different orthorectification can leave local discrepancies.
The JSON report includes the measured controls, spatial holdout
predictions and error summaries so they can be mapped and examined. The
`assessment.local` key refers to the Gaussian baseline and
`assessment.matern` to the selected field, including in the regions.

See the [SUGO preview guide](../../../docs/sugo_previews.md) for the image comparison and presentation commands.

## The package's circuit maps

`survey-map [LAYOUT]` and `survey-map-3d [LAYOUT] [--terrain]` default
to Fuji. They read the track plus pit table if present. Store output in
`src/motorsports_data_notebook/data/track_outlines/` and its `3d/`
directory. `Circuit` supplies projection, gate, texts and credits.
`track_outline.py` and `track3d.py` select by proximity to the gate
(within 5 km) and positions on asphalt.

Simplify Fuji's outline to 0.05 m and keep plan and height interpolation
within 0.05 m for its 3D stations. Sample terrain every 5 m and join to
road and pit edges. Fuji fills gaps up to 60 m. Okayama requires source
tiles and fills enclosed water holes flat to the lowest surrounding
height. Its six ponds render as ground. Check `meta.holes` and
`meta.unfilled_points`. See the [asset and map checks][maps].

**The fly-along video** (`scripts/survey_flythrough.py`, for inspecting a
table against the photo) renders offline from the same tables and cached
tiles:

    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py fuji_gp
    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py okayama_gp
    uv run python scripts/survey_flythrough.py sodegaura --fetch-photo
    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py sodegaura
    uv run python scripts/survey_flythrough.py suzuka_full --fetch-photo
    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py suzuka_full
    uv run python scripts/survey_flythrough.py motegi_full --fetch-photo
    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py motegi_full
    uv run python scripts/survey_flythrough.py tsukuba_2000 --fetch-photo
    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py tsukuba_2000
    uv run python scripts/survey_flythrough.py autopolis --fetch-photo
    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py autopolis
    uv run python scripts/survey_flythrough.py sugo --fetch-photo
    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py sugo

For Sodegaura and Sugo, build terrain first if DEM1A tiles are missing.
`--fetch-photo` caches the wider photo. Default output is
`workspace/track_map/LAYOUT_flythrough.mp4`. Use `--out` to change it
or `--at track:S,pit:S,card,closing` for PNGs. Keep the credits and
closing attribution. Install `fonts-noto-cjk` for Japanese text.

Look for the dashed violet approximate gate, weak and interpolated edges
and dashed assumed limits. Kerb colors and block spacing are schematic.
Transverse lines are drawn square because the tables lack their angles.
At Suzuka use neighboring samples and depth testing at the crossover.
The Fuji photo must use the header's shift.

[fuji]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/data/lapsim/survey/README.md#L18-L205
[residual]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/data/lapsim/survey/README.md#L206-L306
[okayama]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/data/lapsim/survey/README.md#L367-L560
[pit]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/data/lapsim/survey/README.md#L561-L802
[kerbs]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/data/lapsim/survey/README.md#L1078-L1135
[sode]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/data/lapsim/survey/README.md#L826-L924
[maps]: https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/data/lapsim/survey/README.md#L1136-L1258
