# Brief: PR B, measured turn classes as an opt-in of `check-turns`

You are implementing one commit for a handover. Work only in the worktree `/home/dev/worktrees/motorsports_data_notebook/m4-y3`
(always `cd` to it by absolute path). It is a Sapling worktree at commit 81f33cfaea31, the top of the M4 PR stack (#1138 to #1152).

## Requested outcome

One commit on top of 81f33cfaea31 that adds, without changing any default behaviour of the gate:

1. **In `src/motorsports_data_notebook/tire_model/lapsim/turns.py`**, small pure functions with the committee's rules:
   - `grip_kind(g)`: "gentle" if g < 0.5, "near limit" if g >= 0.8, else "medium". `windows()` must use it (same output as today).
   - `slide(t, steer, yaw)`: True if, for 0.2 s or more in a row, |steer| > 30 deg and |yaw| > 5 deg/s with opposite signs.
   - `reverses(t, yaw)`: True if yaw > 5 deg/s for 0.2 s or more in a row **and** yaw < -5 deg/s for 0.2 s or more in a row.
   - `measured_kind(kind, grip, t, steer, yaw)`: "slide" if `slide`; else if kind is "direction change" and not `reverses`, the
     grip-level class `grip`; else `kind` unchanged. (So a direction change needs the steering past 30 deg both ways, which
     `windows()` already tests, and a yaw reversal. Nothing is moved into "direction change".)
   - A run's duration is its number of consecutive samples times the median sample step of `t`; "0.2 s or more" is
     `duration >= 0.2 - 1e-9` (five samples at the 0.04 s position clock). Use `samples.runs`. Steering in degrees, yaw in deg/s.
   - Name the three numbers as module constants with a one-line comment each giving the source: 30 deg is the direction-change
     threshold already in `windows()`; 5 deg/s is above gyro noise (99.9% of sample scatter within 2.2 deg/s); 0.2 s is five samples.
2. **In `turn_score.py`**:
   - `_windows` also yields `grip=turns.grip_kind(...)` for every turn, computed from the same lateral g and mu as `turns.windows`
     (95th percentile of |lat_g| over the window, divided by `sig.info["mu"]`).
   - `check_turns(root, workspace, tracks, workers, experiment=None, classes=None)`. With `classes="measured"`: after the
     fold's gyro calibration in `_split` (where each turn's `yaw` is final), every row's `kind` becomes
     `turns.measured_kind(...)`; rows whose kind is "slide" are dropped from the training rows (tires and formula are fitted
     without them) and stay in the held rows, scored and reported as their own class. With `classes=None` everything is as today.
   - `_errors` also returns `rate`, the sum of squares of the measured yaw rate over the turn's fixes.
   - `_report`: the gate stays exactly as it is (four classes, each within 0.25 deg/s of the formula; a "slide" row is never
     gated and is not counted in the four). Add to every row of the first table two descriptive columns: the model's and the
     formula's error as a percentage of the measured turn rate, 100 * (mean over dates of RMSE) / (mean over dates of the RMS of
     the measured yaw rate), same fixes (`_daily` already gives the date-averaged root mean square of a sum-of-squares column).
     Add a row "all" per car (descriptive, no gate), and with measured classes also a row "all without slides".
   - With `classes` set, the report tag and the fits file name must differ from the default's so the default's outputs are not
     overwritten (follow what `experiment` does; both may be set together).
3. **In `cli.py`**: `check-turns --classes measured`.
4. **Tests** in `tests/tire_model/lapsim/test_turns.py` and `test_turn_score.py`, synthetic signals only:
   boundaries of each rule (4 samples no, 5 samples yes; 30 deg and 5 deg/s exclusive; same-sign steering is not a slide;
   a direction change without a reversal takes its grip class; a turn of another class that reverses keeps its class; slide takes
   precedence), `windows()` unchanged, slides dropped from training and kept in held rows, the gate unchanged by a slide row,
   the percentage columns on a hand-computed case, and the default path byte-for-byte as before where an existing test covers it.

## Required checks (all must pass; report the commands and their last lines)

- `uv run --no-sync pytest tests/tire_model/lapsim/test_turns.py tests/tire_model/lapsim/test_turn_score.py tests/tire_model/lapsim/test_bicycle.py -n 8`
- `uv run --no-sync black --check src/ tests/ scripts/` (line length 100)
- `uv run --no-sync mypy src/ scripts/` (run it under `flock -o /home/dev/worktrees/motorsports_data_notebook/.heavy.lock`)

## Exclusions and boundaries

- **Never run `check-turns`, `scripts/resume_m4.py` or any scoring on real telemetry.** That would be a held-out read the owner has
  not authorised. The change is validated by unit tests only; say so in the commit message.
- Do not open `chair_only/` in the committee directory. You do not need the committee directory at all except to write your report.
- Do not change thresholds, the gate, defaults, `bicycle.py`, the docs, or anything outside the files named above.
- Sapling only (`sl`), never `git`. `uv` only, never `pip`. No machine-specific settings (ulimit, thread counts) in code or messages.
- Commit once in the worktree with `sl commit` (new test files need `sl add`). Do not push, do not create a PR, do not rebase.
  Commit message: a short imperative subject in the style of the stack ("Expose ... as an Inferno 86 experiment"), a body that
  says what the option does, that defaults and the gate are unchanged, and that it is covered by unit tests only and has not
  been run on telemetry; then these two last lines exactly:
  `Co-Authored-By: Claude Fable 5.2 <noreply@anthropic.com>`
  `Claude-Session: https://claude.ai/code/session_0158hmKxrj1oxHzfxCrjk6RA`
- If something in this brief cannot be done as written, stop and say what and why in the report; do not widen the scope.

## Report

Write `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r6/handover/pr-b-report.md` (at most 40
lines): the commit hash, the files changed, each check's command and result, any deviation from this brief, and anything a reviewer
should look at. Then stop. Your final message can be one line pointing at the file.
