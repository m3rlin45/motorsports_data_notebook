# Y2 frozen header: is the onset of a slide in the inputs?

Experimenter Y2, round 4. Written before any run on more than the 200 debugging turns. No candidate arm. No bicycle model is fitted.
Scripts: `r4/y2/y2lib.py`, `s2_classify.py`, `s3_slip.py`, `s4_v1.py` (hashes in `scripts.sha256`, taken with this header).

## Question and mechanism under test

Can a slide, and its timing, be told from the allowed inputs before it starts, and from which tier of inputs?
Three rivals (validation H2): power (throttle sets it), entry (brake sets it), grip state (in no input). Wheel slip as the trigger
(numerics H1, physics H4) is tested on one definition of slip.

## What was seen before this header (debugging, 200 turns of rotation 1's fit frame, `dbg_ids.txt`)

- Schema, counts, shapes. The onset port gives the same fix as physics's saved table on 60 of 60 flagged debugging turns.
- 53 of the 54 long-run debugging turns have a usable lead-in; about 95% of examples have the full 1.52 s of history.
- rpm over speed at light throttle differs by setup period: period C is about 6% below A and B in gears 2, 3 and 4.
  For that reason calibration (i) below is per period and gear. This is the only number that shaped a definition.
- No recall, area under the curve or slip share was printed on any turn (the scripts withhold them in debug mode).

## Definitions

**Onset (a label, never an input).** Physics's exact form, ported from `d06_onset.py`: over-rotation = integral of
(yaw - lat_g x g / max(speed, 8 m/s)); signed by the mean yaw during the longest opposite-lock run (first one if tied); peak searched
from 12 fixes before the run to 5 fixes after it; rise counted from the lowest value in the 50 fixes before the peak; onset = last fix
before the peak with under 15% of the rise. One onset per flagged turn (its longest run).

**Positives.** The 136 turns with a run of 0.3 s or more (8 fixes or more). Decision fix = onset minus 8 fixes (0.32 s). Usable if the
window holds at least 13 fixes (0.52 s) before the decision fix. Secondary: the 252 turns with runs of 0.12 to 0.3 s, same rule.

**Same place.** Another window of the same circuit whose nearest fix is within 6 m of the decision fix's position (6 m is physics's
pilot value) and whose direction of travel (position difference over +-3 fixes) is within 60 degrees. Position is used for this only.

**Negatives.** Every such pass, on any development date, with (a) at least 13 fixes of window before its nearest fix, (b) no flagged
run (0.12 s or more, any window of that session) within 1 s of the time it is at the positive's onset place, and (c) not within 1 s of
the interval from onset to the end of the opposite lock of a flagged turn of that session (added so that a slide's own lead-in
cannot be a negative when its opposite lock starts more than 1 s after onset). One example per pass and place: within a window,
anchors from different positives are grouped greedily (a group spans at most 12 fixes from its first anchor) and the lower median
anchor is kept. Negatives of the 136 long runs and of the 252 short runs are built separately.

**Lead-in and features.** Only fixes of the window up to the decision fix. Lags of 0, 0.12, 0.24, 0.48, 1.0 and 1.52 s (1.5 s is
validation's pilot value); a lag that reaches before the window holds the window's first fix; running statistics use the fixes
available. Backward differences only, no centred smoothing. Signed by the steering of the last 0.48 s, never by yaw. Never features:
position, lap, circuit, session, date, turn type, flag, time in window, lead-in length, anything measured of the motion.
- T0 (33): steering at the six lags; speed at five; steering rate over 0.12, 0.24, 0.48 s; speed change over 0.24, 0.48, 1.0 s; bank
  and grade at 0 and 0.48 s; speed^2 x steering at 0, 0.24, 0.48 s; steering mean over 0.48, 1.0, 1.52 s; steering max, min, sd and
  speed^2 x steering max over 1.0 s.
- T1 adds throttle (11: six lags, change over 0.24 and 0.48 s, mean over 0.48 and 1.0 s, max over 1.0 s), brake (7: four lags, max
  over 0.48, 1.0, 1.52 s), gear (5: three lags, changed within 0.48 or 1.0 s).
- T2 adds rpm and rpm over speed at 0, 0.24, 0.48 s, and driven-wheel slip under calibration (i): at 0, 0.12, 0.24, 0.48 s, max over
  0.48 and 1.0 s, mean over 0.48 s, change over 0.24 s (unknown slip stays missing).

**Driven-wheel slip (one definition).** slip = rpm / (speed x K) - 1 for the fix's gear. Unknown when gear is 0 or missing, rpm under
1500, speed under 8 m/s, or within 8 fixes (0.32 s) either side of a gear change. Calibration fixes (allowed signals only): slip
known, no gear change within 12 fixes, throttle under 0.3, brake under 1 bar, |d speed / dt| under 0.15 g, speed above 10 m/s.
- (i) K = median rpm over speed per setup period and gear over the calibration fixes of the rotation's fit dates (a period-gear cell
  with under 500 fixes takes the per-gear value). Each window uses the rotation in which its date is a check date. The brief's
  literal reading (per gear only) is carried beside it as "i pooled" in the item 4 table and the zero check.
- (ii) K = median per session and gear over that session's own calibration fixes (50 or more, else unknown).

**Learner (primary).** Gradient-boosted trees (scikit-learn HistGradientBoostingClassifier, learning rate 0.05, at least 20 examples
per leaf, L2 1.0, balanced class weights, no early stopping, seed 814). Capacity from (leaves, iterations) in (4,100), (4,300),
(8,100), (8,300), chosen per arm and held-out group by area under the curve on an inner split of the training groups (train on one,
score the other, both ways; the first if no inner split has both classes). A logistic regression on the same features is run for
T0, T1, T2 as a check on the learner; it never decides anything.

**Splits.** Held out by check group: for rotation k, train on examples of its fit dates, score examples of its check dates; every
example is scored once. Held out by circuit: train on two circuits, score the third (3 circuits).

**Operating point.** Per held-out group the threshold is the score of the negative at rank floor(0.02 x negatives) + 1 from the top;
an alarm is a score above it (false alarms at most 2% of that group's negatives). Recall = alarms on usable positives over usable
positives, summed over the three groups. Area under the curve = share of positive-negative pairs within a group ranked correctly,
pooled over groups. Intervals: 2,000 resamples of the 27 dates (seed 814), threshold recomputed in each. Differences between arms on
the same resamples. Beside them: recall with unusable positives counted as misses; the area within place (each positive against its
own same-place passes of the same group); the subset with the full 1.52 s of history; and the threshold taken from the inner
out-of-fold scores of the fit dates, with the false-alarm rate it gives on check dates.

## Arms

Tiers T0, T1, T2. Ablations: T0 + throttle, T0 + brake, T0 + gear, T0 + gear + rpm. T2 with calibration (ii).
Controls and diagnostics (none is a tier): TW, time in window only (what the window limits give); TX, T2 plus yaw, lat_g and sideslip
rate up to the decision fix (not allowed inputs; lat_g is centred over 0.5 s, so it also sees 0.25 s ahead); planted label (the same
number of positives, the examples with the largest throttle rise over 0.48 s x |speed^2 x steering|, T0 and T1); placebo (each
positive replaced by one of its own same-place gripping passes drawn at random, T0 to T2: what the place alone gives).
Secondary: the 252 short runs (T0 to T2); decision fix at 0.60 s before onset, at onset and 0.32 s after it (T0 to T2);
held out by circuit (TW, T0, T1, T2, T2 ii, TX) with positives per circuit.

## Predictions (mine), recall at 2% false alarms and area under the curve, runs of 0.3 s or more, held out by check group

| Arm | Recall, % (range) | Area (range) |
|---|---|---|
| T0 | 12 (5 to 22) | 0.70 (0.62 to 0.78) |
| T1 | 17 (8 to 28) | 0.73 (0.65 to 0.80) |
| T2 | 30 (18 to 45) | 0.80 (0.72 to 0.87) |
| TX diagnostic | 45 (30 to 65) | 0.88 |
| TW control | 2 to 6 | 0.50 to 0.60 |
| Placebo | 2 to 6 | 0.50 to 0.62 |
| Planted, T1 / T0 | 85 or more / under 40 | |

- T1 minus T0: +5 points (-3 to +12), from throttle; brake alone and gear alone within +-4. T2 minus T1: +13 (+4 to +25), from rpm.
- Area within place: T0 0.62, T1 0.66, T2 0.75.
- Held out by circuit: T0 7 (2 to 15), T1 10 (3 to 20), T2 22 (10 to 38).
- Short runs: T0 6, T1 8, T2 12 (each +-6).
- Decision time, T1 / T2: 0.60 s before onset 12 / 22; at onset 22 / 38; 0.32 s after onset 35 / 50.
- Validation's prediction, for the record: 15 to 30% (T0), 30 to 50% (T1).

Slip, half second before onset (13 fixes ending at the onset fix), calibration (ii):
- Runs of 0.3 s or more above 5 / 8 / 10%: 50 (40 to 62) / 25 (17 to 35) / 16 (9 to 25). Short runs: 28 / 9 / 5.
  Gripping passes of the same places, any date (mean over turns): 14 / 5 / 2.
- Ladder: numerics's 87 against 10 and physics's 23 against 5 reproduce within 2 points; most of the gap is the window (the second
  before the run reaches 0.2 s into it and lies after onset), then the threshold, then the base.
- Order: median slip about 1% at -1 s, 3 to 4% at onset, peak 6 to 7% at +0.3 to +0.5 s. Slip first passes 5% earlier than 0.25 s
  before onset in 25% (15 to 35) of long runs, against 8% of same-place gripping passes.
- Between sessions: sd of the gear constant within a period 1.0% (0.6 to 1.8); within a date under 0.5%. Zero check: (i) within
  +-2% for 85% or more of sessions; (ii) split-half within +-0.5%.
- Item 7: a line in slip removes 1 to 4% of what the band means leave, interval above zero.

## Kills, as computable rules (point estimate decides; the interval is reported)

1. **Validation**, "whether and when the car slides is only partly in the inputs": fires if recall is 70% or more at 2% false alarms
   in T1 (primary learner, usable positives, decision 0.32 s before onset, held out by check group). "Then onset is in the inputs and
   12 is open." My prediction: does not fire.
2. **Numerics, first half**: "the largest slip in the half second before onset, turns with runs of 0.3 s or more against gripping
   passes of the same places on the same day, area under the curve below 0.75 fires it." Area = mean over turns of the share of the
   turn's own same-day same-place passes (negatives' rules a to c at the onset place, slip known) with lower slip, ties half.
   Judged on calibration (ii) (numerics's own ratio is per date); (i) beside it. My prediction: 0.70 (0.62 to 0.78), fires.
3. **Numerics, second half (item 7)**: "or, date-blocked, slip explains nothing of V1's residual within throttle and lateral-g bands."
   Residual = |V1 yaw| - |gyro yaw| per fix of gripping turns with slip known; 12 bands (throttle under 0.2, 0.2 to 0.6, over 0.6;
   |lat_g| under 0.4, 0.4 to 0.8, 0.8 to 1.1, over 1.1). Per band a mean, and a mean plus a line in slip (clipped to -10%, +20%),
   fitted on the other two check groups (200 fixes or more). Explained = 1 - squared error with the line / squared error with the
   mean, on the held-out group, summed. Fires if the lower end of the 95% interval over dates is at or below zero. Judged on (ii).
   My prediction: does not fire. V1's residual comes from re-simulating `r2/z3/eval/V1_r{k}_814.pkl`, which must reproduce
   17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4.
4. **Physics**: "the largest slip in the half second before onset, turns with runs of 0.3 s or more against unflagged passes of the
   same places on any date, gear ratios from each rotation's fit dates and passes from its check dates. It fires if the share above
   8% slip is less than twice the base's share, or if the area under the curve for that slip is no higher than the area under the
   curve for speed at the same place." Judged on calibration (i); passes = rules a to c at the onset place, from the turn's own check
   group; base share = mean over turns of the share of the turn's own passes above 8%; both areas within place, on the same turns and
   passes (slip known), speed read at the onset fix and at the pass's nearest fix. (ii) beside it.
   My prediction: ratio 4 (2.5 to 7), slip 0.71 against speed 0.66: does not fire, with low confidence on the second limb.

## Seeds

814 for the learner, the date resamples, the placebo draw. Physics's base is redrawn with its own generator (seed 0, its order).
Numerics's base uses its own per-window seed.

## Tables the report will give

1. Counts: positives, usable, negatives, pairs, by check group and circuit.
2. Recall and area per arm with intervals; differences between arms; chosen capacity; logistic check; planted and placebo controls.
3. Held out by circuit. 4. Short runs. 5. Decision time.
6. Item 4: slip above 5, 8, 10% for long runs, short runs and gripping passes of the same places (any date, same check group, same
   day), calibrations (i), (ii) and i pooled, with coverage. 7. The four kill lines, fired or not.
8. Reconciliation ladder: numerics's own, known-only shares, window, base, ratio, physics's own, then (ii) and (i).
9. Item 5: median slip in 0.1 s steps from -1.0 to +0.5 s, first passing of 5 and 8% against the label's resolution (onset recomputed
   with the accelerometer's lateral g).
10. Item 6: zero check per check session for (i), i pooled, (ii) and (ii) split-half; the gear constant's difference between
    sessions (within period, between dates, within a date, split-half noise).
11. Item 7: explained share by calibration and band; V1's rows re-simulated; diagnostic rows (seven rows, the two run-length rows,
    direction changes with and without flagged turns) for V1 corrected by band means and by band means plus slip, paired per date
    against V1 (not an arm: the bands use lateral g).
