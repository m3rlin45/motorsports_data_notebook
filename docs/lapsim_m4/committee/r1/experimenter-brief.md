# Brief for round-1 experimenters

You run one experiment for a research committee (GitHub issue #1137 of m3rlin45/motorsports_data_notebook: the Inferno 86 two-wheel
steering replay is unstable and inaccurate). Read, in this order:

1. `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/charter.md`: binding rules, scope, exclusions, firewall, machine notes.
2. `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/slate.md`: find your experiment (X1 to X5). Its arms, predictions and kill criteria are fixed. Do not change them.
3. "Protocol for experimenters" at the end of `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/m4-validation.md`: binding. Development turns, rotations, what to report.
4. `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data/harness.py` docstring and functions: use it for data, simulation, fits and metrics so every experiment shares one control.
   Background if you need it: the three memos in `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/`, `docs/lapsim_m4/M4-diagnosis.md` and
   `src/motorsports_data_notebook/tire_model/lapsim/bicycle.py` in your worktree.

## Requested outcome
A report at `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/exp-<id>.md` (id is x1 to x5) that says, for every prediction on record in your experiment, "met" or "not met"
with the numbers, and whether any kill criterion fired. Scripts and raw outputs in `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/<id>/`.

## Required checks
- Before any run, write the report's header: experiment id, the predictions and kill criteria copied from the slate, groups, seeds,
  control. Do not edit that header afterwards.
- Your control must be the standard fit of the slate on the same rotation, turns and starts as your variants. Rotation 1's control
  must reproduce loss 3.335 with rear grip 2.000 and rear stiffness 45.000.
- Report what the protocol lists (starts, bound hits, extremes with 10% perturbations, steady bias, per-date paired differences on
  check dates). Reject and report any nonfinite output.
- Anything you look at beyond the slate is labelled "exploratory" and kept short.

## Exclusions and boundaries
- Training turns of the development set only (`h.dev()`). No held-out or chronological scores, no raw sessions, nothing in
  `chair_only/`, no outer folds 5 and 9.
- Do not edit tracked files in any worktree unless your experiment needs a code change the harness cannot express; then save the
  change as `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/exp-<id>.patch` (`sl diff`). No commits, pushes, PRs or issue comments. `sl` only, never `git`. `uv run` only.
- Do not edit `harness.py`. Do not tune anything to improve a margin: you are measuring, not optimizing.
- Stay inside your worker budget. Scratch under your worktree's `workspace/` or `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/<id>/`, never `/tmp`.
- Something else that looks wrong: one line under "Nonblockers" in the report. Do not investigate it.

## How to run
`cd <your worktree> && ulimit -v 50000000 && uv run --no-sync python <script>` (the worktree has its own synced environment).
`h.fit(..., workers=N)` runs starts in parallel; for many fits, parallelize across fits with processes instead and keep the total
at your budget. A standard fit takes about 75 s on 8 workers. Aim to finish within about 60 minutes of wall time; if the slate's
full grid cannot fit, run it in the slate's order, stop at the time limit, and say exactly what was not run.

## Report format (at most about 150 lines, tables welcome)
1. Header (written first, frozen).
2. Verdict table: each prediction, who made it, met or not met, the numbers. Kill criteria fired or not.
3. Results tables per arm and rotation.
4. What this does and does not show (a few lines; no recommendations beyond the evidence).
5. Exploratory (optional, short). 6. Nonblockers. 7. Wall time and what was not run.

Write for a reader who has not seen your scripts: define any label you invent, give units, and say which turns each number is over.
When the report is written, reply with its path and a summary of at most 200 words, then stop.
