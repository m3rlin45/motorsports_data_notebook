# Brief for round-2 experimenters

Round 2 of the M4 turning committee (issue #1137). Everything in round 1's brief still holds
(`/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/experimenter-brief.md`, the charter, the protocol at the end of `r1/m4-validation.md`): development turns only through
the shared harness, frozen header before any run, control reproduced, protocol tables, no held-out scores, no outer folds 5 and 9,
no edits to `harness.py` or `candidate.py`, no commits, pushes, PRs or issue comments, `sl` and `uv run` only, worker budget,
scratch under your worktree's `workspace/` or `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/<id>/`. You are measuring, not tuning.

What is new:
1. `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/slate.md` is the slate: find your experiment (Z1 to Z6). Its "Amendments" section at the end overrides the text above it.
2. `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data/candidate.py` (read its docstring) gives the round-2 pieces: `c.A` (load exponents 0.5), `c.fit(sample, opt,
   loss="score" or "pooled", rear_grip=None or value, rear_stiffness=None or value, stiff_upper=...)`, `c.score_labels`,
   `c.bounds_hit`, `c.reaching`, `c.spread`, `c.screen`. Reference numbers from its self-test on rotation 1, seed 814, 40 per cell:
   V1 (rear grip 2.0, rear stiffness 35) objective 2.6119 on 8 of 8 starts, ratio 15.71; everything free under A: objective 2.5942,
   rear grip 1.476, rear stiffness 35.8 to 38.8, and 58 / 49 extremes at front grip +10% on the fit / check frame.
3. Background: round 1's reports `r1/exp-x1.md` to `exp-x5.md` and the committee's round-2 memos in `r2/`.

Report at `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/exp-<id>.md` (id z1 to z6), same format as round 1: frozen header, verdict table for every prediction and kill
on record (met or not met, numbers), results, what it does and does not show, exploratory, nonblockers, wall time. At most about
150 lines; put full tables in `r2/<id>/`. Aim for 45 minutes of wall time; run in the slate's order and say exactly what was not run.
Your final reply to the chair is the report file itself: write its path in your last message and stop.
