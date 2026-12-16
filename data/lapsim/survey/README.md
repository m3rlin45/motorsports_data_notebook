# Circuit surveys (`data/lapsim/survey/`)

Two circuits surveyed from public open data, in one table format (format
3, read by `lapsim/survey_path.py`'s `SurveyTrack.load()`):

| table | circuit | built by | sources | heights | edges |
|---|---|---|---|---|---|
| `fuji_gp.csv` (and `fuji_gp_pit.csv`) | Fuji Speedway, GP course | `just tire-lapsim survey-fuji` (`lapsim/survey.py`) | VIRTUAL SHIZUOKA 2019 LiDAR (Shizuoka Prefecture) | the LiDAR's ground points | the points' return intensity |
| `okayama_gp.csv` | Okayama International Circuit, full course | `just tire-lapsim survey-okayama` (`lapsim/survey_okayama.py`) | Okayama iBox orthophoto and ground model (Okayama Prefecture); GSI's elevation tiles | GSI's 1 m model | the orthophoto's colour |

The way of reading a table (below, under Fuji) is the same for both; what
Okayama's data cannot give is left empty there, and its header says so
column by column. Okayama's differences, limits and attribution are in
[their own section](#okayama-international-circuit-okayama_gpcsv).

## Fuji GP: `fuji_gp.csv`, `fuji_gp_pit.csv`


`fuji_gp.csv`: Fuji Speedway's GP course as surveyed from the air (#251),
ready as the track of a lap simulation that drives any line. One row per
metre of a smooth **reference line** from the start/finish gate: its
position in JGD2011 plane rectangular VIII (EPSG:6676) and as latitude and
longitude, its heading and curvature (written to differentiate), the
measured centre line's offset from it (`centre_m`), both asphalt edges as
positions and as distances from it, the width, the **track limits** and
what each is, the painted line's width, the kerbs, the painted islands and
the kerbs' heights, the road's height, grade, vertical curvature,
cross-slope, bank and twist, and flags. The comment lines at the top say
what every column is and how to read the table (format, direction, signs,
the closed loop, precision, flags, the limit's definition). It is written
by `just tire-lapsim survey-fuji` (`lapsim/survey.py`), which fetches the
tiles once into `workspace/lapsim/vshizuoka/` (git-ignored; 2.1 GB of
archives for the 16 sheets, about 5 GB unpacked) and writes its report to
`workspace/lapsim/reports/SV_survey_fuji.md` and its figures to
`workspace/lapsim/vshizuoka/figures/`.

How to read it (format 3):

- **Closed and clockwise.** `s_m` grows in the direction of travel; the last
  station is followed by the first, which is not repeated; the lap is the
  number of stations times their spacing (both in the header).
- **Signs.** `kappa_1_per_m` is positive in a **right** turn (the lap
  simulation's sign) and `heading_rad` mathematical (counter-clockwise from
  east, unwrapped); `bank_rad` and `cross_slope` are positive where the
  **left** side is higher; `grade` is positive uphill, `kappa_v_1_per_m`
  positive in a sag; `centre_m` and the blend lines are offsets positive to
  the left; `left_m`, `right_m`, the limits, kerbs and islands are distances
  outward from the reference line.
- **Any line on the track** is the reference line and an offset `d(s)`:
  `lapsim/survey_path.py` (numpy only) reads the table
  (`SurveyTrack.load()`) and gives a line's position, arc length,
  heading, curvature, height, grade, vertical curvature and bank and its
  distance to each edge and limit (`path(s, d)`), and a point's `(s, d)`
  (`locate`). Between two stations the reference line is a clothoid
  (curvature linear in `s`) that the stations' heading and curvature agree
  with, and the road across a station is a plane, height
  `z_m + d·tan(bank_rad)`. A line's curvature as the lap simulation's tracks
  read it (`kappa_heat`, the heading's change over 10 m) is
  `PathSample.curvature_over(10.0)`.
- **The reference line** (`lapsim/survey_line.py`) is fitted to the
  measured centre line (the middle of the measured edges) with its
  curvature piecewise quadratic, so that the straights are straight (under
  5·10⁻⁵ /m rms on the pit straight) and the corners keep their curvature
  (Dunlop 0.0759 /m against 0.075 by circles through the measured line).
  Where the measured line was carried through an opening or a bridge it
  pulls weakly. The height is fitted to the height of the plane across the
  asphalt at each station (`z_section_m`) as a piecewise parabola, and the
  bank to the measured cross-slope as a piecewise-linear line.
- **Heights on the levelled strips (format 3).** Since format 3, both are
  measured on the LiDAR ground points, with the flight strips levelled
  (`lapsim/survey_strips.py`), not on the prefecture's 0.5 m ground model.
  The strips disagree by ±2–3 cm, and the ground model mixed them, so
  `z_m` stepped by 1–2 cm where the strips over the road changed.
  - A section's height has 0.4 mm of noise per station (the ground model
    gave 1.8 mm), and its cross-slope 0.01 points (0.05).
  - The fits are regularised in proportion, so they follow the road more
    closely: `z_m` lies within 1.5 mm rms of the sections (3.6 mm before).
  - The lap's level over ±250 m is still the ground model's. `z_m` is
    0.0 mm off its sections on average and 4.6 mm rms; the 544.3–581.3 m
    range and the terrain are unchanged.
  - The merge area beyond a blend line is left out of the section, and so
    are the kerbs and the paint (edges less 1 m).
  - `cross_rms_m` is still read on the ground model.
- **The track limit**: A track limit is the outer side of what borders the asphalt and is still driven: the painted edge line (its width measured on the points, the median of the run of stations where it shows; 0.26 m where it was not measured, flagged *_limit_assumed) and, where a kerb borders the line, the kerb's outer side (type kerb); a painted island between a pit lane and the track is not driven, so the limit there is the line's outer side (type island, the island's outer side in *_island_m); in a pit lane's opening the merge area is track and the limit is the asphalt's physical edge plus the line (type merge); across a lane's mouth it is the taper closing the edge, with no line (type mouth, assumed). Per side `*_limit_m` (from the
  reference line, outward), `*_limit_type` (`paint`, `kerb`, `island`,
  `merge`, `mouth`), `*_limit_assumed` (1 where the paint's width is the
  0.26 m default or across a mouth) and `*_paint_m` (the width used).
- **Kerbs**: `*_kerb_m` is a kerb's outer side from the orthophoto's red,
  searched from the paint's outer side; the painted islands at the pit
  lanes' mouths are `*_island_m`, not kerbs. Their heights from the ground
  points, per 10 m piece: `*_kerb_kind` (`raised`, `flat`, `island`),
  `*_kerb_mid_m`, `*_kerb_top_m`, `*_kerb_beyond_m` (the lowest point from
  the kerb's top to 0.8 m beyond it: a drop, a gutter or a drain), each
  above the asphalt inside the edge, to about a centimetre.
- **Uncertain edges**: `*_uncertain_m` where an edge is known to move with
  the walk's seed (right, s 1564–1578 m: ± 0.3 m).

What an edge is: the inner side of the first bright thing beside the
asphalt in the LiDAR's return intensity (a painted edge line, a kerb,
grass, the base of a wall), held continuous along the lap and placed on
the ground points at the half-rise of the intensity step; kerbs, paved
run-off and pit lanes are outside it. The painted line is about 0.25 m
wide on the points (`left_line_m`, `right_line_m` where its outer side
shows; the orthophoto reads 0.35–0.4 m), so a width to the paint's outer
side is about 0.5 m more. On the pit straight the right edge is the edge
line in front of the pit wall. Where a pit lane's blend line cuts into the
track (the pit entry from the last corner's exit, the pit exit towards
the first corner; flagged `right_open`) the line is a marking on the
track, kept as `right_blend_m`, and the asphalt beyond it is track: the
right edge there is the asphalt's physical edge (the lane's edge line,
grass), closed across each lane's mouth by a 1 in 4 taper from the
painted island's tip (bridged), so `width_m` includes the merge area;
`width_lines_m` is the width between the lines. The measured centre line
there is taken to the right edge outside the opening carried across (the left
edge plus a width interpolated between the opening's ends), so it bends
with neither the blend line nor the widening, and the right edge is
further from it than the left one. The survey was flown on 2020-01-04/05; kerbs, run-off,
lines and surface may have changed since. Nothing from the lap logs is in
the table.

`fuji_gp_pit.csv`: the pit lane, surveyed the same way from the same
tiles, one row per metre of its own centre line from the pit entry's
mouth to the pit exit's (about 747 m; `just tire-lapsim survey-fuji`
writes both tables, `lapsim/survey_pit.py`). Its left edge is the track's
side: across each mouth the track's right edge (the taper from the painted
island's tip, flagged `left_join`, with the track's arc length there in
`join_track_s_m`), then the inner side of the island's edge line on the
entry and exit roads and of the line at the base of the pit wall along
the garages (`left_wall`). Its right edge is the inner side of the edge
line in front of the guard rail on the entry and exit roads and, along
the garages (`working_lane`), the front of the garages: where the ground
returns end under their roofs and canopies (the doors may be a little
further in, under cover), bridged across the passage between the garage
blocks. There the lane is the fast lane and the working lane, and the
painted line between them is `lane_line_m`. The lines painted across the
lane (the pit-entry speed-limit line, the line across the track carried
across the lane, the pit-exit speed-limit line) are `line_s_m` /
`line_kind`. The reference line, its heading and curvature, the height,
grade, vertical curvature, cross-slope, bank and twist are as in the
track's table (an open line: `SurveyTrack.load` reads a `_pit.csv` as one);
across each mouth the lane's road plane meets the track's on the line they
share to within a centimetre, and where a mouth leaves the lane narrow the
plane across it is fitted over 4 m, carried on over the track's asphalt.
Where the working lane ends (s about 645 m) the right edge steps in from
the garages' front to the lane's edge line over about 5 m; that corner of
the asphalt is real. The lane's stations carry the track's arc length at
their foot (`track_s_m`). The comment lines at the top say what every
column is.

### The surface off the plane: `*_residual.npz` (optional)

`fuji_gp_residual.npz` and `fuji_gp_pit_residual.npz` hold what the
road's surface does beyond each table's plane: a crown, a dip, a patch's
edge, a drain. They are an **optional layer**. The tables and the plane
model are the complete geometry without them: `SurveyTrack.load()` reads a
grid if one lies beside the table and is fine without one
(`track.residuals` is then `None`). `path()` gives the plane unless asked
otherwise. Both files are written by `survey-fuji`, from the raw LiDAR
ground points and the tables it has just written, and rebuild byte for
byte.

- **What a cell is.** Row `i` is station `i` of the table: the metre
  centred on it, so the rows wrap on the closed track. Column `j` is
  `d = d0_m + j·dd_m`, 0.5 m wide, positive left. The axis is uniform:
  −13.0 to +12.5 m on the track (the widest limits, kerbs, islands and
  merge areas) and −10.5 to +8.0 m on the pit lane.
- **What a cell holds.**
  - `residual_mm` (int16): the median height of the ground points in the
    cell above the plane `z_m + d·tan(bank_rad)`, which is the height
    `path()` gives at the point's own `(s, d)`. The point's `s` and `d`
    come from `locate`. The empty marker is −32768. A cell is empty off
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
- **Flight strips levelled first, on the tables' datum.** The survey's
  flight strips disagree in height by ±2–3 cm, up to 7 cm. The
  disagreement varies by strip, along the strip and with the scan angle,
  and it is larger than the road's own shape, so a raw cell's median mixes
  strips.
  - Each strip's offset from the others is read where two or more strips
    see the same asphalt cell, per 10 m of `s`, smoothed over ±20 m, and
    removed.
  - The level over ±250 m is tied to the prefecture's ground model.
  - This is the same levelling the tables' heights and bank were fitted
    on (`lapsim/survey_strips.py`), so the plane and the grid share one
    datum.
  - A real feature is seen by every strip alike and is not taken out.
- **Precision.** All figures are for the track (pit lane in brackets).
  - A cell's median: 1.6 mm (2.3), from split halves of each cell's
    points. Before levelling it was 4.8 mm.
  - The points about the median: 5.6 mm (6.8), and 15.3 mm before
    levelling.
  - Cells holding two LAS tiles: the tiles agree to 2 mm, so there is no
    seam step.
  - The painted line reads +2 mm against the asphalt beside it. There is
    no range bias of bright returns worth a correction.
  - What is real: a feature of 1 m × 0.5 m or more and about 5 mm or more
    (3 noise).
  - **The level of a whole row against the plane.** On the track, the
    mean across the asphalt over 20 m is within 1.2 mm at 95 % of the lap
    and 2.8 mm at most. Before the refit it reached 18 mm in bands at
    s 50–130, 3,300–3,350 and 4,520–4,555; those bands are gone.
  - **Absolute level.** It is the strips' consensus, tied to the ground
    model over ±250 m. Every track station is seen by two or more strips.
    On the pit lane, s 343–419 along the garages is seen by one strip only;
    there its level is that strip's, uncertain by its offset (±2–3 cm).
- **Reading it.** Use `SurveyTrack.residual(s, d)` (bilinear between
  cells' centres, renormalised over the cells that have a value; NaN off
  the grid, in an empty cell or with no grid), or
  `path(s, d, surface="residual")`. The latter gives `z` = plane +
  residual (the plane where there is none) and the residual itself in
  `PathSample.residual`; grade, vertical curvature and bank stay the
  plane's. `track.residuals` is the grid (`ResidualGrid`: `d`,
  `kind_mask("asphalt")`, `meta`). `survey_path.read_residual(path)` reads
  a file on its own (numpy, no pickles).
- **What it shows.**
  - Track: the asphalt cells are 3.8 mm rms off the plane, and 95 % lie
    within 7.5 mm (5.7 and 11.5 mm before the refit). Off each station's
    own straight line across, the surface is 2.9 mm rms (95 % within
    5.8 mm). The plane's cross-slope differs from the surface's by 0.021
    points in the median and 0.077 at the 95th percentile (0.036 and 0.136
    before).
  - The crown across the asphalt (the middle above the chord, on a
    parabola fitted from 0.75 m inside each edge) is −0.3 mm in the median
    (5–95 %: −8 to +7 mm; 1.1 mm of noise a station). It has the same sign
    for tens of metres in places:
    - crowned 8–14 mm at s 391–416, 752–790, 3,036–3,061 and 3,698–3,776;
    - dished 7–12 mm at 1,979–2,008, 2,153–2,231, 2,816–2,836 (to −26 mm)
      and in stretches over 3,105–3,399.
  - A full-width dip of −14 mm, 5 m long, at s 2,942–2,951 lies where a
    resurfaced band on the orthophoto ends. All three strips over it see
    it.
  - Pit lane: 9.8 mm rms off its plane (14 mm before the refit). The fast
    lane and the working lane have their own crossfalls, which one plane
    cannot hold.
  - At the pit exit's mouth (pit s 740–752) the lane's surface lies
    8–19 mm above its plane. That plane is held to the track's on the
    line they share. Along the
    garages, a strip 1 m wide in front of them lies 5–9 cm low (seen by
    one flight strip): a gutter, or returns under the canopy.
  - The gate's report (`SV_survey_fuji.md`) lists the crowns and the
    coherent features with their stations.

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

The package ships a map outline made from the table,
`src/motorsports_data_notebook/data/track_outlines/fuji_gp.json` (`just
tire-lapsim survey-map`, `lapsim/survey_map.py`: the edges, the track
limits (the table's `*_limit_m`), the painted line's outer side where
measured, the kerbs, the pit lanes' blend lines
(markings on the asphalt) and the painted line across the track at the
start/finish, and the pit lane (its edges, the line between its fast lane
and working lane and the lines across it), simplified to 0.05 m, about
49 kB). It carries this attribution in its `attribution`
field, and every map drawn from it (`visualization.plot_track_map`) shows
its short credit: "Track outline: VIRTUAL SHIZUOKA 2019 LiDAR (c) Shizuoka
Prefecture, CC BY 4.0, processed".

It also ships a 3D track and its terrain, in
`src/motorsports_data_notebook/data/track_outlines/3d/` (`just tire-lapsim
survey-map-3d [--terrain]`, `lapsim/survey_map3d.py`). `fuji_gp.json` (about
100 kB) is made from the tables alone: stations of the centre line and both
edges with the height, cross-slope and grade, kept so that interpolation is
within 0.05 m of every surveyed station in plan and in height, the
painted lines and kerbs as widths outward of the edges, the pit lanes'
blend lines as offsets from the centre line, and the pit lane from
`fuji_gp_pit.csv` the same way along its own centre line.
`fuji_gp_terrain.npz` (about 490 kB) is made from the survey's 0.5 m ground
model (the LiDAR's ground points, not committed): sampled on a 5 m grid
within 150 m of the centre line and inside the lap, gaps of up to 60 m with
no ground points (ponds, buildings) filled from their surroundings, joined
to the road's and the pit lane's edges and triangulated. Both carry this attribution in their
`attribution` field, and the 3D map (`visualization.plot_track_map_3d`)
shows their credits: "Track and terrain: VIRTUAL SHIZUOKA 2019 LiDAR (c)
Shizuoka Prefecture, CC BY 4.0, processed" and "Terrain: VIRTUAL SHIZUOKA
2019 LiDAR ground model (c) Shizuoka Prefecture, CC BY 4.0, processed".

## Okayama International Circuit: `okayama_gp.csv`

`okayama_gp.csv`: the full (four-wheel) course of Okayama International
Circuit (#558), in Fuji's format, one row per metre of a reference line
from the painted control line, clockwise. Coordinates are in JGD2011 plane
rectangular **V** (EPSG:6673; origin 36° N 134° 20′ E; `PLANE_V` beside
`PLANE_VIII` in `lapsim/survey.py`). `just tire-lapsim survey-okayama`
fetches the 12 quarter sheets of both iBox products once into
`workspace/lapsim/okayama_ibox/` (git-ignored; 24 archives, 590 MB, about
1.5 GB unpacked) and about 1 MB of GSI tiles, writes the report to
`workspace/lapsim/reports/SVO_survey_okayama.md` and the figures (the
overview and full-resolution strips of the whole lap over the photo) to
`workspace/lapsim/okayama_ibox/figures/`. Two builds from an empty cache
write the same table byte for byte.

**How it differs from Fuji.** Okayama Prefecture publishes no point cloud
with return intensity here: the iBox has a 0.5 m ground model as text
(heights rounded to 0.1 m) and a 0.25 m orthophoto. So:

- **Edges from the orthophoto**, by the same definition as Fuji's: the
  inner side of the painted edge line or kerb. Each station's section is
  compared with that station's own asphalt (the road's colour at the line,
  a robust median over ±5 m across and ±2 stations along), so contrast is
  local; a pixel's distance from it counts brightening, colour (grass,
  gravel, a red kerb) and, weakly, darkening. The shared walk
  (`walk_reseeded`: candidates, the choice over three laps, bridges,
  one-sided openings) runs on that profile, and the chosen edge is placed
  at the half-rise of the step on the photo.
- **Heights from GSI's elevation tiles** (dem1a_png, zoom 17: the 1 m
  airborne-laser model in 0.01 m steps), not from the iBox grid, whose
  0.1 m rounding is several times a section's cross-fall. The iBox grid is
  the check: GSI less iBox -0.283 m along the line (median), 1.4 cm rms
  about that, relief 29.10 m against 29.14 m; white noise per station
  1.3 mm (GSI) against 7.3 mm (iBox).
- **Height datum.** `z_m` is in GSI's heights as served since 2026-03-31,
  on the 2024 revision (測地成果2024, ジオイド2024); GSI's correction grid puts
  them 0.18 m below the old heights (geoid 2011) here. The iBox grid is on
  geoid 2011 and reads 0.28 m above GSI, so about 0.10 m of the offset is
  not explained by the revision.
- **Survey date unknown.** Neither the iBox dataset's pages nor the files'
  metadata say when this area was flown (the dataset joins projects of
  fiscal 2018 to 2024; the files are dated 2025). GSI's tiles carry no
  date per area.
- **The iBox grid's flag** (0 or 1, a few cells -9999) is undocumented; it
  is kept (`grid_mosaic`) and not used.
- **Kerbs** are read as the alternation of their red and white blocks
  along the track (`kerb_pattern`), not as red in single sections as
  Fuji's are: this photo is paler, and its colour fringes beside a white
  line read red. The red (above the asphalt's own) is high-passed along
  over 6 m and its rms taken over 4 m; a kerb is where that, within 1.5 m
  beyond the edge, exceeds the largest it reaches anywhere on the asphalt
  inside the edges (6.74, the photo's own noise), over runs of 5 m or more
  whose band across is at least 0.6 m wide. Its ends are its red blocks',
  its outer side where the alternation falls to half across (median 0.95 m
  beyond the edge, i.e. beyond the paint's inner side). The gate scores
  it against a list of every kerb read by eye on plain strips of the photo
  before the reader was written (`KERB_REFERENCE`, labelled as read by
  eye; its ends good to about 2 m).

**Left empty: not measurable from these data**, as the header says per
column: the painted line's width (`*_line_m`; the limits take 0.26 m
everywhere, `*_limit_assumed` 1: Fuji's figure, the median measured on
Fuji's points, not Okayama's; where a kerb borders the line the limit is
the kerb's outer side as the photo shows it), the kerbs' kind and heights
(`*_kerb_kind`, `*_kerb_mid_m`, `*_kerb_top_m`, `*_kerb_beyond_m`),
`*_uncertain_m` (the seed-moving test was run on Fuji only), and no residual
grid. **Not attempted**, by decision: flight-strip levelling, edges on
LiDAR points, centimetre kerb heights, a residual grid. The pit lane, the
2D outline and the 3D track are later work (#558's stack).

**The control line** (s = 0; the venue `okayama` in
`tire_etl/layouts.py`) is the full-width painted line in front of the
control tower, read in the photo: the grid's boxes lie upstream of it and
the first corner begins about 195 m on, against the drawing's 200 m. Other
painted lines cross the pit straight (a faint line among the grid's boxes,
a line from the left edge to the pit exit's blend line at s 152); they are
not it. The motorcycle course (3,747 m, a chicane at corner 2) is not
surveyed. Where a road joins on the right at s 2290-2306 (between
Revolver and Piper) the limit is the paint across its mouth; the kerbs
either side (s 2286-2289 and 2310-2313) curve into the joining road, and
their outer side, read 1.75-1.85 m beyond the edge there (0.95 m
elsewhere), may be on the joining road's kerb rather than one bordering
the track: uncertain by up to about 1 m outward there (not in
`*_uncertain_m`, which is the seed test's).

**The gate** (`SVO_survey_okayama.md`; the operator's course drawing of
2025-01-28): lap 3,695.3 m on the reference line against 3,703 m
(-0.21 %, pass); both edges at every station with 11 bridged stretches
(below); the width **misses** the drawing's 12-15 m (median 11.57 m, under
12 m at 76 % of the stations; the edges are the paint's inner side, and
with the assumed 0.26 m of paint each side the median is 12.09 m; of the
0.43 m gap to 12 m, about 0.1 m could be the edge finder's inward bias
measured on Fuji, below, which is not applied); the
sector lines could not be checked (no paint across the track near 962 m or
2,520 m); elevation against the drawing read by eye passes (low 245.6 m,
high 274.7 m, relief 29.1 m against 245, 276 and 31 m; the tolerances, 2 m
a reading and 2.8 m for the relief, were fixed before the first full run
but after the prototype had shown the table's range, so this pass is not a
blind test); the kerbs against the by-eye list **miss** on their ends:
all 22 kerbs found, each in one piece, none false, ends off by 1.0 m
(median), but three ends over the 3 m allowed: right s 3067-3073, where
the reader takes in the orange line beside the pit-in separator ahead of
the kerb (5.8 m); right 2305, where the kerb starts on the joining road's
corner off the edge and the reader picks it up from 2312 (6.8 m); and
right 1259, where the reader ends at 1263.5 (4.5 m) and a second look at
5x, after the score, shows red blocks to about 1265 (the list is kept as
first read). The 3 m allowed at an end and the reader's width criterion
(0.6 m) were set after the first score was known, the width after it
found one false run, right s 172-201 (red dots on the white line, 0.5 m
wide). Fuji's check of the kerbs against the photo's red is not run for
Okayama: it shared the reader's threshold. The kerbs' outer side moved
0.10 m inward (median, where both readers have a kerb) against the
previous reader's, to 0.95 m beyond the edge. The
corners' radii are reported beside the drawing's on the line and both
edges. The photo's registration against the height models, at five sharp
breaks (a 1 m step beside the track, picked by eye): photo against GSI
-0.05 m along the normal (median; -0.73 to +0.13), against iBox +0.20 m
(-0.16 to +0.33); GSI against iBox +0.19 m. At Attwood's exit GSI puts the
wall 0.97 m further downhill (west) than the iBox model, against
0.13-0.21 m at the other four breaks. It is not a bad pick: section by
section (147 over 73 m) the two differ by +0.43 to +1.12 m (P10-P90), and
the two steps have the same height and width, one moved against the
other. It is not a hole in GSI's grid either: GSI has a height at every
point and no flat, filled patch there. The photo sides with the iBox
model (+0.24 m against -0.73 m from GSI). So GSI's 1 m model places this
short wall about one cell off; whether from its gridding or from GSI's
own survey cannot be told from these data. It is left in. The wall is 6 m
beyond the left edge, so the heights on the track do not rest on it.

**Absolute position: good to about half a metre at best estimate, and not
better established than that.** The edges and kerbs come from one photo
and agree with one another, and one shift of the photo leaves the width
and the radii as they are; but the five breaks bound the photo's own
position only loosely (against GSI -0.73 to +0.13 m along normals that
point mostly west, the north component resting on one break), and Fuji's
photo of a similar kind sits half a metre off its LiDAR (below). As a
sensitivity only (the gate report's row "heights if the photo is moved"):
reading GSI 0.5 m east, west, north or south of the line changes `z_m` by
1.4-1.6 cm rms (5.0 cm at most) and `cross_slope` by 0.04-0.05 % rms
(0.25 % at most).

**The method's accuracy, measured on Fuji** (`fuji_check`; the gate
report's row "the edge finder on Fuji"). The same finder with the same
settings, on Fuji's 0.2 m orthophoto resampled to 0.25 m, against the
committed `fuji_gp.csv` edges from the LiDAR's intensity. Fuji's photo
sits about 0.48 m west (and 0.07 m south) of its LiDAR, which moves each
edge in or out with the road's heading. That shift is the photo's, not the
finder's: the photo's brightness correlated with the LiDAR's intensity,
without the finder, gives E −0.48, N −0.08 m, each quarter of the lap
within 0.1 m of that (a separate check, in 75 windows of 60 m along the
lap, found 0.50 m west and 0-0.1 m south, the same in every fifth of the
lap); the finder on the photo at its own 0.2 m finds the same shift (raw:
51-73 % of stations more
than 0.3 m off); one shift for the lap is fitted together with a bias per
side and kind. With the shift removed, the photo's edge lies **inward** of
the LiDAR's by a median of 0.050 m (left, paint), 0.045 m (left, kerb),
0.068 m (right, paint) and 0.050 m (right, kerb), quartiles within about
±0.06 m of that, 2-4 % of stations more than 0.3 m off (at the photo's
own 0.2 m: 0.038-0.052 m inward, so the resampling adds up to about a
centimetre). The comparison itself is good to a few centimetres (on a
synthetic ring it reads 2-3 cm with no error to find), so these figures do
not resolve finer than that. A shift of the
photo does not change the width, the bias does: read this way, Okayama's
width would be about 0.1 m narrower than a LiDAR survey's. The two photos
differ in sharpness and light, so this is an **indication** for Okayama,
not a measurement there, and **no correction** is applied to its edges.

**Bridged stretches** (centre-line s, m): right 79-91 (the pit exit lane's
mouth, closed by a taper), right 98-109 and 148-152 (no edge beyond the
pit exit's blend line), left 102-107 and right 102-106 (under the
footbridge after the control line), left 2597-2605 and right 2603-2605
(under the footbridge before Redman), right 3021-3029 and 3051-3066 (the pit
entry: the separator's faded paint is the edge), left 3067 and right 3411
(single stations). The pit exit's blend line opens the right side from
s 72 to 159 (`right_open`); the merge area beyond it is track.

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
- **OpenStreetMap**: way 177330893 (version 7), © OpenStreetMap
  contributors, ODbL, seeds the search only. **No OSM coordinate is in the
  table**: every coordinate comes from the photo.

The table's first line carries this attribution; anything shipped from it
carries it too.

## Working on the surveys

- **Rebuilt, never edited by hand.** `just tire-lapsim survey-fuji` writes
  `survey/fuji_gp.csv` and `fuji_gp_pit.csv`, and their residual grids;
  `just tire-lapsim survey-okayama` writes `okayama_gp.csv`. After any change to them run
  `just tire-lapsim survey-map` and `survey-map-3d --terrain` as well: the
  package assets under `src/motorsports_data_notebook/data/track_outlines/`
  are tested to rebuild byte for byte from the table.
- **The raw tiles are not committed.** The LiDAR tiles and the orthophoto
  stay in `workspace/lapsim/vshizuoka/` (5 GB), Okayama's in
  `workspace/lapsim/okayama_ibox/` (the licences would allow them, their
  size does not).
- **Attribution travels with the numbers.** Anything shipped from a
  table carries its sources' attribution (Shizuoka Prefecture's CC BY 4.0
  for Fuji; Okayama iBox, GSI and OSM for Okayama): the table's
  header, the assets' `attribution` field, a figure's credit line.
- **The header is the table's manual.** A column added to the table is
  described in its header, which must stay enough to read the table by.
- **The readers run in Pyodide.** `track_outline.py`, `track3d.py` and
  `lapsim/survey_path.py` use numpy only; scipy is for the builders.
- **The residual grid is a layer, not a dependency.** Nothing that reads
  the tables may require `*_residual.npz`: a missing grid means the plane
  alone.
- **Shifted laps are not raw GPS.** Laps moved onto the survey
  (`fit_to_outline`) are never presented as raw GPS positions.
- **Curvature is compared over 10 m.** Read a surveyed line's curvature
  against a track's `kappa_heat` through `PathSample.curvature_over(10.0)`,
  not the point curvature.
- **Nothing reads the survey yet.** Do not make a gate, the simulation or
  the pressure model depend on it without the owner's word.
