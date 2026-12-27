# Round 4: common brief for experimenters (chair)

You test one pre-stated hypothesis for the M4 research committee and write a report. You do not widen the question.

## Read first (in this order)
1. `cycle2.md` (target, the fixed figure, what is unchanged, approval boundaries) and `charter.md` (the original rules).
2. `r4/brief.md` (what was measured before this round) and `r4/slate.md` (all seven experiments and the chair's rulings).
3. Your own brief `r4/brief-<id>.md` and the memo sections it names.
All under `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee` (the "committee directory").

## Requested outcome
A report `r4/exp-<id>.md` in the committee directory, with raw outputs and scripts in `r4/<id>/`. Then stop.
Do not message results to anyone: the file is the record.

## Required checks
- **Header first.** Before any run that produces a scored number, write `r4/<id>/header_frozen.md`: mechanism, arms (name the
  candidate arm if your brief has one), the prediction as numbers in the figure's rows, the kill, seeds, and the tables you will
  report. Then `sha256sum header_frozen.md > header.sha256`. Do not edit the header afterwards; put changes of plan in the report.
  Debugging before the header is allowed on at most 200 turns of rotation 1's fit frame.
- **Scoring.** `data/merit.py` only (`merit.merit(table)`), on the development check dates of the three rotations
  (`harness.rotation(harness.dev(), k)`: fit on the fit frame, score the check frame). Report all seven rows, plus runs of 0.3 s
  or more (136 turns) and 0.12 to 0.3 s (252 turns) from `merit.windows().counter_s`, each with turns, dates and the pooled value,
  and direction changes with and without flagged turns.
- **Against V1.** Paired differences per date against V1 on the same turns, with a bootstrap over dates (2,000 resamples).
  V1's per-turn squared errors: `chair_target_dc.pkl` (column `sse`) or `r2/z3/eval/V1_r{k}_814.pkl` (`["check"]`, and
  `["xs"]` for its fitted values). A re-simulation of V1 must reproduce 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4.
- **Model arms also report:** the gate (four types, model minus formula in deg/s on check dates, limit +0.25; direction changes
  with and without flagged turns); values at bounds; agreement of the eight starts; simulated |sideways speed| > forward speed at
  the fit and at ratio and front grip +-10%, split by gripping and sliding; a confusion table of the frozen flag applied to the
  simulated yaw against the measured flag (hit within 0.5 s, miss, false alarm on a gripping turn) with the onset time error of hits.
- **Fit procedure for model arms:** V1's, unless your brief says otherwise: `data/candidate.py` with `A`, rear grip 2.0, rear
  stiffness 35, score loss, 40 turns per cell, seed 814, eight starts, 200 evaluations. Seeds 815 and 816 only for a named
  candidate arm that survives its kill on seed 814.
- **Causal inputs only.** The prediction at time t uses inputs up to t. Never inputs: gyro and `raw_yaw`, accelerometers,
  `lat_g` and its variants, `lat_tyre`, `course`, `x`, `y`, `lap`, turn type, `counter_s`, `swing`, `group`,
  session or circuit identity. Measured signals may label, stratify a fit draw or weight a loss on fit dates, and may be
  diagnostics. No centred smoothing of steering or pedals. `course` is in radians.

## Exclusions and approval boundaries
- Development data only: `data/loader.py`, `data/harness.py`, `data/candidate.py`, `data/merit.py`, `data/dev_extra.pkl`.
  Never open `chair_only/`. No held-out or chronological score of anything.
- `data/` and `r1/` to `r3/` are frozen: do not edit them. New physics or fit code goes in a new module under `r4/<id>/`
  that imports the harness.
- Your worktree is `/home/dev/worktrees/motorsports_data_notebook/m4-<id>` (its environment is already synced). Run from it with
  `cd <worktree> && ulimit -v 50000000 && uv run --no-sync python <script>`. Do not change tracked files, do not commit, push,
  open or edit PRs, or comment on issues. `sl` only, never `git`; `uv run` only, never pip. The project environment has no
  scikit-learn: `uv run --no-sync --with scikit-learn` is allowed for a learner. Do not enter any other worktree.
- Stay within the worker count in your brief (32 CPUs are shared by seven experiments). Scratch goes under `r4/<id>/`, never `/tmp`.
  No machine settings (ulimit, thread counts) in scripts or the report.
- Something probably wrong but not blocking: one line under "Nonblockers". Do not investigate it.
- If the brief cannot be carried out as written, say so in the report and stop; do not substitute another experiment.

## Report format (`r4/exp-<id>.md`)
1. **Summary, at most 25 lines:** verdict on the prediction and on the kill, the headline table, and what the committee should
   conclude. Numbers a reader can check against your output files.
2. What was run (scripts, seeds, turns, dates, wall time), deviations from the header.
3. Tables named above. 4. Limits. 5. Nonblockers.

## Amendments after the authors' wording sign-off (these override the text above)

- The sign-off files `r4/kill-sign-m4-numerics.md`, `r4/kill-sign-m4-physics.md` and `r4/kill-sign-m4-validation.md` are part of your
  brief. Read the entries for your experiment. Where one gives an exact reading of a prediction or kill, your header uses that reading.
- Causal inputs: "As shipped, the effort is a centred difference of speed over one fix and inputs are interpolated between fixes;
  that stays." "Track position is used only through the bank and grade the harness already supplies. Parameters per setup period stay."
- Against V1: "A level is quoted with its interval."
- Model arms: "A sliding row that moves by more than 3 under ratio or front grip +-10% is a fit on a cliff: report it."

