# Tire Pressure Calculator

[Open the calculator](https://tires.inferno.racing/) on desktop or mobile. The site works offline after its first successful load.

**Circuit Prediction** opens by default. Choose track, car, one compound for
all four corners, condition, lap, ambient, cloud cover and target time
(m:ss.s). The warmup model predicts hot temperatures per corner. Targets
start at per-car median temperatures and team pressures by car and compound
(`data/tire_dataset/hot_pressure_targets.yaml`). `TargetMemory` restores edits
by car, compound and condition until Reset.

**Preview** plots gauge pressure from pit exit with lap ticks and a dashed
target. Scroll from 1.5 times the target lap to five times it. **Setup**
returns to the cards. **Manual** uses Gay-Lussac’s law per corner. Enter
current and target hot temperatures (°C) and hot pressure (bar) to get
cold gauge pressure.

For [simulated entries](../docs/tire_model.md) (§2.7), the footer credits GSI.
Pace warnings beyond logged times or the limit still allow predictions.
If a saved car or track has no simulation, the calculator keeps the selection
visible and shows no prediction. Choose a supported combination to see pressures.

The Python predictor is the reference for the JavaScript model. The web build
packages the committed `tire_model.json`. From the repository root, regenerate the
fixture after changing predictions or retraining the model, then run the web tests.

```bash
uv run --extra tire-etl --extra tire-model scripts/regen_tire_predict_fixture.py
just tire-web-test
```

For local UI development, run `just tire-web-serve` and open the URL it prints.
Translations live in `web/js/strings.js`. If they introduce new glyphs, rebuild the
bundled Japanese font with
`uv run scripts/regen_tire_web_font.py --cache-dir /tmp/tire-web-font`.

See [AGENTS.md](AGENTS.md) for translation rules.
