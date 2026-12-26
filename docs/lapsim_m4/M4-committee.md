# M4 research committee: summary for whoever picks this up

State on 2026-12-26. Issue: [#1137](https://github.com/m3rlin45/motorsports_data_notebook/issues/1137), still open before M5.
The evidence is in [committee/](committee/README.md); file names below are relative to it.

## Where it stands

- **No candidate is frozen and no default has changed.** The shipped two-wheel model still fails the gate as #1140 reported.
- **The closest variant, V1,** is inside all four gate margins on development dates and is better than the simple formula on every
  row. It was not frozen in cycle 1 because a pre-registered kill fired (`r3/decision.md`).
- **The owner's target** is a yaw-rate error at or below 10% of the measured turn rate. V1 is at 17.2% on all turns and at 13.3% on
  the working dataset, which excludes slides by a rule on recorded signals. 10% is not reached, and no experiment showed it reachable
  by a model of the car.
- **No held-out or chronological score of any committee variant exists.** Every figure here is from 27 development dates, scored
  on dates the fit did not see. The scripts for the held-out and chronological reads are written and unrun; running them is the
  owner's decision ([#1200](https://github.com/m3rlin45/motorsports_data_notebook/issues/1200)).

## The figure of merit

**Yaw-rate error as a percentage of the measured turn rate:** 100 × (RMSE per date, dates averaged) ÷ (RMS of the gyro's yaw rate
per date on the same fixes, dates averaged). 0% is a perfect match; 100% is no better than predicting that the car never rotates.
It is a reading aid. The gate is unchanged: each turn type within 0.25°/s of the simple formula. Code: `data/merit.py`.

| 27 development dates | All turns | Without slides |
|---|---:|---:|
| Simple formula | 19.7% | 15.8% |
| Shipped law, stable starts (control) | 17.9% | not run |
| V1 | 17.2% | 13.3% |

On the 38 dates of the earlier handoff's held-out comparison (already-scored arms, not new reads): the default of #1140 is 45.5%,
derived from its published errors; the handoff's equal arm 18.5%; the formula 19.8%.

## Variant V1

Axle stiffness and grip proportional to load^0.5; rear grip fixed at 2.0 and rear stiffness at 35/rad; ratio and delay per car;
front grip and stiffness per setup; up to 40 training turns per setup and turn type (seed 814); a loss in the score's own form;
8 starts; 200 evaluations. On development dates nothing is on a bound, 8 of 8 starts agree and there is no extreme simulation at
the fit or at ±10% ratio or front grip.

| Code | Where |
|---|---|
| The load law | `bicycle.Tire.stiffness_power`, `grip_power` (default 1.0, the shipped law), in this stack |
| The fit recipe | `data/candidate.py` and `data/harness.py` in the record only; not yet in `bicycle.fit` (#1200) |

## What the two cycles established

**Cycle 1 (rounds 1 to 3): why the default fails, and V1.** The full account is the first committee comment on #1137.
- Simulated spins need a braking window and a rear grip below a wall set by the load law. Load^0.5 moves the wall from 1.92 to 1.38.
- Gentle turns over-respond as a steady-state error; the load law and the score-form loss each remove part of it.
- Yaw rate does not place the rear axle: any fixed rear grip from 1.8 to 2.5 and any rear stiffness from 30 to 130 fit alike.

**Cycle 2 (rounds 4 and 5): the 10% target.** The chair's record is `r5/decision.md`.
- **Slides carry the error.** Turns where the measured yaw opposes the steering are 3% to 5% of turns and hold about half of V1's
  squared error. The long ones are real slides.
- **A slide is not in the inputs before it starts** (7% to 11% found at a 2% false-alarm rate; `r4/exp-y2.md`).
- **The two-wheel model itself did not improve.** Rear force cut by measured wheel slip, effort booked from the pedals, a rear
  stiffness that falls with force, lateral g as a second residual: all killed (`r4/exp-y4.md` to `exp-y6.md`).
- **A hold through a recognised slide** takes all turns from 17.2% to 15.5% in replay, but the recogniser has to be a trained
  classifier and is worse than V1 at a circuit it has not seen (`r5/exp-w2.md`, `exp-w3.md`).
- **A learned correction** reaches 10.8% only where it has seen the corners; with the corner unseen it is worse than V1 by 4.0
  points on gripping turns (`r4/exp-y7.md`, `r5/exp-w1.md`).
- **Fitting is not the limit.** V1 scores the same on its fit dates as on unseen dates.

| All turns, as measured | Circuits already driven | A circuit never seen |
|---|---:|---:|
| V1 | 17.2% | not run |
| V1 plus a hold through recognised slides | 15.5% | 19.3% |
| V1 plus a learned correction | 10.8% | 17.9% |

## The dataset rules (round 6, owner's rulings of 2026-12-26)

The owner chose to stop fitting to slides and to cut the dataset by simple rules on recorded signals, with no model in the filter.
Record: `r6/principles.md`, `r6/rule_frozen.md`.

1. **Recorded signals only.** A turn's class comes from steering, gyro yaw rate and lateral g, never from a model's error, and the
   formula and the simulator get the same cut.
2. **A slide** is a turn where, for 0.2 s or more, the steering is beyond 30° one way while the car rotates faster than 5°/s the
   other way. **Slides are excluded for now** from fitting and scoring, and reported beside the other rows.
3. **A direction change** needs the steering past 30° both ways (as before) and the yaw beyond 5°/s both ways for 0.2 s each.
   A turn that fails the second test takes its grip-level class.
4. **Nothing leaves the report**, and no circuit, date or corner is dropped.

| Number | Source |
|---|---|
| 30° of steering | The direction-change threshold already in `turns.windows` |
| 5°/s of yaw | Above gyro noise: 99.9% of sample scatter is within 2.2°/s. Counts barely depend on it |
| 0.2 s | Five samples in a row. The one judgement call: 324 turns at 0.12 s, 221 at 0.2 s, 111 at 0.32 s |

**Working baseline** (V1's recipe refitted on these classes, three draw seeds; `r6/f4/`):

| Without slides | Turns | V1 | Simple formula |
|---|---:|---:|---:|
| All | 7,447 | 13.3% to 13.4% | 15.8% |
| Gentle | 831 | 11.1% | 11.3% |
| Medium | 2,378 | 11.6% | 13.0% |
| Near limit | 3,636 | 13.6% | 16.1% |
| Direction change | 602 | 14.7% | 17.8% |
| Excluded: slides | 221 | 48.2% | 55.2% |

- The rules move error between rows and remove slides from the total; they do not improve the model. Fitting without slides
  changes nothing measurable.
- V1 is inside the gate on every class under these rules and under the old ones.
- The rules are in code as an opt-in: `just tire-lapsim check-turns --classes measured`. **It is covered by unit tests only and
  has not been run on telemetry**, because a run scores held-out dates.

## What is not authorised or not clean

- The single held-out read of V1 and the chronological check (#1200).
- The 11 reserved dates (outer folds 5 and 9) are cleaner, not untouched: the reviewers' first memos worked on a training set
  that contains them, and the slide rule was first read on all 38 dates.
- All 38 dates were used to diagnose the original failure, so any later read is exploratory.

## Open ideas

| Issue | Idea |
|---|---|
| [#1197](https://github.com/m3rlin45/motorsports_data_notebook/issues/1197) | Per-corner corrections of the track model on gripping turns: the one untested lever |
| [#1198](https://github.com/m3rlin45/motorsports_data_notebook/issues/1198) | Slides: what was learned, and what modelling them would need |
| [#1199](https://github.com/m3rlin45/motorsports_data_notebook/issues/1199) | Turn classes: 103 counter-steer jabs, the yaw-only rule's edge cases, joined windows |
| [#1200](https://github.com/m3rlin45/motorsports_data_notebook/issues/1200) | Port V1's fit into `bicycle.fit`; the held-out read; inputs under #814 |
| [#1168](https://github.com/m3rlin45/motorsports_data_notebook/issues/1168) | Non-blocking findings from the review of the replay and its checks |

## How to run a further round

The method that worked: each hypothesis carries a mechanism, a numerical prediction and a kill criterion written before its run;
the experimenter freezes and hashes a header before any scored run; development dates only; one named arm on three draw seeds
with the gate, the ±10% rows and a circuit-unseen row before anything is called a candidate. `charter.md` and `cycle2.md` hold
the rules, and [committee/README.md](committee/README.md) says how to rebuild the data the scripts read.
