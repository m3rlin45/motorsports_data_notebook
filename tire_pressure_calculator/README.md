# Tire Pressure Calculator

The cold tire pressure calculator: a manual Gay-Lussac mode (four FL/FR/RL/RR quadrants: current temp °C + target hot temp °C + target hot pressure bar → cold gauge pressure to set) and a Circuit Prediction mode that predicts per-corner hot temps from the fitted tire warmup model (`data/tire_dataset/tire_model.json`), with inputs for track, car, tire compound (forced per-car choice — one tire on all four corners), condition, lap, ambient, cloud cover, and target lap time (m:ss.s text), plus prefill of the corner-card targets (hot temp from the model's per-car medians; hot pressure from the team table `data/tire_dataset/hot_pressure_targets.yaml` per car + compound, copied into `tire_model.json`).

Circuit Prediction is the default mode.

In that mode a Preview button beside the mode toggle (Setup while previewing) swaps the four cards' fields for pressure-over-stint charts (`web/js/chart.js`, data from `predictCornerTrajectory` in `model.js`): time from pit exit on x with a tick per lap, gauge pressure on y, the target as a dashed line, the viewport showing 1.5 × the target lap and scrolling on to five times it; the web app only so far.

Corner targets are remembered per configuration (car + compound + condition, `TargetMemory` in the settings JSON): a configuration is prefilled the first time it is opened and after Reset, otherwise the targets the user left for it come back.

Where the prediction reads a simulated entry (`source: "sim"`, the cutover; the reading rules are docs/tire_model.md §2.7), both show GSI's attribution line under the model-data footer and flag a target lap time outside the car's logged pace or faster than its limit (answered either way); a saved pooled FJ reads the pooled logged entries, with a hint to pick its raw car.

Two implementations share the same behavior, strings, and settings JSON shape: the C# Avalonia app (`Core/`, with the `Desktop/` and `Android/` heads) and the static web app (`web/`, deployed to tires.inferno.racing).

The layout, the commands and the rules for changing it are in `CLAUDE.md` in this folder.
