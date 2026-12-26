# Round 1 brief for committee members

You are one of three experts on a research committee chaired by the lead agent. Read `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/charter.md` first: it binds you.
Then read `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/baseline.md`, the handoff `docs/lapsim_m4/README.md`, `M4-diagnosis.md`, `M4-report.md` and the code, all in
`/home/dev/worktrees/motorsports_data_notebook/m4-base` (read-only for you: do not edit tracked files there).

## Your task this round

Write a memo at `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/<your-name>.md` with **at most five hypotheses**, ranked, about why the two-wheel steering replay is
unstable and inaccurate, seen from your speciality. Work independently: do not read the other members' memos this round.

For each hypothesis give:
1. **Claim** in one sentence.
2. **Mechanism**, with the evidence you checked yourself (cite `file:line`, a CSV column, or a number you computed) kept apart from conjecture.
3. **Prediction**: a number or direction that would be observed on training turns if it is true.
4. **Test**: concrete enough to hand to an experimenter who has not read your memo: what to change or compute, on which training
   folds, with what control, and a rough cost. Training-fold quantities only (see the charter's firewall).
5. **Kill criterion**: the result that would make you drop it.
6. **If true**: what change to the model, the inputs or the fit it implies, and whether that change is within #814's specification
   or needs the owner's decision.

Then a short section "What I would not spend time on", and "Nonblockers" (one line each, no investigation).

## What you may run

- Light read-only analysis: the evidence CSVs in `docs/lapsim_m4/`, `workspace/lapsim/m4/held.csv` (already-computed scores of the
  saved fits), and training turns through `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data/loader.py` (read its docstring). Simulating single turns or small batches
  with `bicycle.simulate` at given parameters is fine. Put scripts under `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/<your-name>/`.
- Run Python as `cd /home/dev/worktrees/motorsports_data_notebook/m4-base && ulimit -v 50000000 && uv run --no-sync python <script>`.
- Budget: 4 CPU cores, no optimizer fits, nothing longer than about 10 minutes. Real experiments go to experimenters.
- Do not compute new held-out scores, and do not touch `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/chair_only/`.

## Questions the chair wants checked, not conclusions (any of them may be wrong)

- In every "stable", "curve", "sample" and "equal" fit the rear grip and rear stiffness sit at their upper bounds (2.0 and 45/rad).
  What is the steady-state steering law of this two-wheel model, and how does it relate to the simple formula in `turns.py`?
  What does the fit gain by making the rear rigid, and would the loss keep falling if the bounds were raised?
- `turn_score._score` fits the simple formula separately for each setup period (A, B, C), while `bicycle.fit` shares ratio, delay and
  the rear tire across periods. The gentle-turn miss is largest in period B, where the gyro installation also changed.
- `bicycle._inputs` (recorded-speed mode) infers tire demand from d(speed)/dt plus grade, with zero drag, and splits all deceleration
  by the brake bias; `_integrate` imposes the recorded total speed as forward speed `u` at every stage.
- 260 of the 279 extreme simulations in #1140 were at Sodegaura. Bank, grade, speed range, or something about the data there?
- The gyro is scaled against GPS yaw (about 0.874 before scaling from 2025-06) and aligned in time per session; the model has one
  fitted pure steering delay.

## Your return message

Reply to the chair with the memo's path and a summary of at most 250 words: your ranked hypotheses in one line each, and the single
experiment you would run first.
