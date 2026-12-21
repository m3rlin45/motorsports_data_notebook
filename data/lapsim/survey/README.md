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

The tables share the conventions described under Fuji. Each table's header
describes the columns and flags. The sections below document each circuit’s sources and limits.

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
- **Kerbs**: `*_kerb_m` is a kerb's outer side from the orthophoto's red
  (the photo moved onto the LiDAR, below), searched from the paint's outer
  side; the painted islands at the pit lanes' mouths are `*_island_m`,
  not kerbs. A kerb's outer side lies beyond the edge: red that ends at or
  inside it (a red-fringed pixel of a line painted across the track) is no
  kerb. The outer side is the last red pixel over ± 5 stations, plus half
  a bin, so it tends to lie beyond the kerb's painted part: past the
  half-rise of the red across by a median of 0.16 m on the left and
  0.10 m on the right (#627). Their heights from the ground
  points, per 10 m piece: `*_kerb_kind` (`raised`, `flat`, `island`),
  `*_kerb_mid_m`, `*_kerb_top_m`, `*_kerb_beyond_m` (the lowest point from
  the kerb's top to 0.8 m beyond it: a drop, a gutter or a drain), each
  above the asphalt inside the edge, to about a centimetre. They are read
  across the width `*_kerb_m` gives, so where that reaches past the paint
  the top can be what lies beyond (Dunlop's apex, below).
- **Uncertain edges**: `*_uncertain_m` where an edge is known to move with
  the walk's seed (right, s 1564–1578 m: ± 0.3 m).
- **The photo on the LiDAR** (#572). The orthophoto as published lies
  about half a metre west of the LiDAR: E −0.48 m, N −0.08 m, its
  brightness correlated with the ground points' intensity in 77 windows of
  60 m along the lap (P10–P90 of the 70 windows with a clear peak: E −0.57
  to −0.36, N −0.18 to +0.07; each fifth of the lap E −0.45 to −0.54, N
  −0.05 to −0.13). `survey-fuji` measures this on every run (`photo_shift`) and
  moves the photo by its opposite, rounded to the centimetre, before it
  reads it. Only the photo's corner moves: no pixel is resampled, and a
  point is still read at the nearest pixel (0.2 m). That one moved photo
  is read everywhere: the kerbs, the islands, the red check, the paint's
  reading and the figures. Measured again on the moved photo, 0.001 m is
  left over the lap and at most 0.06 m in any fifth of it (the gate's item
  asks under 0.1 m for the lap). The header states the move.
  - Before the move, each kerb's outer side was read about 0.45 m too far
    out where the road runs north (left side) or south (right side), and
    as far in on the other side. The kerbs' widths leant on the heading by
    −0.60 ± 0.07 m (east part of the outward normal, clustered by kerb);
    now −0.15 ± 0.07. Kerbs differ from corner to corner, so the slope
    that is left is no measure of the photo.
  - What changed: the kerbs' outer side and the limits where a kerb sets
    them (1,500 stations left, 1,188 right), the islands' (62), and the
    kerbs' kind and heights, which are read across the kerb's width; the
    residual grid's cells where those moved. The kerbs' ends moved by 1 m
    at most; 14 kerbs left and 13 right, as before. The edges, width,
    centre and reference line, curvature, heights, grade and bank are
    unchanged to the character, and so is the pit lane's table.
  - Once the photo moved, the red fringe of a line painted across the pit
    straight (right, s 297–307) read as a kerb whose outer side lay 0.25 m
    inside the edge. The rule that a kerb's outer side lies beyond the
    edge removes it, and only it.
  - The kerbs' heights in the gate (`KERB_REFERENCE`) were the readiness
    review's, read at the widths of the shifted photo. They were re-read
    over each kerb's painted part only, its outer side taken from the
    LiDAR intensity (where the spread of the red and white blocks ends):
    Dunlop's apex 1.3 m, before T1 1.0, 100R 1.0, the last corner 1.3,
    the hairpin 1.0, the 13th 1.3. Dunlop's apex is now +0.5 cm in the
    middle and +3.4 at the top (were +2.8 and +7.6), before T1 +2.7 and
    +4.4 (+4.0, +5.4), 100R's lip +4.5 and −0.2 beyond (+4.6, −0.4), the
    last corner's drain −5.2 (−5), the hairpin +0.8 (+1.5), the 13th +1.5
    (+1.5). The island's stays the review's (0): its hatching shows no
    blocks in the intensity. The table is within 1 cm of every figure but
    one: at Dunlop's apex its outer side lies at 1.55–1.65 m, onto the
    raised verge, so its top reads +6.9. That is the reader's outward bias
    (#627), and the gate reports it as a known miss accepted by the owner
    (`KNOWN_MISSES` in `survey.py`): it fails if it gets worse or another
    figure misses.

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
  is kept (`grid_mosaic`). The track does not use it; the pit lane (below)
  reads 0 as "no laser point in the cell" (0 over the roofs, the walls'
  tops and under the trees, 1 on nearly all the open ground; about one
  cell in ten on open asphalt is 0 too).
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
LiDAR points, centimetre kerb heights, a residual grid. The pit lane is
`okayama_gp_pit.csv` (below); the 2D outline, the 3D track and the terrain
made from both are in "The package's maps of both circuits" below.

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

**Known misses.** Four items miss: the width and the kerbs' ends against
the by-eye list (below), and the pit lane's lines across against its
by-eye list and its edges off the track (in the pit lane's section). The
owner accepted them as they stand: `KNOWN_MISSES` in `survey_okayama.py`
holds each one's reason and accepted figures (the ones below). The report
keeps each one's threshold and measured value and marks it "known miss",
never pass; its overall line reads "pass with 4 known misses (...)", and
`just tire-lapsim survey-okayama` exits 0. A known miss that reads worse
than its figures (beyond the report's rounding), or any other item that
misses, is a FAIL and the command exits 1; a known miss that comes to
pass shows as pass, with a note that its entry can be removed.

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
committed `fuji_gp.csv` edges from the LiDAR's intensity. Fuji's photo,
as published, sits about 0.48 m west (and 0.07 m south) of its LiDAR,
which moves each edge in or out with the road's heading; Fuji's own
survey now moves its photo onto the LiDAR before reading the kerbs
(above), and this check reads the photo as published. That shift is the
photo's, not the finder's: the photo's brightness correlated with the LiDAR's intensity,
without the finder, gives E −0.48, N −0.08 m, each quarter of the lap
within 0.1 m of that (a separate check, in 75 windows of 60 m along the
lap, found 0.50 m west and 0-0.1 m south, the same in every fifth of the
lap); the finder on the photo at its own 0.2 m finds the same shift (raw:
51-73 % of stations more
than 0.3 m off); one shift for the lap is fitted together with a bias per
side and kind. With the shift removed, the photo's edge lies **inward** of
the LiDAR's by a median of 0.051 m (left, paint), 0.045 m (left, kerb),
0.068 m (right, paint) and 0.049 m (right, kerb), quartiles within about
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

### The pit lane: `okayama_gp_pit.csv`

Written by `just tire-lapsim survey-okayama` after the track's table, in
the format of `fuji_gp_pit.csv` (an open line; `SurveyTrack.load` reads a
`*_pit.csv` as open, so the map code takes it unchanged), by Fuji's steps
(`lapsim/survey_pit.py`, parametrised by circuit) with Okayama's sources
(`lapsim/survey_okayama_pit.py`). The figures: `okayama_pit_strips_*.png`
beside the track's, the lane drawn over the photo at full resolution. The
gate's items are in the track's report.

**Extent.** 726 stations, 725.2 m, from the pit entry at track s 3015
across the lap's start to the pit exit's mouth, D at track s 91.3.

**Seed.** OSM's way, kept off the track (it starts on the track's middle
and runs on the separator's paint along the entry's join). **Past the
pit wall's end the way runs on the line right of the fast lane and on the
paved strip outside it** (and along the garages' last 30 m on the second
line beside that line), and a walk along it took that line for the lane's
left edge and the strip for the lane (the first committed tables did).
So the lane is walked twice: the walk that is kept starts from the same
seed, unchanged, to the start of the first walk's working lane, then from
that walk's centre to the working lane's end, then straight to the middle
of the exit's mouth (`exit_seed`).

**The joins.** At Fuji a taper closes the track's edge across the lane's
whole width at each mouth (`left_join`, `join_track_s_m`).

- **Exit, track s 79.3-91.3** (lane s 714-725): **as at Fuji.** From the
  pit wall's end (track s about 10) the lane runs between two painted
  lines: on its left the line from the wall's end down to the track's
  right edge, which it meets at about track s 62-79 (between it and the
  track a painted separator); on its right the line right of the fast lane
  (`lane_line_m` along the garages) carried on, onto which the track's
  mouth closes its right edge at 91.3, and which is the track's right edge
  from there on. The lane between them is about 4.4 m wide (track s
  20-60). The track survey's lane mouth is the join, a taper across the
  lane's whole width from the first line's end to the second, ending at
  D. **The paved strip outside the right line, from about the wall's end
  to about track s 185, lies outside the lane's edge line and is in neither
  table.**
- **Entry, track s 3015-3067** (lane s 0-50): **not as at Fuji.** The lane
  runs beside the track parted only by a painted line, which is the
  track's right edge, and takes that line as its left edge: from where the
  lane's own asphalt begins beside the track, on the separator's dashed
  paint, to the pit-in line across the track and the lane, where the red
  and white kerb starts between the two. **The track's table has no
  opening, mouth or island here**, by Fuji's own definitions: an opening is
  where the edge leaves the road's run, and here the dashed line keeps the
  edge's usual 5.6-6.0 m and the track its width, the lane being extra
  asphalt outside it; and the red and white kerb at 3068-3105 is Mike
  Knight's inside kerb, driven (its tightest points at s 3075 and 3103),
  so a kerb and a limit, not an island, which is not driven. Its ends were
  read by eye on the photo, to about 3 m. Along it the centre line is
  placed from the shared line, not from an edge held across a taper. After
  the join the lane's left edge is the lane's own line beside the kerb,
  which starts at the kerb's tip at the pit-in line and leaves it (by eye
  7.1 m right of the track's reference line at 3075 against the kerb's
  outer side at 6.8 m); no walk takes a left edge past the entry's line,
  onto the track (the first build's did, across the whole join where the
  dashed paint is faint, and its bridge carried that edge 7.2 m onto the
  track past the join's end). Where the walk reads no left edge between
  the join's ends (bridged), the station is joined, its edge the dashed
  line (without this the join stopped 4 m short of the pit-in line). At
  the join's end the edge steps 0.9 m from the dashed line onto the lane's
  own line. Before A, where the lane is not yet there, the centre is placed
  from the left edge held at the join's first station, as Fuji holds it
  before its taper: a build that took the walk's bridged edge there
  started the reference line 11° off the track's and bent it over 25 m.

**The hatched area** (track s about 3105-3185, with the wedge before it) is
a painted separator, neither track nor lane: not one of Fuji's islands.

**Edges** by Fuji's definition (the inner side of the edge line, the
wall's base, the garages' front), found on the photo as the track's, with
three changes for a lane 4-6 m wide with narrow, faint lines: each section
is the mean of the photo's over ±1 m along the lane; the asphalt is read
within ±2 m of the line; and a station whose asphalt so read is grass (the
entry's first metres, narrower than the seed's 2.5 m offset) takes its
neighbour's. A bridge of the right edge that reaches the lane's first or
last station runs from the lane's end point on the track's edge (the
entry's first 14 m). The bridges (`*_bridged`) are placed by the walk's
own arc length; Fuji's table reads them as the lane's, which shifts them
by the walk's start before the lane's (kept at Fuji, whose files are
unchanged). Width 4.4-18.1 m outside the joins.

**The narrow ends.** The lane widens from a point at track s 3015 and is
under 4 m wide over its first 10 m; at the exit it is under 4 m over the
mouth's last 10 m (track s 81-91), closing to D. There, as at Fuji's
mouths, the plane across a station is fitted over 4 m of road plus 1 m
each side, carried to the left over the track's asphalt, so
`z_section_m` and `cross_slope` there are the track side's as much as the
lane's; the header lists these stations.

**Off the track** (gate item, threshold set by the lead before the run
that first reported it: outside the joins no edge more than 0.10 m inside
the track's right edge, and beside the kerb at 3068-3100 the left edge not
more than 0.10 m inside its outer side): **a miss on both parts**, a
known miss (above), nothing adjusted.
- Track part: smallest -0.13 m, the left edge at lane s 713 (track s
  79.1), the last station before the exit's mouth: there the lane's left
  edge is the line the first line has run into, 0.2-0.3 m beyond the
  track's edge at 73-77, and the track's edge turns out into the mouth's
  taper at 79.3 while that station's normal passes just before the
  taper's start, so it is not joined. Elsewhere the edges stay at least
  0.04 m beyond the track's edge.
- Kerb part: 0.22 m **inside** the kerb's outer side at its tip, at
  3068.8 (1 of 25 stations; -0.09 m at 3070.0): there the walk reads the
  left edge (not bridged) at 6.7-6.9 m right of the track's reference line,
  rising to 7.0 m at 3071, while the track's table puts the kerb's outer
  side at 6.9-7.0 m. From 3071 it is 0.1-1.5 m beyond it (the painted
  wedge), 2.5 m at 3103. At 3075 it reads 7.4 m against 7.1 m by
  eye.

**Working lane, walls, garages.** `working_lane` s 358-643 (track s
about 3421 to 10, across the lap's start: the garage building the drawing
shows with its 18 garages, about 3428-3680, the control tower after it, to
the pit wall's end): the right edge is the **garages' front, the front
edge of their roofs as the photo shows it** (a band at least 3 m wide
clearly brighter than the lane's asphalt). The doors lie under the roof's
overhang or behind it, which the photo does not show, and the photo is not
a true orthophoto (a roof is drawn displaced from its footprint by its
height times the view's slope). **How far off:** two readings of the roof,
not of the doors, agree to about 1.5 m: the iBox model's band without a
laser point starts within -1.4 to +1.8 m of the photo's roof edge
(quartiles, median 0.0 m; P10-P90 -3.0 to +2.8 m). How far the doors lie
behind the roof's front is not measured. **Where the working lane ends**
(lane s 643, track s 10, at the pit wall's end), the right edge goes from
the control tower's front onto the line right of the fast lane, as at
Fuji's end of the working lane: the walk's right edge is that line all
along, and the table's edge is the working lane's where there is one, so
it steps: on the photo the edge runs across from the tower's front to
that line along the line across at track s about 9 (lane s 641-646). The working lane is
kept only beside a pit wall seen over 1.5 m or more along the lane
(`wall_along_m`, the wall's own 1.5 m across): without it the single
stations flagged past the wall's end, 10-20 m apart, were bridged into a
working lane out to track s 66, its "front" the fence beyond the paved
strip (set after the run that showed it).

**Garage shadow (#737).** The original right edge followed a shadow into
the working lane and then swung onto the roof. At pit s 585–602 m,
`correct_garage_shadow` looks for a sustained rise in brightness across
a 3 m band. It fits a straight line to the visible eave in map coordinates,
excluding the known problem areas. The line supplies the edge at 586–590 m
where the shadow obscures it (`right_bridged`). Strong local measurements
take precedence even at the two ends. The fit leaves the existing edge
alone if the roof evidence is insufficient or inconsistent. This plan
correction comes after the height and bank fits. The original GSI profiles,
fast lane, wall, crossings and both joins stay fixed.

**Remaining right-edge errors.** At s 358–368 the edge loops around a small
booth by up to about 5 m. At the control tower (s 620–645) the dark roof
defeats the brightness test and the band without ground returns wanders
over the roof by up to about 4 m. Smaller jogs of about 1 m remain inward
at s 136–138 and 186–190 and onto the roof at s 488–492 and 508–514.
The photo did not resolve the booth and the trial fit made some of those
smaller jogs worse.

`left_wall`: the pit wall, from the
model's cells without a point (a band at least 1.5 m wide within 2 m
beyond the left edge), s 263-643 in the main, the tyre barriers before it
in pieces; **wrong** at single stations at s 198 and past the wall's end
at s 653-711 (on or beside the line from the wall's end), which are no
wall. `lane_line_m`: the first line right of the fast lane (a second line
runs about 1.5 m beyond it).

**Lines across** (on the photo's luminance, Fuji's reader at a ratio of
1.10 to the running median against Fuji's 1.6 on intensity): six, at track
s 3066.0 (the pit-in line), 3210.0, 3301.8, 3393.7, 9.9 and 14.8 (a line's
track s is its nearest station's, to about 1 m); the one at 14.8 spans the
lane from line to line. The reader had found the line at 9.9 twice (two
runs above the ratio either side of a dip in the line, which widen to the
same or overlapping extents): now once. **None is named a speed-limit
line**: neither its position nor the operator's drawing (2025-01-28) says
which is one. **None is named the control line**: the track's (s 0)
carried straight across would lie within 2 m of it; the two lines past the
pit wall's end lie 9-10 and 14-15 m on (Fuji's 10 m tolerance, set for its pit
control line 7.8 m from the track's, is not taken). The drawing puts the
pit signal at the control line; on the photo it stands on the pit wall's
end at track s 3-5. Against a list read by eye before the reader was run
(`LINES_BY_EYE`, 1 m allowed): 5 of 6 found within 1.0 m; the line by eye
at 3300 is found at 3301.8, a miss and a false line by the gate's rule
(a known miss, above; it read 3300.8-3301.6 in the builds of this change).

**Heights** from GSI as the track's. Across each join the lane's plane
meets the track's on the shared line to 0.90 cm at most (rms 0.34 cm;
4.1 cm with each fitted alone), against 1 cm. **Not a blind pass**: in
development runs the figure read 2.3, 1.6, 2.1, 1.1, 0.94, 0.88, 0.79 and
0.61 cm as the entry's edges were corrected, then, in the runs of this
exit, 1.99, 1.22 and 0.71 cm (the second seed first smoothed again over
its whole length, which moved the entry's walk, then the reference line
bent at the entry's start); each change was made for what the figures or
the table showed, not for this item.

**Bridged** (lane s, m): left 1-50 (the entry's join, where the left edge
is the shared line), 72-82 and 84-88 (the wedge after the kerb), 257-269
(the tyre barriers), 636-639 (the pit wall's end); right 0-14 (the
entry's start, from the lane's end point), 133-138 in pieces, 265-268,
306-316 in pieces, 360-361, 586-590 (garage shadow), 631-632 and 638-640
(the control tower, the pit wall's end). **Covered:** none (the footbridge
at track s 101-104 is past the lane's end). Cover requires more than half
the section to lack a laser point over at least 3 m. A full run using
Fuji's 30 % threshold flagged stretches with nothing over them on the paved strip
outside B, which an earlier build took for the lane. On the final lane
the model has no point in a median 14 % of a section's samples (33 % at
P90, single sections up to 95 %) but no run of 3 m over 30 %, so Fuji's
30 % would flag nothing either.

### Checking the Sodegaura edge finder at Okayama (#737)

We kept the original #558 photo registration, survey normals and local
widths. The trial used local asphalt colour, a sustained outward gradient,
the half-rise of the selected edge, and separate fits for curvature and
width. It protected the kerbs, pit openings, shared edges and crossings.
The comparison used unmarked photo strips at 98 course and 42 pit stations,
including 25 and 11 respectively held back until the fits were fixed.
Five sides were unreadable. The numbers below are absolute differences
from readings of the same 0.25 m photo. Differences smaller than a pixel
cannot establish ground accuracy.

| Area | Readable sides | #558 median / p95 (m) | Full trial median / p95 (m) | Over 1 m inward / outward, #558 → trial |
| --- | ---: | ---: | ---: | ---: |
| Course | 194/196 | 0.042 / 0.113 | 0.037 / 0.126 | 0 / 0 → 0 / 0 |
| Pit | 81/84 | 0.070 / 0.541 | 0.078 / 0.777 | 0 / 3 → 3 / 1 |
| Course, reserved | 50/50 | 0.049 / 0.131 | 0.040 / 0.121 | 0 / 0 → 0 / 0 |
| Pit, reserved | 21/22 | 0.053 / 0.416 | 0.069 / 0.777 | 0 / 0 → 1 / 0 |

The trial reduced short waves on both edges but pulled the pit edge into
the shadow. At Fuji the shared detector also narrowed the road. Against
LiDAR, median absolute edge error on 6,682 matched GSI photo samples rose
from 0.266 to 0.328 m. With the finer Shizuoka photo, 7,722 samples gave
0.328 and 0.326 m, with 44 and 50 inward misses over 1 m. We retained
the existing course and tested the garage frontage separately.

Of four suspect garage sections, the shadow at 586–600 m showed the
clearest improvement. On nine even stations including the transition,
median disagreement fell from 0.605 to 0.100 m. On nine interleaved
stations read after selection it fell from 0.687 to 0.025 m. These
neighbouring readings are correlated. At 588 m the reserved reading
favoured #558 by 0.06 m and a repeat favoured the correction by 0.14 m.
Review showed the taper reintroducing a kink. The final map uses a strong
direct measurement at 585, 601 and 602 m in place of the blend.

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
  Grade ranges from −3.52% to +5.55% on the fitted line, compared
  with the operator's published maximum of 4.2%. Bank ranges from
  −1.12° to +1.29°. The section planes fit the DEM with
  1.69 cm RMS residual across the road. The smoothed longitudinal
  profile differs from the sampled section heights by 0.89 cm RMS.
  These figures describe agreement with the source raster.
- **Finding the asphalt.** The repository's B2 line sets the timing
  gate and guides a search for a continuous 15 m strip. It can leave
  the pavement (left, s 225–303 m). The search allows the road centre
  to move up to 10.5 m either way. Two further passes sample sections
  normal to the fitted centre. The middle 6 m give each section's
  median asphalt luminance and two colour differences. The edge score
  favours a sustained departure from that colour with asphalt inboard.
  Capping the colour response prevents a bright gravel bed or dark
  wall beyond the verge from dominating the fit.
- **Fitting the edges.** Each pass favours widths near 14.5 m, rising
  to 16.5 m on the pit straight. Pairs of visible edges determine a
  width profile with a penalty on changes in taper. Either edge can
  then locate the centre. Penalising changes of curvature favours
  tangent straights and arcs. The three longest straights get explicit
  line fits to the visible edges. On the shadowed verge approaching the
  pit wall, green overtakes blue in the photo before the barrier.
  The right edge follows this transition.
- **Gaps and limitations.** The bridge, four shortcut mouths, access
  apron and pit entry are masked on the affected side. The fit carries
  the main course through these gaps. `*_bridged` marks these spans.
  `*_edge_weak` also marks low contrast and the straight and shadow
  fits. For example, the right edge across the apron at s 1362–1478 m
  relies on the opposite verge and surrounding widths. The fine paint,
  patches of shadow and image seams limit accuracy. The tests compare
  selected photo landmarks to both fitted curves in plane IX and check
  each edge for abrupt changes in curvature. These are checks against
  the same source image, with no independent ground survey.
- **Modeled limits.** The main-loop edges continue through the junctions.
  Where a kerb is visible, the displayed limit follows its outer side.
  Elsewhere the shared 0.26 m paint allowance applies. Paint widths,
  kerb heights, shortcut geometry, blend lines and fine surface residuals
  remain unknown.

**Pit lane.** `sodegaura_pit.csv` is an open line from entry to exit, 412
stations over 410.80 m. The lane takes the branch closest to the course.
Its left edge coincides with the course's right edge at both ends,
roughly track s 2038–2061 m and from just before station zero through
50 m. The exit join crosses the timing gate, so `join_track_s_m` wraps.
The lane narrows to a point at each tip. Beyond the joins it spans
3.50–10.92 m, including the exposed working area along the garages.

- The builder rotates the GSI photo into a frame along the main straight.
  Through the garage block it fits two lines to opposing brightness
  gradients, on the asphalt side of the pit wall and the bright band in
  front of the garage shadow. The roof, parking area and road to the
  paddock are outside the lane. The bands visible on the asphalt do not
  establish a lane divider, control line or speed limit.
- At entry and exit, cubic splines connect points read from the photo.
  `*_edge_weak` flags those sections. `right_bridged` marks the span
  across the parking access and the footbridge, which also has
  `covered` set over the deck. At exit the left side follows the
  diagonal marking from the wall. On the right, the shadow front
  approximates the building side. The taper passes under the bridge
  and closes where the verge returns to the course edge around s 50 m.
  The exact edge beneath the bridge is unknown.
- Heights come from the same DEM1A tiles. The shared pit profile fit
  smooths the cross-slope more strongly here because of the small number
  of pixels across the lane. At the shared edges the tables agree to
  within 1 cm vertically. This measures internal consistency only.

From a checkout, build the main table first and the pit table second. Tiles stay in
`workspace/lapsim/sodegaura/`, and `--offline` reuses cached tiles.
`--overview PATH` draws a credited photo overlay for inspection.

```sh
uv run --extra tire-etl --extra tire-model --extra app python -m \
  motorsports_data_notebook.tire_model.lapsim.survey_sodegaura
uv run --extra tire-etl --extra tire-model --extra app python -m \
  motorsports_data_notebook.tire_model.lapsim.survey_sodegaura_pit
just tire-lapsim survey-map sodegaura
just tire-lapsim survey-map-3d sodegaura --terrain
```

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

**The crossover.** The GSI DEM5A laser elevation grid gives one ground
height per location. It follows the lower road through the crossover.
The model must keep the two visits to that point separate. The lower
pass comes after Degner and the upper pass approaches 130R.

A contrast detector samples the asphalt on each side of the reference line.
The fit regularizes curvature and width taper, fits four straights and
interpolates through hidden edges, shortcuts and pit openings. The
`*_edge_weak` and `*_bridged` columns flag the affected sections. Outside the
mapped kerbs, the display limits add an assumed 0.26 m of paint. Widths refer to
the estimated inner edges, so they may differ from the published widths.

On the front straight the left stripe changes direction slightly between
the timing gate and Turn 1. A single straight line ran into the verge by
about 1.2 m near station 612 m. The survey now measures the point halfway
up the brightness change from asphalt to paint. It fits the left stripe
independently from 35 m before the gate to 335 m after it and again from
360 to 620 m. A short fit to the paint from 325 to 375 m joins the two.
The ends blend into the existing trace from −65 to −41 m and from 629 to
654 m, matching slope and curvature. The gate position, reference line
and surveyed right edge stay fixed.

For the four raised sections (`raised=1`), the vertical profile follows
the smoothed B2 GPS shape tied to the DEM heights on both approaches.
This puts the two centre lines about 6.4 m apart vertically. The two
passes through the crossing occur almost a minute apart. GPS drift and
the overhead structure limit the precision of their height difference.
Bridge thickness and clearance are unknown. The terrain follows the lower
road. The 3D lap mapper uses the order of nearby GPS samples to keep the
car on the correct road. A single point at the crossing is ambiguous.

**Pit lane.** The entry follows the inside of the final bend to the pit
wall. The open survey follows the garages and tapers onto the main straight.
It excludes the access road. The solid blend marking continues inside the
main track well beyond the end of the pit pavement. It is not a road edge.
No speed line is inferred.

**Rebuild** from the repository root with the same environment as Sodegaura.
The builders cache the photo and elevation tiles under
`workspace/lapsim/suzuka/`. Pass `--offline` to reuse cached inputs.

```sh
uv run python -m motorsports_data_notebook.tire_model.lapsim.survey_suzuka
uv run python -m motorsports_data_notebook.tire_model.lapsim.survey_suzuka_pit
just tire-lapsim survey-map suzuka_full
just tire-lapsim survey-map-3d suzuka_full --terrain
```

## Mobility Resort Motegi · road course

The survey covers the full road course and its main pit lane. The reference
line measures 4,793.74 m, about 7.6 m shorter than the [operator's
4,801.379 m lap](https://www.mr-motegi.jp/course_m/). Elevation spans
30.30 m against the published 30.4 m. Distances are unscaled, with the origin
at the approximate B2 timing gate.

The B2 track supplies a search path. The fit uses colour and brightness
changes across the road in [GSI imagery from May–July 2022](https://maps.gsi.go.jp/xyz/seamlessphoto_spec/11/1821/800.geojson).
At turns 3 and 4 the inner stripe separates the track from the apron beside
the gravel. Seven straights use line fits. Under the second oval crossing
both visible approaches constrain the direction and position.

Opposite pit entry, the left stripe stays straight as the road widens.
A shared width fit pulled that edge into the asphalt by about 1.8 m.
The survey fits the left edge separately where the brightness rises
halfway from asphalt to paint between 4,280 and 4,330 m. It intersects
that straight with the existing cross-sections and blends back into the
trace at 4,256 and 4,344 m. The reference line and the pit side stay fixed.

The survey flags weak, fitted or interpolated edges on at least one side
at 3,355 of 4,794 stations. Width between the modelled edges ranges from
11.09 to 15.91 m. Away from mapped kerbs, display limits add an assumed
0.26 m for paint.

The oval crosses above the road course twice. Only the road below is
modelled. Height and bank follow the adjoining road across the two gaps
at 1,730–1,845 m and 4,105–4,190 m. See `height_interpolated`. The raw GSI
DEM5A samples remain in the table. Its 5 m grid limits the accuracy of
bank estimates. The terrain fills a gap over a pond visible in the imagery.

The 600.50 m pit lane leaves before the final corners and rejoins before
turn one. Wall and garage edges follow changes in brightness. The lane
includes the working apron and excludes the access roads. Both joins
share an edge with the track. Pit speed lines are unknown.

**Rebuild** after installing the same extras as for Sodegaura. The tables
use JGD2011 plane IX. The builders cache source tiles in
`workspace/lapsim/motegi/` and accept `--offline` for cached runs.

```sh
uv run python -m motorsports_data_notebook.tire_model.lapsim.survey_motegi
uv run python -m motorsports_data_notebook.tire_model.lapsim.survey_motegi_pit
just tire-lapsim survey-map motegi_full
just tire-lapsim survey-map-3d motegi_full --terrain
```

## Tsukuba Circuit · Course 2000

The [four-wheel route](https://www.tsukuba-circuit.jp/guide/guidemap.html)
goes directly from Dunlop towards 80R and skips the motorcycle chicane.
The reference line measures 2,116.86 m. That is 71.86 m longer than the
[2,045 m published lap](https://www.tsukuba-circuit.jp/race/tsukuba-series/pdf/ts_regulations2025.pdf#page=1).
The difference is unresolved. Distance depends on where a path runs
through the broad turns. A test path about a metre from each inside
edge gives about 2,047 m. This does not establish how the circuit measured
the lap. Station distances follow the image fit, without a scale correction.
The B2 line supplies the initial search path and approximate timing gate.

GSI's May 2021 photos cover the [west](https://maps.gsi.go.jp/xyz/seamlessphoto_spec/11/1819/803.geojson)
and [east](https://maps.gsi.go.jp/xyz/seamlessphoto_spec/11/1820/803.geojson)
of the course. The fit follows colour and brightness transitions, with
constraints on curvature and taper. Across the motorcycle junction the
edge follows the car route beside the blue island. Width between modelled
edges ranges from 9.20 to 16.93 m. Away from mapped kerbs, display limits assume 0.26 m for paint.
The fit flags one or both edges as weak, fitted or interpolated at 1,362
of 2,117 stations.

The 575.79 m pit lane splits from the back straight, wraps around the
inside of the final turn, passes the garages and rejoins before turn one.
The wall and garage frontage use shifts in brightness. Shadows obscure
parts of the frontage. No pit speed line is inferred. The DEM5A elevation
profile spans 5.13 m. The 5 m grid is coarser than much of the pit lane's
width, so bank estimates in particular need care.

**Rebuild** after installing the same extras as for Sodegaura. The tables
use JGD2011 plane IX. The builders cache source tiles in
`workspace/lapsim/tsukuba/` and accept `--offline` for cached runs.

```sh
uv run python -m motorsports_data_notebook.tire_model.lapsim.survey_tsukuba
uv run python -m motorsports_data_notebook.tire_model.lapsim.survey_tsukuba_pit
just tire-lapsim survey-map tsukuba_2000
just tire-lapsim survey-map-3d tsukuba_2000 --terrain
```

## Mapping kerbs from GSI photography

The Sodegaura, Suzuka, Motegi and Tsukuba surveys sample narrow strips
along **both existing asphalt edges**. The two sides are independent.
Along each strip, distance follows the fitted lap. Across it, zero is
the asphalt edge and positive distance points away from the road.
`survey_kerbs.py` samples the aerial mosaic at 0.25 m steps along the
road and 0.10 m across it. Those intervals describe interpolation. The
image pixels are roughly half a metre across.

At Suzuka, colour alone lost most of the alternating red and white
blocks. The green channel still shows their change in brightness. The
detector removes gradual lighting changes, then checks where the blocks
repeat regularly just outside the asphalt. It follows that same pattern
outwards to half strength. This separates the first strip from a second,
oppositely coloured band. The fit rejects broad shadows and irregular
runs, trims weak ends and smooths width within each continuous section.

At Sodegaura the same detector looks for longer blocks. At Motegi the
pattern is faint, so the search uses manually selected stretches of the
photo. Within each stretch the repeat signal sets the ends and widths.
The fit interpolates between good samples up to 22 m apart.

At Tsukuba the repeat signal is unreliable. In visually selected stretches
the fit looks for a bright band wider than narrow edge paint. It uses
the red channel to suppress green runoff, measures the fall in brightness
towards the verge and requires usable samples along at least 60% of each
stretch. These 13 strips are lower-confidence estimates. Other kerbs
may be missing. Their colour, individual blocks and construction cannot
be determined reliably from this photo.

One uncertain section is the left edge near station 476 m. As a check,
sampling GSI's 2021 annual PNG tiles at the same locations retained all
13 runs. The annual and seamless fits agreed within 10 cm at 700 of 718
shared stations. The other 18 all fell in the same run (448–506 m).
Near 476 m the annual image produced readings beyond the 2 m cutoff
and the interpolated width differed from the seamless fit by up to
0.67 m. Both versions use the same underlying photography. The comparison
measures how much the fit changes with image processing.

**Reading the result.** `left_kerb_m` and `right_kerb_m` are distances
from the lap reference line. Subtract the corresponding `left_m` or
`right_m` to get the footprint width outward of the approved asphalt.
The result can include the painted margin. A blank means the survey
makes no claim at that station. Where `*_limit_type` is `kerb`, the
display limit follows the outside of the footprint. Elsewhere the display
uses the nominal edge paint allowance. `*_limit_assumed` remains set
because paint width is unknown. These marks describe the dated images
and do not establish current race limits.

The 2D outlines and 3D strips come from the same station runs. A strip
continues the road's bank across the footprint. The tables leave kerb
kind, profile and height empty. The 1 m and 5 m elevation grids cannot
resolve the shape of individual blocks. The simulator's driving lines,
tyre model and surface inputs stay unchanged. To reproduce these strips,
run the corresponding survey and map commands above with the cached
imagery from the listed dates.

## The package's circuit maps

`just tire-lapsim survey-map [LAYOUT]` and `just tire-lapsim survey-map-3d
[LAYOUT] [--terrain]` build the assets of the circuits with the same code
(`lapsim/survey_map.py`, `lapsim/survey_map3d.py`; what differs between the
circuits is a `Circuit` there: the plane, the attribution and credit lines,
the line across the track, the texts). `LAYOUT` is `fuji_gp` (the default,
so the commands without it build Fuji's as above), `okayama_gp`,
`sodegaura`, `suzuka_full`, `motegi_full` or `tsukuba_2000`. Each reads its table and its pit lane's (`<table>_pit.csv`)
when present:
with it the assets carry the pit lane, without it they are complete for the
track alone. The readers (`track_outline.py`, `track3d.py`, numpy only)
choose the circuit from a session's positions (`find_outline`: within 5 km
of the asset's lap gate and on its asphalt). The asset carries the text, credits and gate.

Okayama's assets (`okayama_gp.json`, `3d/okayama_gp.json`,
`3d/okayama_gp_terrain.npz`) are made from `okayama_gp.csv` in plane
rectangular V and carry its attribution (Okayama iBox, GSI, the OSM seed) in
their `attribution` field; every figure drawn from them shows "Track
outline: Okayama iBox (c) Okayama Prefecture (岡山県), CC BY 4.0, processed;
heights: 出典：国土地理院ウェブサイト,
地理院タイル（標高タイル（基盤地図情報数値標高モデル））を加工して作成" (in
3D "Track: ...", and "Terrain: 出典：国土地理院ウェブサイト, ...を加工して作成"),
one source to a line.

- **The outline** (32 kB): the edges and the limits as closed rings
  (Douglas-Peucker to 0.05 m), the 22 kerbs, the pit exit's blend line (two
  runs, s 72-101 and 108-148 m: the table has no line under the footbridge),
  the painted control line at s = 0, and the pit lane (725.2 m): its edges,
  the line right of the fast lane, its six lines across (none a speed-limit
  or control line, so each is labelled "line across the lane") and its two
  joins, the entry at track s 3015-3067 and the exit in the track's mouth
  at track s 80.1-91.3 (the lane's last 11 m). **No painted line is
  drawn**: its width is not measured at Okayama, and `meta.paint` says so;
  the limits are the table's, which take 0.26 m of paint everywhere
  (assumed).
- **The 3D track** (72 kB): 1,127 of the 3,695 stations, so that linear
  interpolation is within 0.049 m in plan and 0.036 m in height of every
  surveyed station; the kerbs as widths (to 0.009 m), the blend line as an
  offset; the pit lane the same way, 373 of its 726 stations (0.050 m in
  plan, 0.017 m in height, 0.010 m in width). Heights are GSI's (the 2024
  revision; `meta.heights`). The kerbs are drawn flat on the road's plane:
  their kind and heights are not measured here.
- **The terrain** (319 kB, 35,528 vertices, 66,071 triangles): GSI's 1 m
  model (`dem1a_png`, zoom 17, the tiles the table's heights come from; not
  the iBox grid, which is rounded to 0.1 m and reads 0.28 m higher) on a 5 m
  grid within 150 m of the centre line and inside the lap, joined to the
  road's and the pit lane's edges as Fuji's is (no point above either). It
  reads 35 tiles where the survey reads 14, which `survey-map-3d okayama_gp
  --terrain` fetches into
  `workspace/lapsim/okayama_ibox/gsi/` once (`--offline` fetches none); a
  tile GSI does not have stops the build. **Holes**: GSI's model has no
  height over water. A run of grid points with no height that does not
  reach the grid's border is taken as water and filled flat at the lowest
  height of the points round it (a pond's surface is level and no higher
  than its lowest bank); one that reaches the border would be left out
  (there is none). Six are filled, 200-2,250 m², and each is a pond on the
  orthophoto (read on crops at their centres); four lie inside the lap, the
  two largest (about 2,250 m² each) 70 m east of the pit straight (filled
  at 245.47 m) and in the infield of the southern loop (258.36 m). The
  terrain's `meta.holes` lists each with its place and level, and
  `meta.unfilled_points` is 0. The filled water is drawn as ground.
- Two builds give the same bytes; the tests rebuild the outline and the 3D
  track from the tables and compare them byte for byte, and map synthetic
  laps made from the tables (there are no logs from Okayama). Every station
  of the track's centre line maps to the track; of the pit lane's 726, the
  712 where the table's centre line lies between the lane's edges map to
  the lane, in 2D and in 3D. The other 14 are where it does not: the
  entry's first 8 m (lane s 0-7), where the lane is a wedge widening from
  nothing beside the track's edge and its centre line lies 3 m beyond the
  track, map to neither surface; the exit's last 6 m (lane s 720-725), inside
  the track's mouth, map to the track, as Fuji's lane does at its mouths.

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

At Suzuka the chase camera descends for the lower pass. Depth testing
keeps the nearer road and its markings in front at the crossover.

For Sodegaura, run `just tire-lapsim survey-map-3d sodegaura --terrain` first
if the DEM1A tiles are missing. The `--fetch-photo` command caches a wider
GSI aerial mosaic for the heading-up panel and the 3D terrain. The survey
itself uses its original crop.

It writes `workspace/track_map/LAYOUT_flythrough.mp4` (`--out` to change;
`--at track:S,pit:S,card,closing` writes those frames as PNG instead), at
27 m of track a second. It follows the lap from s = 0, with a one-second
PIT LANE card and pit-lane segment where surveyed, then shows the sources'
full attribution. Each frame shows a 3D chase
view of the tables over the ground model (1:1 vertical, the credit at its
foot), the station's readout and the flags the table sets there, the
elevation profile and a minimap, and a heading-up window of the orthophoto
(60 m across by 104 m along, travel up, the road's left on the left) with the
table's lines on it, beside the same window of Fuji's LiDAR intensity or of
a shaded relief of GSI's heights at Okayama, Sodegaura, Suzuka, Motegi and Tsukuba. Fuji's photo is moved as the
survey moved it (the move is read from the table's header; a cached mosaic
made at another move, or before the move, is made again). The legend, the readout and the
flags show only what the table has. Okayama's assumed limits are dashed.
At Sodegaura, Suzuka, Motegi and Tsukuba the dashed limits follow the
outer side of a mapped kerb or the nominal 0.26 m paint allowance. The
chase view draws each kerb on the extended road plane. The aerial and
relief panels use a translucent overlay. Red and white bands illustrate
the mapped footprint. Their spacing and colours are schematic.
The aerial and 3D overlays distinguish traced, weak or straight-fitted, and
interpolated edges. A dashed violet marker identifies the approximate B2
timing gate. The 3D view omits unresolved paint surfaces. The painted lines across
(the lap's and the pit lane's) are drawn edge to edge square to the line's
reference line at their station, since the tables give no angle: where
Okayama's lane runs across the paint at a slant, near track s 10 and 15, the
drawn lines are tilted against the painted ones. The credits and the
attribution use Noto Sans CJK (`fonts-noto-cjk`) to draw Japanese text.

## Working on the surveys

- **Rebuilt, never edited by hand.** `just tire-lapsim survey-fuji` writes
  `survey/fuji_gp.csv` and `fuji_gp_pit.csv`, and their residual grids;
  `just tire-lapsim survey-okayama` writes `okayama_gp.csv` and
  `okayama_gp_pit.csv`. After any change to them run
  `just tire-lapsim survey-map [LAYOUT]` and `survey-map-3d [LAYOUT] --terrain`
  as well (`fuji_gp`, the default, or `okayama_gp`): the package assets
  under `src/motorsports_data_notebook/data/track_outlines/` are tested to
  rebuild byte for byte from the table (and the pit lane's beside it).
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
