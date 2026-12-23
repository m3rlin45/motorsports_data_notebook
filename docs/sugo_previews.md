# Sportsland SUGO survey previews

The inspection files read the committed course and pit lane surveys in
`data/lapsim/survey/` and the package's SUGO plan and terrain assets.
Generate them from the repository root using the project environment.
The [shared circuit preview tool](survey_previews.md) also supports the seven other surveys. The SUGO command below remains available for compatibility.

## Interactive files and corner figures

~~~sh
uv sync --extra app --extra tire-etl --extra tire-model
out=workspace/track_map/sugo
uv run --extra app --extra tire-etl --extra tire-model \
    python scripts/survey_sugo_previews.py --out-dir "$out"
~~~

The exporter downloads the four Miyagi Prefecture ZIP sheets and GSI
photo tiles into `workspace/lapsim/sugo/` on the first run. For an
already populated cache, add `--offline`. Use `--cache DIR` to read
a different cache with the same directory structure.

- `sugo_aerial.html` embeds the aligned 2023 Miyagi orthophoto, its
  original georeferencing and the 2022 GSI reference on the same
  coordinate frame as the road, kerbs and pit lane. Choose a photo and
  an optional comparison image. Move the split position slider to
  reveal either image at the current view. Pan, zoom and corner
  shortcuts are shared across all images.
- `sugo_turns_miyagi.png` and `sugo_final_corner_miyagi.png` show
  the registered 20 cm orthophoto with surveyed edges, kerb outlines,
  metre station labels and scale bars. The corresponding filenames
  without `_miyagi` show the same survey over the GSI reference.
- `sugo.html` contains interactive 3D terrain, the plan and the
  elevation profile, with local Plotly JavaScript. It can be made
  without cached imagery using `--only profile`.

All HTML files can be opened directly from disk. They require no
web server or network connection. The original and registered Miyagi
images retain the 20 cm output grid. The GSI layer uses the survey's
0.5 m raster grid. The image adjustment is relative to the GSI photo.
The survey paths remain in the GSI coordinate frame (EPSG:6678).

Recreate the relative image registration measurements and the
validation report with the same cache, then re-measure selected kerb widths.

~~~sh
uv run --extra app --extra tire-etl --extra tire-model \
    python -m motorsports_data_notebook.tire_model.lapsim.survey_sugo_miyagi \
    --offline --report "$out/sugo_registration.json"
uv run --extra app --extra tire-etl --extra tire-model \
    python scripts/survey_sugo_kerb_widths.py --offline
~~~

The [survey README](../data/lapsim/survey/README.md#sportsland-sugo--international-racing-course)
describes the sources and processing. The Miyagi orthophotos use CC BY 4.0 and the exported figures carry both Miyagi
Prefecture and Geospatial Information Authority of Japan attribution.

## Offline browser checks and screenshots

Install Playwright's Chromium once, then exercise the offline files
and capture the default aerial map, T1, the split comparison and
the 3D/plan/profile page. The browser test checks imagery switching
and comparison, all corner jumps, layer toggles, pan, zoom and reset,
3D rotation and legend interaction, and that no external requests
are made.

~~~sh
uv run --with playwright playwright install chromium
uv run --with playwright python scripts/check_sugo_previews.py "$out"
uv run --extra app --extra tire-etl --extra tire-model \
    pytest -q tests/test_survey_previews.py
~~~

The browser script writes `sugo_aerial_overview.png`, `sugo_aerial_t1.png`,
`sugo_aerial_compare_t1.png` and `sugo_maps.png` in the same output folder.
Use `--chromium PATH` to select an existing Chromium executable, or
`--only aerial` / `--only profile` for an individual check.

## Full course overview and flythrough

The existing survey and flythrough commands reproduce the other SUGO
previews. Fill the base cache by rebuilding the survey into the preview
directory (use `--offline` on subsequent runs with the cache present).
The committed survey and its generated package assets supply the
geometry for the flythrough.

~~~sh
uv run --extra app --extra tire-etl --extra tire-model \
    python -m motorsports_data_notebook.tire_model.lapsim.survey_sugo \
    --out "$out/sugo.csv" --overview "$out/sugo_course.png"
uv run --extra app --extra tire-etl --extra tire-model \
    python -m motorsports_data_notebook.tire_model.lapsim.survey_sugo_pit \
    --out "$out/sugo_pit.csv"

# Rebuild both package map formats and fill the terrain DEM cache.
mkdir -p "$out/3d"
uv run --extra app --extra tire-etl --extra tire-model \
    python -m motorsports_data_notebook.tire_model.lapsim.cli \
    survey-map sugo --table "$out/sugo.csv" --out "$out/sugo.json"
uv run --extra app --extra tire-etl --extra tire-model \
    python -m motorsports_data_notebook.tire_model.lapsim.cli \
    survey-map-3d sugo --table "$out/sugo.csv" --terrain \
    --out "$out/3d/sugo.json" --terrain-out "$out/3d/sugo_terrain.npz"

# Fill the wider photo cache used by the flythrough.
uv run --extra app --extra tire-etl --extra tire-model \
    python scripts/survey_flythrough.py sugo --fetch-photo

# Render the back straight and pit exit stills from the cache.
uv run --extra app --extra tire-etl --extra tire-model \
    python scripts/survey_flythrough.py sugo --at track:1500,pit:823 --png-dir "$out"
mv "$out/sugo_track_001500.png" "$out/sugo_back_straight.png"
mv "$out/sugo_pit_000823.png" "$out/sugo_pit_exit.png"

# Render the complete lap and pit lane.
uv run --extra app --extra tire-etl --extra tire-model --with imageio-ffmpeg \
    python scripts/survey_flythrough.py sugo --out "$out/sugo_flythrough.mp4"
~~~

The default flythrough uses the GSI photo and 1 m elevation model.
For the registered 2023 Miyagi orthophoto, fill the Miyagi cache with
the preview command in the first section and the ground cache with the
`survey-map-3d` command above. Then render the aligned 20 cm imagery
in both the aerial panel and the 3D terrain colours.

~~~sh
uv run --extra app --extra tire-etl --extra tire-model --with imageio-ffmpeg \
    python scripts/survey_flythrough.py sugo --miyagi --workers 20 \
    --out workspace/track_map/sugo/sugo_flythrough_miyagi.mp4
~~~

The survey geometry and the GSI 1 m elevation model also supply the
measurements shown in the Miyagi video. The closing card credits the
orthophotos and describes their alignment. Install
Noto Sans CJK if needed for the Japanese source credits. On Linux,
the system package is `fonts-noto-cjk`.

Keep the downloaded imagery, HTML, stills and video outside version
control.
