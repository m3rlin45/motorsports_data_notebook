# Tire Pressure Calculator

[Open the calculator](https://tires.inferno.racing/) on desktop or mobile. The site works offline after its first successful load.

The cold tire pressure calculator: a manual Gay-Lussac mode (four FL/FR/RL/RR quadrants: current temp °C + target hot temp °C + target hot pressure bar → cold gauge pressure to set) and a Circuit Prediction mode that predicts per-corner hot temps from the fitted tire warmup model (`data/tire_dataset/tire_model.json`), with inputs for track, car, tire compound (forced per-car choice — one tire on all four corners), condition, lap, ambient, cloud cover, and target lap time (m:ss.s text), plus prefill of the corner-card targets (hot temp from the model's per-car medians; hot pressure from the team table `data/tire_dataset/hot_pressure_targets.yaml` per car + compound, copied into `tire_model.json`).

Circuit Prediction is the default mode.

In that mode a Preview button beside the mode toggle (Setup while previewing) swaps the four cards' fields for pressure-over-stint charts (`web/js/chart.js`, data from `predictCornerTrajectory` in `model.js`): time from pit exit on x with a tick per lap, gauge pressure on y, the target as a dashed line, the viewport showing 1.5 × the target lap and scrolling on to five times it.

Corner targets are remembered per configuration (car + compound + condition, `TargetMemory` in the settings JSON): a configuration is prefilled the first time it is opened and after Reset, otherwise the targets the user left for it come back.

Where the prediction reads a simulated entry (`source: "sim"`, the cutover; the reading rules are docs/tire_model.md §2.7), the calculator shows GSI's attribution line under the model-data footer and flags a target lap time outside the car's logged pace or faster than its limit (answered either way); a saved pooled FJ reads the pooled logged entries, with a hint to pick its raw car.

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

The rule for changing it is in `AGENTS.md` in this folder.
