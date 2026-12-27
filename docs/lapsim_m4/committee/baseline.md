# Baseline: the chair's replay of the saved fits (commit 81f33cfaea31)

`uv run --no-sync python scripts/resume_m4.py` in m4-base finished in 6 min 53 s (exit 0). It replays the 144 saved fits of the two
unfinished "balanced" arms on the held-out dates without optimizing. Outputs: `workspace/lapsim/m4/held.csv`, `daily.csv`.

Checks the handoff asked for, all met: 11,226 distinct windows per arm, 38 dates, 2,260,393 fixes per arm, no nonfinite value,
formula column equal to `docs/lapsim_m4/review.csv` within 5e-9.

Both arms use tanh and the "stable" start grid, on a shared draw of 8 training turns per setup and turn type (96 per fold).
"sample" minimizes pooled error; "equal" minimizes mean RMSE across the 12 setup-by-type groups.

Mean daily yaw-rate RMSE, deg/s, 38 held-out dates (these dates were already used for diagnosis: exploratory).

| Turn type | Turns | Formula | Limit | #1140 published | Stable (#1150) | Curve (#1151) | Sample arm | Equal arm |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Gentle | 1,150 | 1.141 | 1.391 | 2.782 | 1.450 | 1.292 | 1.489 (miss) | 1.235 |
| Medium | 3,439 | 2.036 | 2.286 | 3.566 | 2.080 | 2.036 | 2.148 | 1.964 |
| Near limit | 5,328 | 3.192 | 3.442 | 9.494 | 2.937 | 2.860 | 3.024 | 3.022 |
| Direction change | 1,309 | 6.427 | 6.677 | 11.471 | 5.616 | 5.555 | 5.702 | 5.821 |
| All | 11,226 | 3.951 | n/a | 9.086 | 3.576 | 3.503 | 3.663 | 3.683 |

Unrefitted perturbations (all turns): equal arm ratio -10% 3.899, +10% 3.931, front grip -10% 3.795, +10% 4.692;
sample arm 3.955, 3.806, 3.780, 4.826.

Simulated turns with |sideways speed| > forward speed: equal arm 1 nominal, 1 at ratio -10%, 33 at front grip +10%;
sample arm 0 nominal, 1 at ratio -10%, 41 at front grip +10%.

Selected fits (x0 ratio, x1 delay s, x2 rear grip, x3 rear stiffness /rad, then front grip and stiffness for A, B, C):
- Equal arm: rear grip 2.000 (the bound) in 8 of 9 folds and 1.990 in fold 4; rear stiffness 45.000 (the bound) in all 9.
  Ratio 14.7 to 15.5, delay 66 to 100 ms, front grip A 1.06-1.21, B 1.15-1.27, C 1.23-1.37, front stiffness A 33-41, B 31-37, C 26-28.
  Top-three training losses agree within 1% in 9 of 9 folds; fold 4's best start stopped at the 36-evaluation budget.
- Sample arm: rear at both bounds in 8 of 9 folds. Fold 3's best start stopped at the evaluation budget away from the bounds
  (ratio 12.57, rear grip 1.776, rear stiffness 38.7, front stiffness 19-23) with a lower loss than the at-bound starts
  (3.798 against a third-best 4.270): agreement 8 of 9.

So by the charter's "not a pass" list: the equal arm is inside all four margins on these dates but its rear axle sits on the bounds
in every fold and +10% front grip produces 33 extreme simulations. No candidate exists yet.

Per-date and per-fit detail: `python /home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/chair_verify.py` from m4-base prints it; fits are in `docs/lapsim_m4/M4-balanced.csv`.
