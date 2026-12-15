# Fuji GP survey (`data/lapsim/survey/`)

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

## The surface off the plane: `*_residual.npz` (optional)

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

## Attribution: VIRTUAL SHIZUOKA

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

## Working on the survey

- **Rebuilt, never edited by hand.** `just tire-lapsim survey-fuji` writes
  `survey/fuji_gp.csv` and `fuji_gp_pit.csv`, and their residual grids. After any change to them run
  `just tire-lapsim survey-map` and `survey-map-3d --terrain` as well: the
  package assets under `src/motorsports_data_notebook/data/track_outlines/`
  are tested to rebuild byte for byte from the table.
- **The raw tiles are not committed.** The LiDAR tiles and the orthophoto
  stay in `workspace/lapsim/vshizuoka/` (5 GB; the licence would allow
  them, their size does not).
- **Attribution travels with the numbers.** Anything shipped from the
  table carries Shizuoka Prefecture's CC BY 4.0 attribution: the table's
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
