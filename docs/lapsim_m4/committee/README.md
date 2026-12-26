# M4 research committee: the record

This directory is the text record of the research committee that worked on
[#1137](https://github.com/m3rlin45/motorsports_data_notebook/issues/1137) (Inferno 86 turning accuracy) on 2026-12-24 to
2026-12-26. Read [../M4-committee.md](../M4-committee.md) first: it is the summary. This directory is the evidence behind it,
kept as it was written. Nothing here is imported by the package and none of it is checked by CI.

## How the committee worked

Three reviewers (numerical methods, vehicle physics, validation design) wrote hypotheses with a mechanism, a numerical prediction
and a kill criterion before each run. Separate experimenters ran them and froze a header (hashed) before any scored run. A chair
wrote the slates and rulings. The rules are in [charter.md](charter.md) and [cycle2.md](cycle2.md).

## Layout

| Path | What it holds |
|---|---|
| `charter.md`, `baseline.md` | Cycle 1: the rules, the validation firewall and the recovery check of the earlier handoff |
| `r1/`, `r2/` | Cycle 1 rounds: briefs, members' memos (`m4-*.md`), slates, experiment reports (`exp-*.md`) and scripts (`x*/`, `z*/`) |
| `r3/` | Cycle 1 decision: [no candidate frozen](r3/decision.md); the comment posted on #1137 |
| `r2/exp-z6.patch` | The load-law patch, now the commit "Add an opt-in load law to the two-wheel tires" in this stack |
| `cycle2.md` | Cycle 2: the figure of merit, the 10% target, and the owner's rulings of 2026-12-26 |
| `r4/`, `r5/` | Cycle 2 rounds: seven experiments (`exp-y1.md` to `exp-y7.md`), three more (`exp-w1.md` to `exp-w3.md`), [the chair's record](r5/decision.md) |
| `r6/` | The dataset cut by rules: [principles.md](r6/principles.md), [rule_frozen.md](r6/rule_frozen.md), runs `f1/` to `f4/`, example traces |
| `data/harness.py`, `data/candidate.py` | The shared harness and variant V1's fit recipe (score-form loss, pinned rear, start grid) |
| `data/merit.py`, `data/loader.py` | The figure of merit and the training-only loader |
| `chair_*.py` | The chair's scripts: data preparation, reading aids, and the **unrun** held-out and chronological reads |
| `*.sha256`, `chair_only/*-headers/` | Hashes and times of frozen files |

## What is not here

- **No data.** The pickles the scripts read (training turns per fold, held-out turns, extra channels, saved fits and per-turn
  tables, about 7 GB) are derived from the tracked tire dataset and were kept locally. CSV outputs, logs, saved models and files
  over 40 KB are left out as well; reports quote what they used.
- **No held-out or chronological score of any committee variant.** `chair_stage1.py`, `chair_stage2.py` and `chair_chrono.py` are
  written and were never run. Running them is the owner's decision (see the summary).

## Running it again

The scripts were run from a worktree of this stack and name the record's old location,
`/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee`. To run them elsewhere:

1. Copy this directory to `workspace/lapsim/m4/committee` in a checkout of the stack and replace that path prefix in the scripts
   you run (the files are archived unedited so that their hashes still check).
2. Build the caches the earlier handoff describes (`just tire-lapsim maneuver-windows`), then the committee's data, from the
   repository root:
   `uv run python workspace/lapsim/m4/committee/chair_dump.py workspace/lapsim/m4/committee` writes `data/train_fold*.pkl` and
   `chair_only/held_fold*.pkl`; `chair_extra_dump.py` (same argument) writes `data/dev_extra.pkl`.
3. `python data/harness.py` checks that the harness reproduces `bicycle._integrate` bit for bit; `python data/merit.py` checks
   the figure against V1's saved rows once a V1 evaluation exists (`r2/z3/z3_run.py`).
4. The dataset rules: `r6/chair_recut.py`, `r6/chair_rule_score.py`, `r6/f3/f3_classes.py`, then `r6/f4/f4_run.py ROTATION SEED`
   and `r6/f4/f4_score.py` reproduce the working baseline.

Experimenters only ever read `data/`. Keep it that way: `chair_only/` holds the held-out turns.
