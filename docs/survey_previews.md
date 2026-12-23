# Circuit survey previews

Generate the inspection pages from the repository root.

~~~sh
uv sync --extra app --extra tire-etl --extra tire-model
uv run --extra app --extra tire-etl --extra tire-model \
    python scripts/survey_previews.py sodegaura
~~~

The generator accepts every layout in the survey circuit catalog.

| Layout | Source photo(s) | Default imagery cache under `workspace/lapsim/` |
| --- | --- | --- |
| `fuji_gp` | VIRTUAL SHIZUOKA orthophoto, 0.20 m, translated onto the LiDAR as recorded in the survey header (`ortho`) | `vshizuoka` |
| `okayama_gp` | iBox orthophoto, 0.25 m, the fixed survey reference (`ibox`); GSI registered to iBox (`aligned`) and GSI original (`raw`), 0.50 m | `okayama_ibox` |
| `sodegaura` | GSI seamless imagery (`gsi`), 0.50 m | `sodegaura` |
| `suzuka_full` | GSI seamless imagery (`gsi`), 0.50 m | `suzuka` |
| `motegi_full` | GSI seamless imagery (`gsi`), 0.50 m | `motegi` |
| `tsukuba_2000` | GSI seamless imagery (`gsi`), 0.50 m | `tsukuba` |
| `autopolis` | GSI seamless imagery (`gsi`), 0.50 m | `autopolis` |
| `sugo` | Miyagi 2023 registered to GSI (`aligned`) and original (`raw`), 0.20 m; GSI survey reference (`gsi`), 0.50 m | `sugo` |

Sources are projected onto the local survey plane. Photo attribution
and survey credits appear in each export. In particular, the fixed
reference at Okayama is iBox, and at SUGO it is GSI. The registrations
affect the comparison imagery. Geometry is read from the survey tables.

The default output directory is `workspace/track_map/LAYOUT/`. It
contains `LAYOUT_aerial.html` for north-up imagery inspection, and
`LAYOUT.html` with an interactive plan, 3D terrain and elevation
profile. Both are self-contained and open directly from disk without a
network connection. The SUGO layout also generates its named corner
figure panels. See [SUGO previews](sugo_previews.md).

The aerial viewer has road, pit lane and kerb layer controls where the
table supplies the geometry, zoom and pan, and station-range jumps
(SUGO has named corners). Where comparison imagery exists, select an
image and optionally move a split slider across two photos with a
shared view and geometry.

The exporter caches the required source photos on first run.
Use `--cache DIR` for another directory in the same structure,
`--offline` to require cached photos, and `--out-dir DIR` to specify
the output folder. The underlying Fuji survey mosaic may leave
white areas outside its downloaded sheets.

The default geometry is the committed road and optional pit table in
`data/lapsim/survey/`. The 3D/plan/profile page uses the committed package
plan and terrain assets under
`src/motorsports_data_notebook/data/track_outlines/`. It requires no
raw raster cache and can be generated separately with `--only profile`.

For aerial comparison of freshly rebuilt tables, pass `--survey-dir DIR`
with `--only aerial`, `--only corners` on SUGO, or a station-range section.
The table names must match the committed `LAYOUT.csv` and optional
`LAYOUT_pit.csv`. The relative photo registrations use the reference
tables for the respective circuits.

## Export a section

The same inspection plot supports any circuit. Supply station limits
in metres as `--section START:END`, repeat for multiple sections, and
optionally choose a source key from the table above. The default
layer is the first listed source.

~~~sh
uv run --extra app --extra tire-etl --extra tire-model \
    python scripts/survey_previews.py sodegaura --offline \
    --section 235:355
uv run --extra app --extra tire-etl --extra tire-model \
    python scripts/survey_previews.py sugo --offline --section 225:355 --layer raw
~~~

The filename is `LAYOUT_section_START_END_KEY.png`. The image includes
surveyed asphalt edges, kerb outlines, stations and a scale bar.
For figures with Japanese credits, install Noto Sans CJK
(`fonts-noto-cjk` on Linux).

## Browser checks and screenshots

~~~sh
uv run --with playwright playwright install chromium
uv run --with playwright \
    python scripts/check_survey_previews.py sodegaura workspace/track_map/sodegaura
uv run --extra app --extra tire-etl --extra tire-model pytest -q tests/test_survey_previews.py
~~~

The browser checker tests both pages offline, including the map
controls, image switching and comparison where available, and 3D
rotation and legend interaction. It captures
`LAYOUT_maps.png`, `LAYOUT_aerial_overview.png` and
`LAYOUT_aerial_detail.png`, plus a split comparison screenshot
where available. SUGO retains its `t1` screenshot filenames.
Use `--only aerial`, `--only profile`, or `--chromium PATH` to
choose one page or a Chromium executable.

Keep downloaded inputs and generated inspection files outside
version control.
