# Flythrough photo layers

The video and still renderer can use the same photo layer as the [circuit
preview](survey_previews.md). The selected image colours the 3D terrain and
supplies the heading-up photo window at its native sampling resolution.
Course geometry, pit geometry, ground elevations and terrain joins continue
to come from the circuit survey.

Omit `--source` for the flythrough's existing circuit-specific imagery.
Specify a key from the circuit preview to choose one photo explicitly.
`--source default` uses the first source in the circuit preview.

| Circuit | Photo keys |
|---|---|
| SUGO (`sugo`) | `aligned` (Miyagi), `raw` (Miyagi), `gsi` |
| Okayama (`okayama_gp`) | `ibox`, `aligned` (GSI), `raw` (GSI) |
| Fuji (`fuji_gp`) | `ortho` |
| Other surveyed circuits | `gsi` |

The photo selection shares the preview's reference frame and local
registration where available. See the [SUGO survey](../data/lapsim/survey/README.md#register-the-2023-photo-to-gsi-for-visual-comparison)
and [Okayama registration](okayama_registration.md) for source credits,
relative registration errors and the limits of those fits. Blank source
sheet margins or untextured far terrain may appear beyond the native
photography coverage.

## Fetch and render

Run from the repository root. These commands populate the source cache
for the wider video crop, then render the selected layer offline.

```sh
uv run --extra app --extra tire-etl --extra tire-model python scripts/survey_flythrough.py sugo --fetch-photo --source aligned
uv run --extra app --extra tire-etl --extra tire-model python scripts/survey_flythrough.py sugo --source aligned --at track:275,track:1500,pit:823,closing --png-dir workspace/track_map/sugo
uv run --extra app --extra tire-etl --extra tire-model --with imageio-ffmpeg python scripts/survey_flythrough.py sugo --source aligned --workers 6
```

`--miyagi` is an alias for `sugo --source aligned`. Both commands use the
same 20 cm photo and produce `sugo_flythrough_miyagi.mp4` by default.
Individual stills retain their usual names. Choose `--png-dir` or `--out`
to keep several source comparisons side by side.

The Okayama survey uses the iBox orthophoto frame. To render its GSI
comparison, first fill the wider GSI source cache and registration inputs.

```sh
uv run --extra app --extra tire-etl --extra tire-model python scripts/survey_flythrough.py okayama_gp --fetch-photo --source aligned
uv run --extra app --extra tire-etl --extra tire-model python scripts/survey_flythrough.py okayama_gp --source aligned --at track:260,pit:20,closing --png-dir workspace/track_map/okayama_gsi
```

The original ground model cache is still required to render either circuit.
`--fetch-photo` fills only image sources; the existing survey map builders
prepare terrain. A rendering command uses the cached source files and
reports a missing-cache command if imagery is absent.
