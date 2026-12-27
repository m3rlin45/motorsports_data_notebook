# Round 6: the dataset cut again by principles (chair, 2026-12-26)

The owner's direction: stop fitting to slides; use the finding to cut the dataset properly. "When the car slides, that's not a change
of direction." Nothing in the repo is changed by this file; adopting it in `turns.py` and the gate is the owner's ruling.

## Principles

1. **Measured signals only.** A turn's class comes from recorded steering, yaw rate and speed, never from any model's error, and the
   same cut is used for the formula and the simulator.
2. **A slide is its own class.** Measured yaw opposes the steering (steering beyond 20 deg, yaw beyond 8 deg/s, opposite signs) for
   0.12 s or more. It takes precedence over the four types. The values are the ones frozen in `cycle2.md`; they are not tuned.
3. **A direction change is the car changing direction.** A turn stays "direction change" only if it is not a slide.
4. **Nothing leaves the report.** The slide row is printed beside the others with its turn count; the all-turns figure stays printed.
5. **No circuit, date or corner is dropped.**

## What the cut does (27 development dates, 7,668 turns; V1 seed 814; % of measured turn rate)

| Row | Turns | V1 | Simple formula | V1 minus formula, deg/s (gate: at most +0.25) |
|---|---:|---:|---:|---:|
| All turns, as today | 7,668 | 17.2 | 19.7 | -0.50 |
| Direction change, as today | 924 | 24.7 | 28.4 | -0.82 |
| **Gripping turns (new headline)** | 7,280 | 12.4 | 14.4 | -0.39 |
| gentle | 830 | 11.2 | 11.3 | -0.01 |
| medium | 2,347 | 11.1 | 12.3 | -0.20 |
| near limit | 3,535 | 12.7 | 14.7 | -0.42 |
| direction change | 568 | 13.3 | 15.9 | -0.56 |
| **Slide (own class)** | 388 | 40.4 | 46.3 | -1.32 |
| slide, run of 0.3 s or more | 136 | 55.9 | 63.2 | -1.72 |
| slide, 0.12 to 0.3 s | 252 | 30.6 | 35.9 | -1.18 |

- 356 of the 388 slides were in "direction change"; 21, 9 and 2 in near limit, medium and gentle.
- **Evidence for principle 3.** Of the 568 direction changes that remain, the measured yaw reverses (beyond 8 deg/s both ways, 0.12 s
  each) in 552 (97%). Of the 356 moved out, the yaw never reverses in 165: they were slides in one corner, binned as direction
  changes because the counter-steer crossed 30 deg. The other 191 are direction changes with a slide in them.
- **Coverage.** Slides are 5.1% of turns and 8.2% of fixes: Fuji 9.9%, Tsukuba 6.6%, Sodegaura 3.6%; by date 0 to 18.5%. Of 36
  corner cells (12 per circuit) none loses half its turns; the most is one Fuji corner at 37%, then 21%.
- The gate is met by V1 on every type under both cuts, so the cut does not turn a fail into a pass.
- **Same model, different yardstick.** 12.4 is V1 unchanged. Against the owner's 10% it leaves 2.4 points on gripping turns.

## F1: does filtering the fit data help? (`r6/f1/`, header hashed 09:25 UTC before any fit)

V1's recipe with slides removed from the fit frames, seeds 814 to 816, scored on every check turn, paired against V1 by seed.

| Seed | Gripping, minus V1 | Sliding, minus V1 | All, minus V1 |
|---|---|---|---|
| 814 | +0.07 (-0.05 to +0.19) | +0.70 (+0.57 to +0.84) | +0.20 (+0.11 to +0.29) |
| 815 | -0.02 (-0.10 to +0.06) | +0.66 (+0.57 to +0.75) | +0.12 (+0.05 to +0.20) |
| 816 | -0.02 (-0.09 to +0.05) | +0.51 (+0.42 to +0.59) | +0.08 (+0.02 to +0.14) |

**Both predictions hit: no practical change.** Slides in the fit data were not holding the gripping fit back (the fit samples 40
turns per cell, so slides were few in it). The clean fit scores 11.9 to 12.1 on its own fit dates and 12.1 to 12.8 on check dates.
The simple formula fitted without slides is 0.5 worse on gripping check turns (14.8 against 14.4). Chair's reading: leave the fit
sampling as it is; the filter belongs in how turns are classed and reported.

## Not adopted

- **Direction change defined by yaw reversal alone.** It would also move 425 turns of the other three types (yaw reverses, steering
  stays inside 30 deg one way) into the class: a second, larger change with no finding behind it.
- **A second filter on sideslip swing above 5 deg.** 386 unflagged turns, 15.7% of gripping squared error; without them 12.2. The swing
  is built from GPS course and is a diagnostic; not proposed.
- **A longer slide threshold.** At 0.3 s the gripping figure would be 14.1. The value stays where it was frozen.

## Disclosures

- The flag was devised after seeing where V1's error sat, and was first read on all 38 dates (`r3/note-2026-12-26-opposite-lock.md`),
  so the 11 reserved dates are not clean for it. No reserved or chronological date was scored.
- The sideslip check supports the 136 long runs as real slides (98% swing more than 5 deg); the 252 short ones are less certain.
- For the M5 simulator the slide class is a statement of scope: the two-wheel model is a model of the gripping car.


## Addendum: the rule with simple, sourced thresholds (`r6/rule_frozen.md`, hashed before its score)

The owner asked for no models in the filter and for thresholds that are simple and defensible. The earlier flag's numbers (20 deg,
8 deg/s, 0.12 s) were picked by eye. **Rule S replaces it in principle 2: steering beyond 30 deg one way while the gyro shows more
than 5 deg/s the other way, for 0.2 s or more.** 30 deg is the repo's direction-change number; 5 deg/s is above gyro noise (99.9% of
sample scatter within 2.2); 0.2 s is five samples in a row.

| Row (V1 seed 814) | Turns | V1 | Simple formula | V1 minus formula, deg/s |
|---|---:|---:|---:|---:|
| All turns | 7,668 | 17.2 | 19.7 | -0.50 |
| Gripping under rule S | 7,447 | 13.3 | 15.4 | -0.42 |
| gentle / medium / near limit | 831 / 2,356 / 3,555 | 11.2 / 11.2 / 12.9 | 11.3 / 12.4 / 14.8 | -0.01 / -0.20 / -0.42 |
| direction change | 705 | 16.2 | 19.2 | -0.65 |
| Slide under rule S | 221 | 47.6 | 54.2 | -1.52 |
| Earlier flag only, not rule S | 167 | 29.7 | 34.7 | -1.11 |

Rule S takes 221 turns (2.9%; Fuji 6.2%, Tsukuba 4.2%, Sodegaura 1.8%), 219 of them from direction change; the sideslip check agrees
in 95% (9% of all turns). The gripping figure is 13.3, not the earlier flag's 12.4: the stricter rule leaves 167 short or small
counter-steers in the gripping classes. The rule was not revised after this score.


## Owner's ruling: slides excluded for now. Baseline on the slide-free dataset (`r6/f2/`, header hashed before the fits)

V1's recipe with rule-S turns removed from fit frames and from scored turns; 27 development dates, 7,447 turns.

| Row | Turns | V1, seeds 814 / 815 / 816 | Simple formula | V1 minus formula, deg/s |
|---|---:|---:|---:|---:|
| All without slides | 7,447 | 13.4 (12.4 to 14.4) / 13.3 / 13.3 | 15.8 | -0.48 |
| gentle | 831 | 11.1 | 11.3 | -0.02 |
| medium | 2,356 | 11.3 | 12.6 | -0.21 |
| near limit | 3,555 | 12.9 | 15.2 | -0.48 |
| direction change | 705 | 16.4 | 19.7 | -0.74 |
| Fuji / Sodegaura / Tsukuba | 1,088 / 5,032 / 1,327 | 13.3 / 14.5 / 11.0 | 15.5 / 17.1 / 13.5 | |

- Prediction hit: fitting without slides changes nothing against the saved V1 on the same turns (+0.08, interval -0.01 to +0.16).
- By date 8.8 to 18.5, median 13.2; 3 of 27 dates are at or under 10.
- Near-limit turns hold 51% of the remaining squared error and direction changes 33%.
- A per-turn oracle on the saved V1 (best time shift and gain for each turn, from the measured yaw) reaches 11.2 on this set.
- Of the 705 remaining direction changes, the measured yaw never reverses in 96 (30.9); the 609 where it does score 14.8.
  Not acted on: whether those 96 are direction changes is a classification question for the owner.
- The slide row (221 turns, 47.6 on the saved V1) and all turns (17.2) are unchanged and stay in the report.


## F3: direction change defined by the car (`r6/f3/`, header hashed before classification; owner: "try that")

Rule D: yaw beyond 5 deg/s in both directions, 0.2 s each. D1 replaces the steering test; D2 adds rule D to it. Slides excluded first.
Known answer: the recomputed grip class reproduces the repo's class on 6,744 of 6,744 turns that are not direction changes.

| Without slides, seed 814 | Today | D2, same predictions | D1, same predictions | D1, refitted (814 / 815 / 816) |
|---|---:|---:|---:|---:|
| All (7,447) | 13.4 | 13.4 | 13.4 | 13.3 / 13.3 / 13.3 |
| gentle | 11.1 (831) | 11.1 (831) | 11.0 (817) | 11.0 / 11.1 / 10.9 |
| medium | 11.3 (2,356) | 11.6 (2,378) | 11.4 (2,233) | 11.2 / 11.3 / 11.2 |
| near limit | 12.9 (3,555) | 13.7 (3,636) | 13.7 (3,338) | 13.6 / 13.6 / 13.6 |
| direction change | 16.4 (705) | 14.7 (602) | 13.9 (1,059) | 13.8 / 13.8 / 13.8 |

- **The rule moves error between rows; it removes none.** Refit minus F2 on all turns: -0.12 (-0.19 to -0.05), -0.06, -0.05.
- 103 old direction changes do not reverse and go to near limit (81) and medium (22). They score 30.7 (formula 37.0): 1.4% of turns,
  8.9% of the squared error. 457 turns of the other classes reverse and become direction changes (15.4). 602 stay (14.7).
- Predictions: total within +-0.15 hit; D2 direction change 14 to 15.5 hit (14.7); moved-out turns 28 to 33 hit (30.7); D1 direction
  change 13 to 15 hit (13.9); near limit's rise 0.2 to 0.6 missed (+0.74).
- The gate is met in every class under D1 and D2 (V1 minus formula -0.03 to -0.62 deg/s).
- What-if, not applied (`r6/f3/f3_whatif.txt`): with the 103 moved-out turns also left out, the D1 refit scores 12.8 on 7,344 turns
  (gentle 11.0, medium 10.8, near limit 12.7, direction change 13.8).


## Looking at examples that switched (`r6/f3/examples_out.png`, `examples_in.png`; 8 random of each group, seed 814, not picked by error)

- **Leaving the class (103): right in 8 of 8.** Each is one corner (the path is a single arc) with a jab of opposite steering lasting
  about 0.1 to 0.2 s. The yaw stays one-signed or crosses zero for under 0.2 s. In about half the yaw dips in step with the jab (the car
  follows the wheel), so these traces do not show whether the car was sliding; the chair does not call them slides.
- **Joining the class (457): right in 5 of 8, doubtful in 3.** Five are S-shaped paths with 1.5 to 3 s of rotation the other way at 10 to
  20 deg/s, where the smaller corner needed under 30 deg of wheel. Three are edge effects: a 0.25 s spike at entry, a reversal that
  only reaches 8 deg/s in the window's last 0.2 s, and 2.5 s at 6 to 8 deg/s on the tail. Over all 457: the minority yaw peaks under
  10 deg/s in 42 and its longest run is under 1 s in 43.
- **Chair's reading.** Rule D is sound as a test for removing turns from the class and too loose as the only test for adding them.
  D2 (steering past 30 deg both ways and rule D) is supported by the examples; D1 is not, as written. No threshold was changed.


## F4: the working dataset after the owner's rulings (`r6/f4/`; owner: "adjust it per your recommendation")

Slides (rule S) excluded; direction change = steering past 30 deg both ways and yaw beyond 5 deg/s both ways for 0.2 s each (D2); the
103 old direction changes that do not reverse stay in their grip-level classes. V1's recipe refitted on these classes.

| Without slides | Turns | V1, seeds 814 / 815 / 816 | Simple formula | V1 minus formula, deg/s |
|---|---:|---:|---:|---:|
| All | 7,447 | 13.4 (12.3 to 14.4) / 13.3 / 13.3 | 15.8 | -0.48 |
| gentle | 831 | 11.2 / 11.1 / 11.1 | 11.3 | -0.01 |
| medium | 2,378 | 11.6 / 11.5 / 11.6 | 13.0 | -0.23 |
| near limit | 3,636 | 13.7 / 13.5 / 13.6 | 16.1 | -0.52 |
| direction change | 602 | 14.7 / 14.6 / 14.7 | 17.8 | -0.66 |

Predictions hit. Fuji 13.3, Sodegaura 14.6, Tsukuba 10.9. The 103 jab turns score 30.8 and hold 9.0% of the squared error.
Excluded slides: 221 turns, 48.2 (formula 55.2). All 7,668 turns with this fit: 17.3 (formula 20.1).

