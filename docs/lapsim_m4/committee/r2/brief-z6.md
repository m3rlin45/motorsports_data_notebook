# Brief for Z6: the load law as an opt-in in the repository code

You are an implementer for the M4 turning committee (issue #1137 of m3rlin45/motorsports_data_notebook). Read
`/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/charter.md` first (binding), then experiment Z6 in `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/slate.md`.

Worktree: `/home/dev/worktrees/motorsports_data_notebook/m4-impl` (commit 81f33cfaea31, the top of the M4 stack, environment synced).
Budget: 2 CPU cores.

## Requested outcome
A working-copy change (no commit) in that worktree, saved as `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/exp-z6.patch` (`sl diff`), and a report
`/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/exp-z6.md`:
1. `src/motorsports_data_notebook/tire_model/lapsim/bicycle.py` gains the load law as an opt-in: axle stiffness and axle grip equal
   to their static value times (axle load / static axle load) to a power, one power for stiffness and one for grip, both 1.0 by default.
   Follow the style of the existing opt-in "curve" (`Tire.fourth_power`, `_curve_forces`): small, no new module, the force function
   stays swappable with the same signature (M5 replaces it), recorded-speed and pedal modes both work.
2. With the defaults, every output is unchanged bit for bit (the existing tests and the committee's harness check this:
   `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data/harness.py` holds a reference copy of the integrator with the switches; `h.options(p, q)`).
3. #814's checks in `tests/tire_model/lapsim/test_bicycle.py` also run with both powers at 0.5 (parametrize the existing tests
   where that is natural, do not duplicate them): match with M3's replay within 1e-9 with no steering and both tires under their
   limit; mirrored steering gives mirrored motion within 1e-9; a steady turn within 0.1% of its exact solution (derive what the
   new law changes: on the flat at constant speed the loads are static) and step halving within the tolerances in #814; front and rear
   forces add up to the total force and moment within 1e-9 and neither passes its grip limit; full steering with full brake or
   full throttle from 8 m/s to top speed gives finite motion; changing measured motion after the first sample changes no
   prediction; both hand-over swaps. Read issue #814 for the exact wording:
   `gh issue view 814 -R m3rlin45/motorsports_data_notebook --json body -q .body`.
4. A check script (not a repo test) showing that the patched `bicycle.simulate` with both powers 0.5 reproduces the harness's yaw
   rate at `h.options(0.5, 0.5)` within 1e-9 deg/s on rotation 1's draw `h.draw(h.rotation(h.dev(), 1)[0], 40, 814)` at a
   plausible parameter set (ratio 15.7, delay 0.065, rear grip 2.0, rear stiffness 35, front grip 1.3, front stiffness 27).

## Required checks
- `cd <worktree> && ulimit -v 50000000 && uv run pytest tests/tire_model/lapsim -q` passes; the repo's static checks pass on the
  files you touched (find the recipe in the `justfile`; ruff and mypy).
- The report lists each of #814's checks at powers (1, 1) and (0.5, 0.5): pass or fail with the number.

## Exclusions and boundaries
- No default changes, no change to any published number, no new CLI experiment name yet (the fit procedure is not frozen; a later
  step adds it), no change to `turn_score.py` or the docs. Do not touch `desktop_app_cs/`, `tire_pressure_calculator/` or the cloud.
- Read the repo's `AGENTS.md` before editing. Add a test only where it catches a regression the existing tests would miss.
- No commits, pushes, PRs or issue comments. `sl` only, never `git`. `uv run` only. Never write machine settings (ulimit,
  thread counts) into code, docs or the patch.
- Something else that looks wrong: one line under "Nonblockers" in the report; do not investigate it.

When the patch and the report are written, give the report's path in your last message and stop.
