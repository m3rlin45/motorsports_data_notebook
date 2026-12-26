# M4 turning research committee: charter

Issue: https://github.com/m3rlin45/motorsports_data_notebook/issues/1137 (Inferno 86 turning accuracy and fit stability, before M5).
Code and evidence: commit 81f33cfaea31 (top of the stack #1138 to #1152), checked out read-only for everyone at
`/home/dev/worktrees/motorsports_data_notebook/m4-base`. Start with `docs/lapsim_m4/README.md`, then
`docs/lapsim_m4/M4-diagnosis.md`, `M4-report.md`, and the code in
`src/motorsports_data_notebook/tire_model/lapsim/` (`bicycle.py`, `turns.py`, `turn_score.py`).
Specs: issues #792 (M4), #813, #814, #816 (`gh issue view N -R m3rlin45/motorsports_data_notebook --json title,body,comments`).

## Requested outcome

1. An explanation, backed by experiments, of why the two-wheel steering replay is unstable (simulated spins, fits that depend
   on the starting point, parameters at their bounds) and inaccurate (gentle turns over-respond; it barely beats a two-term formula).
2. A frozen candidate (model change plus fit procedure) that fixes it, or a documented "no candidate yet" with what was ruled out.
3. The chair records the outcome on #1137.

## Fixed, not negotiable

- Split: `hash_fold(date, k=10, seed=0)`; everything fitted is fitted without the scored date's fold (steering zero excepted).
- Same turns for model and formula. Score: yaw-rate RMSE per date, dates averaged equally.
- The limit: each of the four turn types within +0.25 deg/s of the simple formula. It is not changed.
- #814's physics checks keep holding (match M3 within 1e-9 with no steering, mirror symmetry, forces add up, finite motion,
  no leak of measured motion after the first sample, swappable force function).
- Repo rule (AGENTS.md): do not tune a term, add a measure or move a pairing to make a gate pass.

## Not a pass

- A fitted parameter sitting at a bound in the selected fit.
- Any simulated turn with |sideways speed| > forward speed, at the fitted values or with ratio or front grip changed by 10%.
- The best three starts disagreeing by more than 1% in training error.
- Nonfinite output anywhere.
- A "two-wheel" model whose rear axle has been made rigid so that it is the simple formula again.

## Validation firewall

- Hypotheses are judged on **training-fold quantities only**: training loss, agreement of starts, bound hits, extreme counts,
  steady-state bias, inner cross-validation inside a training set. Experimenters get training turns only.
- Every hypothesis states, before its test runs: the mechanism, a numerical prediction, and what result kills it.
- Held-out per-type scores of the 38 hash-fold dates are read by the chair only, once per frozen candidate, as confirmation.
  They are never a search signal. (Those dates were already used to diagnose the failure, so even that read is exploratory.)
- The chronological blocks in README.md stay sealed until the committee freezes a candidate. Nobody but the chair computes them.

## Exclusions and approval boundaries

- Out of scope: KK cars' verdicts, M5's four-wheel model, tire heat and pressure, the cloud app, anything outside lapsim turning.
- No change to any default, threshold or shipped model. Changing #814's specification (for example which settings are shared
  across setup periods) is the owner's decision: propose it with evidence, do not assume it.
- Committee members and experimenters do not push, open or edit PRs, comment on issues, or commit. Experimenters leave their
  change as a working-copy diff and save it as a patch beside their report. Only `sl` for source control, never `git`.
  Only `uv run` / `uv sync`, never pip.
- Something probably wrong but not blocking: one line in your report under "Nonblockers". Do not investigate it.
- Committee members report findings and proposals to the chair. They do not assign work or widen scope.

## Stop rule

At most three rounds of hypotheses and experiments. Stop earlier when the committee freezes a candidate, or agrees that no remaining
hypothesis could change the answer. When your own assignment is done, write the report and stop. Do not invent follow-up work.

## Machine

- 32 CPUs and 60 GB shared by everything running here. Each brief gives a worker budget; do not exceed it.
- For local runs prefix commands with `ulimit -v 50000000 &&` (the repo's 10 GB cap fails here). Never write such machine
  settings into code, docs or patches.
- Keep scratch files under your worktree's `workspace/` directory (git-ignored) or the committee directory, never `/tmp`.
- Shell commands use absolute paths, or `cd` and the command in one invocation.

## Where things go

Committee directory: `/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee`
- `charter.md` (this file), `baseline.md` (the chair's replay of the saved fits), `data/` (training-turn files and the loader).
- `rN/<name>.md`: committee memos for round N. `rN/slate.md`: the experiments the chair assigned. `rN/exp-<id>.md` and
  `rN/exp-<id>.patch`: experimenter reports.
