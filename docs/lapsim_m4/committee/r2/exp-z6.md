# Z6: the load law as an opt-in in `bicycle.py`

**Result: done, and every check passes at powers (1, 1) and (0.5, 0.5).** With the defaults every output I compared is
bit-identical to commit 81f33cfaea31. With both powers at 0.5 the patched `bicycle.simulate` reproduces the harness exactly
(difference 0 deg/s on all 476 turns of rotation 1's draw, limit 1e-9).

- Patch (`sl diff`, working copy only, nothing committed): `exp-z6.patch`, on 81f33cfaea31 in
  `/home/dev/worktrees/motorsports_data_notebook/m4-impl`. It touches `src/motorsports_data_notebook/tire_model/lapsim/bicycle.py`
  and `tests/tire_model/lapsim/test_bicycle.py` only.
- Check script and its output: `exp-z6-check.py`, `exp-z6-check.txt`. Default-path comparison: `exp-z6-reference.py`.

## What the patch does

- `Tire` gains `stiffness_power` and `grip_power`, both 1.0 by default, after `fourth_power`. Positional construction
  (the harness, `scripts/resume_m4.py`) is unaffected.
- Axle stiffness and axle grip are `static * (load / static) ** power`, with the arithmetic copied from the harness
  (exact `power == 1.0` branch, static loads `G * share` and `G * (1 - share)`).
- **The two powers travel at the end of the `tire` tuple** that every force function already receives. The force
  function's signature is unchanged, but that tuple now holds six values instead of four.
  - Why: a swapped-in force function (the hand-over tests, M5's replacement) gets the law without any change to the
    integrator, and the law works with the tanh and with the fourth-power curve, in recorded-speed and pedal modes.
  - Cost: a force function that unpacks four tire values must unpack six. Only the test wrappers exist today and they
    pass the tuple through.
- `fit` still fits the shipped law only: it passes 1.0, 1.0. No experiment name, no default, `turn_score.py` and the
  docs are untouched.
- No C# port of `bicycle.py` exists in `desktop_app_cs/`, so there is no parity fixture to regenerate.

## Three things the chair should know

1. **The powers are left out of `Tire`'s repr.** `turn_score._score` writes `str(tires)` into `turn_fits.csv`; with the
   fields in the repr that column would change at the defaults. The step that adds an experiment name has to record the
   powers itself (file tag or columns), because the repr will not show them.
2. **On the flat at constant speed the law is the shipped model**, as the brief says: with no drive, brake or grade the
   loads are static and `(load / static) ** power` is 1. The existing recorded-speed cases therefore test nothing new at
   0.5. They agree with the shipped law to 5e-15 to 1e-14 deg/s rather than exactly, because the harness's rear static
   load `G * (1 - share)` differs from `G - G * share` in the last bit; I kept the harness's form to match it exactly.
   The 0.5 cases in the tests move load instead: a speed swing of 3 m/s (about 0.6 g each way) or a 10% climb.
3. **Equal powers cannot tell the two exponents apart.** With the two powers exchanged in `_forces`, the other
   fifteen cases in `test_bicycle.py` still pass. I added one test, `test_load_law`, with unequal powers (0.5 and 2) at a load
   ratio of 0.25 front and 2.25 rear, for both curves; it fails on the exchanged version (0.552 against 0.822) and passes
   on the patch. The check script also compares with the harness at (0.5, 1) and (1, 0.5).

## #814's checks

All numbers are from `exp-z6-check.py` on the cases of `test_bicycle.py`. "Moving" is the test case with the speed swing;
the shipped law keeps its original case in the tests, and its moving-load numbers are given here for comparison only.

| Check (limit) | (1, 1) | (0.5, 0.5) |
|---|---|---|
| Match with M3's replay, pedal mode, no steering (1e-9 m/s) | pass, 5.7e-14; peak use of a grip limit 0.447 | pass, 5.7e-14; peak use of a grip limit 0.455 |
| Mirrored steering gives mirrored motion (1e-9) | pass, 0 (original case); 0 (moving) | pass, 0 (moving); 0 (original case) |
| Steady turn against its exact solution (0.1%) | pass, +2.5e-12 flat; -3.4e-12 on a 10% climb | pass, +2.5e-12 flat; +8.7e-12 on a 10% climb |
| Steady turn, step halving (0.01 deg/s) | pass, 6.0e-14 flat; 5.4e-14 climb | pass, 6.0e-14 flat; 5.7e-14 climb |
| Moving steering under 1 g, step halving (0.05 deg/s) | pass, 0.00066 at 0.49 g; 0.0033 at 0.59 g (moving) | pass, 0.00057 at 0.51 g (moving); 0.00066 at 0.49 g (original) |
| Front and rear add up to total force and moment (1e-9) | pass, 5.6e-17 brake; 1.8e-15 throttle | pass, 4.4e-16 brake; 1.8e-15 throttle |
| Neither axle passes its grip limit (force minus limit at most +1e-9) | pass; brake: front -2.7e-10, rear +8.9e-16; throttle: front -6.1e-6, rear +1.8e-15 | pass; brake: front +0, rear -0.91; throttle: front -8.1e-6, rear +8.9e-16 |
| Full steering, full brake or throttle, 8 m/s to 85 m/s: finite | pass, 77 + 78 runs finite | pass, 77 + 78 runs finite |
| Measured motion after the first sample changes no prediction | pass, state and forces identical | pass, state and forces identical |
| Hand-over: left-right split gives the same motion (1e-9) | pass, 0 (original); 0 (moving) | pass, 0 (moving); 0 (original) |
| Hand-over: extra moment gives moment / inertia (1e-9) | pass, 0 | pass, 0 (constant speed and zero stiffness: the law has nothing to act on) |

- The grip limit in the limits test is the law's own: grip times `static * (load / static) ** grip_power` per axle.
- How far the law moves the motion on the moving cases, against the shipped law: 12.7 deg/s in the mirror case and
  2.7 deg/s in the hand-over case, so those checks do exercise it. The exact steady turn on the climb differs too
  (12.068 against 12.298 deg/s).
- Full brake at 0.5: the rear axle stays 0.91 m/s² under its limit, because the square-root law leaves an unloaded axle
  more grip than the linear law. The rear limit is reached in the throttle runs.
- Full brake at 8 m/s raises `Unsupported` at both settings, as the existing test expects.
- #814's last check (the best three starts of the published fit agree within 1%) is about the fit and is outside this patch.

## The harness check (item 4)

Draw `h.draw(h.rotation(h.dev(), 1)[0], 40, 814)`, 476 turns; ratio 15.7, delay 0.065, rear grip 2.0, rear stiffness 35,
front grip 1.3, front stiffness 27. The comparison is `bicycle.simulate` against `h.run` on the 5 ms grid.

| Stiffness power, grip power, curve | max abs yaw difference (deg/s) | max over all 14 columns | Finite | Extreme turns | Yaw RMS against the shipped law (deg/s) |
|---|---:|---:|---|---:|---:|
| 1, 1, tanh | 0 | 0 | yes | 1 | 0 |
| **0.5, 0.5, tanh** | **0** | 0 | yes | 0 | 2.74 |
| 0.5, 1, tanh | 0 | 0 | yes | 0 | 2.54 |
| 1, 0.5, tanh | 0 | 0 | yes | 0 | 2.44 |
| 0.5, 0.5, fourth power | 0 | 0 | yes | 0 | 2.87 |

## Defaults unchanged bit for bit

`exp-z6-reference.py` saved 571 arrays before the patch and compared them after it with `np.array_equal`: 0 differ.
- Recorded speed: `simulate` (state and forces) and `predict` on 61 development turns, tanh and fourth power.
- Pedal mode: the 154 full-brake and full-throttle runs of the limits test and the M3 case with and without steering,
  tanh and fourth power.
- `bicycle.fit` on 36 turns (three per setup and turn type) for the shipped fit, "stable" and "curve": losses, fitted
  values and `str(tires)`.
- The harness's own comparison at `h.SHIPPED` is the first row of the table above.

## Required checks

- `uv run pytest tests/tire_model/lapsim -q` on the final patch: **1176 passed, 2 skipped** in 4 min 33 s on one process.
  The two skips are in `test_survey_seed.py` (the survey's cached rasters are not in the worktree).
  `test_bicycle.py` goes from 8 to 16 cases.
- Static checks: the `justfile` has no ruff recipe; its recipes are black (`lint`) and mypy (`typecheck`).
  `uv run black --check` on the two files: unchanged. `uv run mypy src/ scripts/`: no issues in 160 files.
- Not run: the full repository test suite outside `tests/tire_model/lapsim`, and `check-turns` end to end.

## Limits of the patch

- The powers are not validated. Only positive powers are meaningful: at zero axle load a positive power gives zero
  force, and a negative one would divide by zero.
- A swapped-in force function gets the powers through the tuple, but `Tire.fourth_power` is still applied only to the
  built-in force function, as before.

## Nonblockers

- `uv` warns on every run that the `if-necessary-or-explicit` pre-release mode in the project settings is deprecated.
- mypy reports an unused override section in `pyproject.toml` (`respx.*`, `tkinterdnd2.*`).

## Files

- `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/exp-z6.patch`
- `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/exp-z6-check.py` and `exp-z6-check.txt`
- `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/exp-z6-reference.py`
- Scratch (git-ignored): `/home/dev/worktrees/motorsports_data_notebook/m4-impl/workspace/z6/` (`reference.npz`, `pytest.log`)
