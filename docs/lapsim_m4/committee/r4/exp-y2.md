# Y2: is the onset of a slide in the inputs? (experimenter report, round 4)

Header: `r4/y2/header_frozen.md` (sha256 a2be57ad..., frozen before any run on more than the 200 debugging turns). No candidate arm.

## 1. Summary

- **Before it starts, a slide was not found in the inputs, in any tier.** Runs of 0.3 s or more, decision 0.32 s before onset, check
  dates of the three rotations, 135 usable positives against 19,809 gripping passes of the same places, recall at 2% false alarms:

| | T0 | T1 | T2 | T2 + measured motion (diagnostic) | Place alone (placebo, T1) |
|---|---:|---:|---:|---:|---:|
| Recall, % (95% over dates) | 8.1 (2.2 to 14.7) | 11.1 (3.6 to 17.9) | 8.1 (3.2 to 13.7) | 5.9 (2.7 to 14.6) | 6.7 (2.3 to 9.9) |
| Area under the curve | 0.684 | 0.718 | 0.740 | 0.745 | 0.568 |
| Recall 0.32 s after onset, % | 46.3 | 48.5 | 59.6 | | |

- **Validation's kill does not fire** (T1 11.1%, needs 70). Validation's predictions (15 to 30, 30 to 50) and mine for T2 (30) were too high.
- **The learner is probably not the reason:** planted T1 label 100%; logistic regression 8.9 / 3.7 / 12.6; yaw and lateral g up to the
  decision fix add nothing; 0.32 s after onset the same learner reaches 46 to 60%. A miss still shows only that this learner missed.
- **T1 buys** +3.0 points before onset (-2.3 to +7.4), from throttle, none from brake: by validation's reading, grip state.
- **T2 buys** nothing before onset (-3.0 points, -9.4 to +4.0). From onset on, rpm sharpens recognition: +15.4 points at onset
  (6.6 to 26.5), +11.0 at 0.32 s after it (1.4 to 18.4). T2 rows are from a rerun that removed a 0.32 s look-ahead (section 2).
- **Wheel-slip kills: none fires, numerics's first narrowly:** area 0.787 (0.739 to 0.841) against 0.75 (pooled over places 0.713);
  item 7: 4.1% (1.9 to 6.2). Physics: 19.4% above 8% against 4.1%; area 0.756 against 0.658 for speed (+0.098, -0.006 to +0.222).
- **Reconciled:** both pilots reproduce (86.8 against 9.9; 23.2 against 4.7). One definition, above 5 / 8 / 10%: long runs
  45 / 13 / 4.5, same-place gripping passes 13 / 2.0 / 0.5. Numerics's 87 is its window (it ends 0.2 s into the opposite lock; alone
  87 to 42); physics's 23 is its ratio, which reads 0.7 points more slip. The gear constant is 5% lower in setup period C, 1.0% sd between sessions.
- **Order:** slip rises before onset, with the throttle (0.7 s before: 1.5 against 0.7% for gripping passes; at onset 3.8 against
  1.5%). It passes 5% over 0.25 s before onset in 37% of long runs (base 13%), never in 28%.
- **For the committee:** "under 50% in T1" is met. No tier timed a slide ahead of onset here; recognition after onset works from T0
  and better with rpm, so a delay of about 0.3 s is what a slide arm should expect.

## 2. What was run

- Data: 7,668 development windows, 27 dates, 72 sessions, 3 circuits (`harness.dev()`, `merit.windows()`, `merit.extra()`).
  388 flagged turns: 136 with runs of 0.3 s or more (23 dates, 44 sessions) and 252 shorter (25 dates). Seed 814 throughout.
- Scripts in `r4/y2/` (hashes in `scripts.sha256`, unchanged since the freeze): `y2lib.py` (onset, same-place passes, slip,
  features), `s2_classify.py` (items 1 to 3; 521 s on 4 workers; `out_classify.txt`, `results_classify.json`,
  `scores_primary.pkl`), `s3_slip.py` (items 4 to 6 and the slip kills; 204 s, 1 worker; `out_slip.txt`, `results_slip.json`,
  `zero_check.csv`, `gear_constant.csv`), `s4_v1.py` (item 7; 82 s, 3 workers; `out_v1.txt`, `results_v1.json`, `v1_pred.pkl`).
- Debugging before the header: `dbg_schema.py`, `dbg_ids.py`, `dbg_checks.py` and the three scripts with `--debug`, on the 200
  turns of rotation 1's fit frame in `dbg_ids.txt`. The header lists what was seen.
- The classifier needs scikit-learn (`uv run --no-sync --with scikit-learn`); no tracked file was changed.

**Deviations from the header.**
1. The header says T0 has 33 features. The list in the header is right and has 31; the count was wrong.
2. Four scripts were added after the freeze (the fourth is item 3). `s5_checks.py` (`out_checks.txt`): the onset port against
   physics's saved table on all flagged turns (388 of 388 on the same fix). `s6_offsets.py` (`out_offsets.txt`, 164 s): the decision-time table again with
   paired differences between tiers; it reuses `s2_classify.py`'s definitions and reproduces its four tables exactly.
   `s7_ratio_compare.py` (`out_ratio_compare.txt`): the three session-level gear constants compared, and step 5 of the ladder
   split into the turns kept and the ratio's value (section 3.8).
3. **A look-ahead in the slip features, found after the run and removed.** The frozen `y2lib.prep()` leaves slip unknown for 8 fixes
   either side of a gear change. That is right for the tables of items 4 to 6, but as a classifier input a missing slip at the
   decision fix told the trees that a gear change was up to 0.32 s ahead. `s8_causal_slip.py` (`out_causal_slip.txt`, 326 s) reruns
   every arm that uses slip with slip unknown only at a gear change and for the 8 fixes after it; nothing else differs, and the
   arms without slip reproduce exactly. **Every T2, T0 + gear + rpm and TX figure in this report is from that rerun**; the frozen
   run's values are shown beside them in 3.2 to 3.5. No verdict changed: T2 before onset was 6.7% frozen and is 8.1% in the rerun;
   its gain over T1 at onset was +9.6 points and is +15.4.
4. Stated in the header, and different from the brief's wording: calibration (i) is per setup period and gear (the brief's per-gear
   reading is carried as "i pooled"); negatives are one per pass and place; a pass inside a flagged turn's own interval from onset
   to the end of its opposite lock is not a negative.
5. The kills are read on the point estimate, as the header says. Where an interval crosses the kill's line, the tables show it.
   Hashes of the four added scripts are in `scripts_added.sha256`.

## 3. Tables

### 3.1 Counts (primary set: runs of 0.3 s or more, decision 0.32 s before onset)

| | Positives | Usable | Negatives | Same-place pairs |
|---|---:|---:|---:|---:|
| All | 136 | 135 | 19,809 | 46,553 |
| Check group 1 / 2 / 3 | | 49 / 55 / 31 | 7,959 / 5,119 / 6,731 | |
| Fuji / Sodegaura / Tsukuba | | 47 / 56 / 32 | 2,867 / 13,055 / 3,887 | |

The one unusable positive has its onset under 0.84 s into its window. 94.8% of positives and 94.7% of negatives have the full 1.52 s.

### 3.2 Recall at 2% false alarms and area under the curve, held out by check group (`out_classify.txt`)

Hits of 135. Intervals: 2,000 resamples of the 27 dates. "Within place": each positive against its own same-place passes of the same
check group. "Fit threshold": threshold taken from the fit dates' inner out-of-fold scores, false alarms and recall it gives on check dates.

| Arm | Hits | Recall, % | 95% | Area | 95% | Area within place | Full history only: recall, area | Fit threshold: false alarms, recall % |
|---|---:|---:|---|---:|---|---:|---|---|
| TW, time in window only (control) | 4 | 3.0 | 0.0 to 5.7 | 0.484 | 0.421 to 0.529 | 0.493 | 3.1, 0.484 | 1.3, 3.0 |
| T0 | 11 | 8.1 | 2.2 to 14.7 | 0.684 | 0.614 to 0.750 | 0.674 | 8.6, 0.687 | 6.8, 14.8 |
| T0 + throttle | 14 | 10.4 | 4.4 to 16.7 | 0.724 | 0.668 to 0.778 | 0.715 | 10.9, 0.731 | 6.7, 19.3 |
| T0 + brake | 12 | 8.9 | 3.4 to 16.8 | 0.690 | 0.620 to 0.761 | 0.675 | 9.4, 0.695 | 6.8, 18.5 |
| T0 + gear | 9 | 6.7 | 1.7 to 14.3 | 0.692 | 0.622 to 0.757 | 0.682 | 7.0, 0.699 | 7.4, 19.3 |
| T1 | 15 | 11.1 | 3.6 to 17.9 | 0.718 | 0.654 to 0.783 | 0.717 | 11.7, 0.727 | 6.1, 20.0 |
| T0 + gear + rpm | 12 | 8.9 | 4.9 to 16.7 | 0.733 | 0.667 to 0.798 | 0.723 | 9.4, 0.739 | 5.2, 16.3 |
| T2 (calibration i) | 11 | 8.1 | 3.2 to 13.7 | 0.740 | 0.671 to 0.804 | 0.728 | 8.6, 0.746 | 6.6, 20.0 |
| T2 (calibration ii) | 10 | 7.4 | 3.3 to 14.4 | 0.745 | 0.682 to 0.807 | 0.725 | 7.8, 0.755 | 5.8, 20.0 |
| TX, T2 + yaw, lat_g, sideslip rate (diagnostic) | 8 | 5.9 | 2.7 to 14.6 | 0.745 | 0.689 to 0.796 | 0.733 | 6.2, 0.748 | 7.3, 20.7 |

The four rows with slip are from the rerun (`out_causal_slip.txt`). The frozen run, with the look-ahead, gave: T0 + gear + rpm 8.1%
and 0.735; T2 (i) 6.7% and 0.743; T2 (ii) 6.7% and 0.743; TX 8.1% and 0.741 (`out_classify.txt`). Slip is unknown at the decision
fix for 6.7% of positives and 8.3% of negatives.

With unusable positives counted as misses the recalls are 0.1 lower (for example T1 11.0). A threshold set on fit dates gives three
times its nominal false-alarm rate on check dates (5.2 to 7.4% for 2%). Part of that may be score scale and not a shift between
dates: the threshold comes from inner models trained on one check group and is applied to a model trained on two.

Differences on the same resamples (point, 95%):

| | Recall, points | Area |
|---|---|---|
| T1 minus T0 | +3.0 (-2.3 to +7.4) | +0.034 (0.009 to 0.066) |
| T2 minus T1 | -3.0 (-9.4 to +4.0) | +0.021 (-0.006 to +0.049) |
| T2 minus T0 | 0.0 (-5.9 to +7.0) | +0.056 (0.031 to 0.087) |
| T0 + throttle minus T0 | +2.2 (-2.3 to +6.5) | +0.040 (0.012 to 0.070) |
| T0 + brake minus T0 | +0.7 (0.0 to +5.6) | +0.006 (-0.002 to +0.020) |
| T0 + gear minus T0 | -1.5 (-4.0 to +3.1) | +0.008 (0.001 to 0.018) |
| T0 + gear + rpm minus T0 + gear | +2.2 (-3.0 to +7.5) | +0.041 (0.010 to 0.074) |
| T2 (ii) minus T2 (i) | -0.7 (-3.7 to +4.7) | +0.005 (-0.012 to +0.023) |
| TX minus T2 | -2.2 (-4.3 to +3.7) | +0.005 (-0.018 to +0.024) |
| T0 minus TW | +5.2 (-1.0 to +12.2) | +0.200 (0.119 to 0.302) |

**Which input carries the gain.** In ranking (area): throttle (+0.040) and rpm with gear (+0.041); brake and gear alone under 0.01.
In recall at 2% no input's gain is distinguishable from zero.

Capacity chosen (leaves, iterations) for T0 / T1 / T2: group 1 (4,100) / (4,100) / (8,100); group 2 (8,100) / (8,300) / (8,300);
group 3 (8,300) for all. Logistic regression on the same examples (never the verdict): T0 8.9% (3.5 to 14.9), area 0.684;
T1 3.7% (0.8 to 8.0), 0.665; T2 12.6% (6.9 to 20.4), 0.732 (rerun; frozen run 12.6%, 0.724).

Controls on the same examples:

| | Recall, % | 95% | Area |
|---|---:|---|---:|
| Planted label, T0 | 37.8 | 27.8 to 50.6 | 0.943 |
| Planted label, T1 | 100.0 | 98.8 to 100 | 1.000 |
| Placebo, T0 (134 positives, 19,633 negatives) | 3.0 | 0.6 to 6.7 | 0.568 |
| Placebo, T1 | 6.7 | 2.3 to 9.9 | 0.568 |
| Placebo, T2 | 6.0 | 1.7 to 10.3 | 0.597 |

The placebo puts a gripping pass in each slide's place, so it shows what knowing the place gives: 3 to 7% recall, area 0.57 to 0.60.
The real T1 is 4 points and 0.15 of area above that.

### 3.3 Held out by circuit (train on two circuits, score the third)

| Arm | Hits | Recall, % | 95% | Area | 95% | Area within place |
|---|---:|---:|---|---:|---|---:|
| TW (control) | 0 | 0.0 | 0.0 to 0.5 | 0.476 | 0.418 to 0.523 | 0.458 |
| T0 | 5 | 3.7 | 0.8 to 7.4 | 0.635 | 0.592 to 0.690 | 0.627 |
| T1 | 6 | 4.4 | 1.7 to 9.1 | 0.730 | 0.673 to 0.788 | 0.712 |
| T2 (i) | 7 | 5.2 | 1.9 to 10.4 | 0.750 | 0.679 to 0.794 | 0.713 |
| T2 (ii) | 9 | 6.7 | 3.3 to 11.6 | 0.731 | 0.662 to 0.779 | 0.687 |
| TX (diagnostic) | 12 | 8.9 | 4.4 to 15.3 | 0.742 | 0.674 to 0.785 | 0.691 |

Rows with slip are from the rerun (frozen run: T2 (i) 5.9%, 0.741; T2 (ii) 5.2%, 0.742; TX 11.9%, 0.771).
Hits at 2% by held-out circuit (Fuji 47, Sodegaura 56, Tsukuba 32 positives): T0 1 / 3 / 1; T1 2 / 3 / 1.
T1 minus T0: +0.7 points (-2.3 to +5.7), area +0.095 (0.056 to 0.131). T2 minus T1: +0.7 (-4.6 to +5.5), +0.020 (-0.022 to +0.053).
Fit-date thresholds give 17 to 22% false alarms on the unseen circuit (T0 to T2).

### 3.4 Secondary: the 252 shorter runs (246 usable, 35,004 negatives of their own places)

| Arm | Hits | Recall, % | 95% | Area | 95% | Area within place |
|---|---:|---:|---|---:|---|---:|
| T0 | 17 | 6.9 | 2.9 to 12.5 | 0.664 | 0.606 to 0.719 | 0.629 |
| T1 | 27 | 11.0 | 5.6 to 16.5 | 0.701 | 0.645 to 0.758 | 0.673 |
| T2 (rerun; frozen run 8.5%, 0.707) | 25 | 10.2 | 5.8 to 15.7 | 0.713 | 0.656 to 0.770 | 0.672 |

T1 minus T0: +4.1 points (0.0 to +7.2), area +0.037 (0.023 to 0.058). T2 minus T1: -0.8 (-3.4 to +2.3), +0.012 (0.001 to 0.022).

### 3.5 Secondary: decision time relative to onset (runs of 0.3 s or more; `out_causal_slip.txt`, `out_offsets.txt`)

| Decision fix | Usable | T0 | T1 | T2 | T1 minus T0 | T2 minus T1 |
|---|---:|---|---|---|---|---|
| 0.60 s before onset | 134 | 10.4 (4.0 to 16.4) | 12.7 (5.3 to 19.8) | 9.7 (1.3 to 17.1) | +2.2 (-2.8 to +8.4) | -3.0 (-9.2 to +0.9) |
| 0.32 s before onset | 135 | 8.1 (2.2 to 14.7) | 11.1 (3.6 to 17.9) | 8.1 (3.2 to 13.7) | +3.0 (-2.3 to +7.4) | -3.0 (-9.4 to +4.0) |
| At onset | 136 | 12.5 (6.4 to 19.1) | 11.0 (6.1 to 17.7) | 26.5 (17.0 to 38.4) | -1.5 (-6.9 to +4.6) | +15.4 (6.6 to 26.5) |
| 0.32 s after onset | 136 | 46.3 (39.5 to 56.6) | 48.5 (42.0 to 56.7) | 59.6 (50.0 to 66.9) | +2.2 (-5.3 to +9.1) | +11.0 (1.4 to 18.4) |

Recall at 2% false alarms, %. Areas: 0.687 / 0.677 / 0.692; 0.684 / 0.718 / 0.740; 0.712 / 0.737 / 0.800; 0.896 / 0.902 / 0.922.
T2 is from the rerun. The frozen run, with the look-ahead, gave T2 8.2 / 6.7 / 20.6 / 61.0 and T2 minus T1 -4.5 / -4.4 / +9.6 / +12.5.
Onset to the start of the opposite lock is 0.72 s at the median (quartiles 0.51 to 0.96), so 0.32 s after onset is still before
the opposite lock in most turns. My reading, not measured: what T0 sees there is the steering being unwound.

### 3.6 Item 4: largest driven-wheel slip in the half second before onset (`out_slip.txt`)

Share above 5 / 8 / 10%, of turns or passes with slip known (98.5% of long runs, 93% of short runs, 96% and 92% of their passes).
Base rows: mean over turns of the share among the turn's own gripping passes of the same place.

| Calibration | Group | Above 5% | Above 8% | Above 10% | Median slip, % |
|---|---|---|---|---|---:|
| (ii) per session | Runs of 0.3 s or more (136) | 44.8 (35 to 57) | 12.7 (6 to 21) | 4.5 (1 to 10) | 4.4 |
| | their places, any date (46,563 passes) | 13.1 | 2.0 | 0.5 | 2.6 |
| | their places, same check group (15,956) | 12.8 | 1.8 | 0.4 | 2.5 |
| | their places, same day (5,004) | 12.8 | 1.8 | 0.4 | 2.3 |
| | Runs of 0.12 to 0.3 s (252) | 19.7 (13 to 28) | 3.0 (0 to 6) | 0.4 (0 to 1) | 3.0 |
| | their places, any date (98,379) | 9.4 | 1.3 | 0.3 | 2.1 |
| | their places, same day (9,690) | 8.4 | 1.2 | 0.2 | 1.9 |
| (i) per period and gear, fit dates | Runs of 0.3 s or more | 50.7 (41 to 61) | 19.4 (11 to 31) | 7.5 (1 to 16) | 5.1 |
| | their places, any date | 19.3 | 3.7 | 1.1 | 3.0 |
| | their places, same check group | 19.0 | 4.1 | 1.2 | 2.9 |
| | their places, same day | 20.8 | 4.5 | 1.2 | 2.9 |
| | Runs of 0.12 to 0.3 s | 24.7 (16 to 34) | 3.8 (1 to 8) | 1.7 (0 to 5) | 3.0 |
| | their places, any date | 14.1 | 2.6 | 0.8 | 2.3 |
| i pooled (per gear only, the brief's wording) | Runs of 0.3 s or more | 47.8 (37 to 58) | 20.1 (10 to 32) | 9.0 (1 to 21) | 4.8 |
| | their places, any date | 17.5 | 3.2 | 0.9 | 2.8 |

Pooled over passes instead of averaged over turns, the any-date base of the long runs is 17.2 / 2.7 / 0.7 (ii) and 22.5 / 4.4 / 1.4 (i).

### 3.7 The wheel-slip kills (runs of 0.3 s or more; area = mean over turns of the share of the turn's own passes with lower slip)

| Kill | Calibration | Turns | Result | Line | Fires |
|---|---|---:|---|---|---|
| Numerics, first half: slip, same place, same day | (ii), judged | 133 | area 0.787 (0.739 to 0.841) | below 0.75 | no |
| | (i) | 133 | area 0.781 (0.734 to 0.836) | | no |
| Numerics, second half (item 7, section 3.11) | (ii), judged | | explains 4.1% (1.9 to 6.2) | interval reaches 0 | no |
| | (i) | | 3.8% (0.3 to 6.1) | | no |
| Physics, limb 1: share above 8% against twice the base | (i), judged | 134 | 19.4% against 4.1%, 4.7 times | under 2 times | no |
| | (ii) | 134 | 12.7% against 1.8%, 7.2 times | | no |
| Physics, limb 2: area for slip against area for speed | (i), judged | 133 | 0.756 against 0.658, +0.098 (-0.006 to +0.222) | not higher | no |
| | (ii) | 133 | 0.777 against 0.659, +0.119 (0.019 to 0.247) | | no |

- Numerics's first half is close to its line: the interval's lower end is 0.739. The header fixed the within-place reading. Pooled
  over places (every long run against every same-day pass of any long run's place) the area is 0.713 (ii) and 0.699 (i), which
  would fire. The two differ because slip levels differ between places.
- Context, within place, (ii): slip against same-day passes 0.787, same check group 0.777, any date 0.751, other dates 0.745.
  Speed at the place: 0.675 / 0.656 / 0.659 / 0.660. Mean throttle of the half second: 0.647 / 0.634 / 0.605 / 0.598.
  Short runs: slip 0.655 / 0.631 / 0.622 / 0.618, speed 0.660 / 0.623 / 0.620 / 0.617: for short runs slip ranks no better than speed.

### 3.8 Reconciliation of the two wheel-slip numbers (shares in %)

| Step (one change at a time) | Long: above 5 / 8 / 10 | Short: above 5 / 8 / 10 | Base: above 5 / 8 / 10 | Base passes |
|---|---|---|---|---:|
| 1 Numerics's own: -1.0 to +0.2 s around the start of the run, ratio per date and gear, base a random 1.2 s of gripping near-limit and direction-change turns, unknown counted as not above | 86.8 / 63.2 / 47.8 | 58.7 / 25.4 / 13.5 | 9.9 / 1.1 / 0.4 | 4,100 |
| 2 Shares of turns with slip known | 86.8 / 63.2 / 47.8 | 60.9 / 26.3 / 14.0 | 10.4 / 1.2 / 0.4 | 4,100 |
| 3 Window: half second before onset (base: first 0.52 s of the stretch) | 41.8 / 14.2 / 4.5 | 20.9 / 3.8 / 0.9 | 6.7 / 0.8 / 0.3 | 4,100 |
| 4 Base: gripping passes of the long runs' places, any date, pooled | 41.8 / 14.2 / 4.5 | 20.9 / 3.8 / 0.9 | 18.4 / 3.0 / 0.8 | 46,563 |
| 5 Ratio: physics's (per session and gear, steady low-g fixes) | 50.0 / 22.9 / 9.3 | 26.9 / 5.9 / 1.4 | 27.0 / 6.5 / 1.8 | 46,563 |
| 6 Base: physics's (up to eight passes with no opposite-lock run) = physics's own | 50.0 / 23.2 / 9.8 | 27.2 / 6.0 / 1.4 | 25.5 / 4.7 / 0.9 | 989 |
| 7 Step 4 with calibration (ii) | 44.8 / 12.7 / 4.5 | 19.7 / 3.0 / 0.4 | 17.2 / 2.7 / 0.7 | 46,563 |
| 8 Step 4 with calibration (i) | 50.7 / 19.4 / 7.5 | 24.7 / 3.8 / 1.7 | 22.5 / 4.4 / 1.4 | 46,563 |

- Numerics's 87% against 10% (5%) reproduces as 86.8 against 9.9; physics's 23% against 5% (8%) as 23.2 against 4.7, on the same 379
  turns and 2,952 base passes as its pilot.
- **Window (step 3) is the large step:** 87 to 42 at 5%, 63 to 14 at 8%. Numerics's second runs to 0.2 s after the start of the
  opposite lock, which is about 0.9 s after onset at the median; most of what it counted is slip during the slide.
- **Base (step 4):** matched to the same places the base rises from 7 to 18% at 5%. Corner exits slip more than a random stretch.
- **Ratio (step 5):** on the 118 long runs where both rules give a slip, physics's ratio reads 0.7 points more slip at the median
  (quartiles 0.1 to 1.5), and the share above 8% goes from 13.6 to 22.9; the turns physics's rule drops (16 of 134) are not the
  reason (14.2 with them). Its constant is 1.0% below the light-throttle one in second gear at the median, 0.1% over all gears
  (5% point -1.9%); 73 of the 136 long runs begin in second gear (`out_ratio_compare.txt`). The thresholds sit on the steep part of
  the distribution, so under one point of zero decides the number. The base moves with it (3.0 to 6.5).

### 3.9 Item 5: order of slip and onset

Median over turns of the turn's mean slip per 0.1 s step, calibration (ii), % (column: start of the step, seconds from onset):

| | -1.0 | -0.9 | -0.8 | -0.7 | -0.6 | -0.5 | -0.4 | -0.3 | -0.2 | -0.1 | 0.0 | +0.1 | +0.2 | +0.3 | +0.4 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Runs of 0.3 s or more | 0.6 | 0.7 | 0.8 | 1.5 | 1.8 | 2.4 | 2.6 | 2.8 | 3.0 | 3.5 | 3.8 | 4.5 | 4.8 | 5.5 | 5.7 |
| the same, calibration (i) | 0.8 | 0.9 | 1.3 | 2.0 | 2.2 | 2.7 | 3.1 | 3.6 | 3.8 | 4.3 | 4.6 | 5.0 | 5.7 | 6.4 | 6.6 |
| share of them above 5% | 5 | 9 | 10 | 9 | 11 | 19 | 22 | 22 | 24 | 27 | 34 | 41 | 48 | 56 | 56 |
| minus the turn's own level at -1.0 to -0.8 s | -0.1 | 0.1 | 0.4 | 0.4 | 0.5 | 0.8 | 1.5 | 1.6 | 2.2 | 2.6 | 2.5 | 3.9 | 4.4 | 5.0 | 4.9 |
| Gripping passes of their places | 0.2 | 0.4 | 0.5 | 0.7 | 0.8 | 1.0 | 1.1 | 1.2 | 1.3 | 1.4 | 1.5 | 1.6 | 1.5 | 1.6 | 1.5 |
| Throttle, long runs | 0.18 | 0.21 | 0.24 | 0.27 | 0.31 | 0.31 | 0.32 | 0.35 | 0.34 | 0.34 | 0.35 | 0.36 | 0.36 | 0.36 | 0.35 |
| Runs of 0.12 to 0.3 s | 0.1 | 0.3 | 0.4 | 0.5 | 0.7 | 0.9 | 1.0 | 1.3 | 1.9 | 2.2 | 2.5 | 2.8 | 3.2 | 3.4 | 3.5 |
| Gripping passes of their places | 0.2 | 0.3 | 0.4 | 0.5 | 0.7 | 0.7 | 0.8 | 0.8 | 1.0 | 1.1 | 1.1 | 1.3 | 1.3 | 1.3 | 1.2 |

When slip first passes the threshold between 1 s before onset and 0.5 s after, % of turns (in brackets: the same for the gripping
passes of their places, mean over turns), calibration (ii):

| | Long, 5% | Long, 8% | Short, 5% | Short, 8% |
|---|---|---|---|---|
| More than 0.25 s before onset | 36.8 (13.3) | 9.6 (1.9) | 15.1 (10.0) | 2.8 (1.4) |
| Within 0.25 s of onset | 21.3 (6.5) | 18.4 (1.4) | 13.5 (4.6) | 3.2 (0.8) |
| More than 0.25 s after onset | 14.0 (2.4) | 13.2 (0.5) | 9.5 (1.7) | 6.0 (0.3) |
| Never | 27.9 (76.5) | 58.8 (94.8) | 58.3 (80.7) | 84.5 (94.5) |

With calibration (i) the first row is 46.3 (19.6) and 14.0 (3.9) for long runs.

- **Read against the label's resolution.** Onset recomputed with the accelerometer's lateral g in place of GPS lateral g moves by
  -0.12 to +0.04 s (quartiles; 5 and 95% points -0.41 and +0.24 s) for long runs and stays within 0.25 s for 85% of them (all
  flagged turns: 78%, 5 and 95% points -0.64 and +0.28 s).
- **Order.** There is no step at onset. In long runs slip climbs steadily from 0.7 s before onset to 0.4 s after, with the throttle;
  the same places' gripping passes level off at 1.5%. So slip rises before onset, not only after it: beyond the label's resolution
  that holds for 37% of long runs at 5% (24 points above the base) and 10% at 8% (8 points above). For the short runs it is
  5 points above the base at 5%.
- 28% of long runs never pass 5% and 59% never pass 8% in that 1.5 s: wheel slip above these thresholds is not a necessary part of
  a long slide.

### 3.10 Item 6: calibration, zero check and the difference between sessions

Zero check: median slip on each check session's light-throttle calibration fixes, % (72 sessions):

| Calibration | Median | 5% to 95% | Min to max | sd | Sessions beyond 2% / 5% |
|---|---:|---|---|---:|---|
| (i) per period and gear, fit dates | 0.02 | -1.17 to +1.09 | -1.73 to +5.51 | 0.92 | 1 / 1 |
| i pooled, per gear only | 0.26 | -5.37 to +1.19 | -6.16 to +1.58 | 1.97 | 10 / 6 |
| (ii), same fixes (zero by construction) | 0.00 | | | 0.00 | 0 / 0 |
| (ii), ratio from every other window, read on the rest | 0.00 | -0.08 to +0.11 | -0.14 to +0.42 | 0.08 | 0 / 0 |

By setup period, median over sessions (range): (i) A -0.03 (-0.62 to +0.68), B +0.05 (-1.12 to +1.48), C -0.17 (-1.73 to +5.51);
i pooled A +0.48, B +0.19, C -5.09 (-6.16 to -0.19).

The gear constant (rpm over speed at light throttle) by session and gear, 187 cells of 200 fixes or more, 72 sessions:

| | % |
|---|---:|
| sd between sessions, within setup period | 1.04 |
| 5% to 95% of sessions, within period | -0.80 to +2.08 (min -1.62, max +5.71) |
| sd between dates | 1.23 |
| sd between sessions of one date | 0.55 |
| sd of the estimate itself (split-half) | 0.30 |
| sd between sessions ignoring the period | 1.98 (5% to 95%: -5.33 to +2.19) |
| scatter inside one session and gear, 5% to 95% (median over cells) | 4.39 |

Median rpm over speed by period, gear 2 / 3 / 4: A 294.2 / 204.9 / 160.5; B 292.7 / 204.4 / 160.8; C 277.3 / 193.8 / 151.5
(C is 5.2 to 5.8% below B). sd between sessions by gear: 1.26 / 0.89 / 0.88%.

- **What physics did not measure:** the constant differs between sessions by 1.0% (sd) inside a setup period, mostly between dates,
  and by a further 5% step between period C and the others.
- The scatter inside one session and gear is 4.4% on my light-throttle fixes (physics: 3.1% on its steady low-g fixes). Both are the
  size of the 5% threshold; the session constant is not.
- Calibration (i) from fit dates leaves a zero error of about 1% per session. That is enough to move the share above 8% before long
  runs from 13 to 19% and the base from 2 to 4% (section 3.6). Calibration (ii) removes it; it needs the session's own fixes.

### 3.11 Item 7: does slip explain V1's residual within throttle and lateral-g bands? (`out_v1.txt`)

V1's saved fits re-simulated on check dates reproduce the chair's rows (largest relative difference from the saved per-turn
squared errors 7e-16):

| | All | Gentle | Medium | Near limit | Direction change | Gripping | Sliding | Runs 0.3 s or more | Runs 0.12 to 0.3 s | Direction change, unflagged | flagged |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| V1, % | 17.16 | 11.40 | 11.23 | 12.88 | 24.71 | 12.37 | 40.39 | 55.87 | 30.56 | 13.26 | 39.91 |
| Turns | 7,668 | 832 | 2,356 | 3,556 | 924 | 7,280 | 388 | 136 | 252 | 568 | 356 |
| Dates | 27 | 27 | 27 | 26 | 26 | 27 | 26 | 23 | 25 | 26 | 24 |
| Pooled | | | | | | | | 55.10 | 30.94 | 13.08 | 43.08 |

Share of the squared residual (|V1 yaw| - |gyro yaw|) left by the band means that a line in slip removes, fitted on the other two
check groups, 12 bands:

| Calibration | Fixes | Count | Explained, % | 95% over dates | Band means alone, % | Fires |
|---|---|---:|---:|---|---:|---|
| (ii), judged | gripping turns | 1,171,748 | 4.13 | 1.89 to 6.15 | 5.81 | no |
| (ii) | all turns | 1,277,027 | 5.73 | 4.33 to 7.15 | 5.99 | no |
| (i) | gripping turns | 1,172,733 | 3.82 | 0.29 to 6.13 | 5.84 | no |
| (i) | all turns | 1,278,240 | 5.38 | 2.78 to 7.32 | 6.01 | no |

By band (gripping turns, (ii)): the slope is negative on throttle (more slip, the model turns less than the car): -3.1 to -7.3 deg/s
per 10 points of slip above 0.4 lateral g, explaining 2.1 to 8.4% there (largest: throttle over 0.6 at 0.8 to 1.1 lateral g, 8.4%).
Off throttle it is positive (+1.7 to +3.8; wheels slower than the road, the model turns less), explaining 3.7 to 4.6% above 0.8
lateral g. Under 0.4 lateral g it explains nothing (-0.3 to 0.0%).

Diagnostic rows (not an arm: the bands use lateral g, and the correction is a line fitted to the residual). V1 corrected by the
band means, and by band means plus slip, where slip is known:

| | All | Gentle | Medium | Near limit | Direction change | Gripping | Sliding | Runs 0.3 s or more | Runs 0.12 to 0.3 s | Direction change, unflagged |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| V1 | 17.16 | 11.40 | 11.23 | 12.88 | 24.71 | 12.37 | 40.39 | 55.87 | 30.56 | 13.26 |
| Band means | 17.04 | 11.61 | 11.25 | 12.60 | 24.61 | 12.18 | 40.29 | 55.91 | 30.33 | 13.13 |
| Band means + slip (ii) | 16.98 | 11.42 | 11.10 | 12.36 | 24.66 | 11.98 | 40.48 | 56.72 | 30.14 | 12.91 |
| its 95% interval | 15.03 to 19.10 | 10.26 to 12.84 | 10.42 to 11.83 | 11.39 to 13.38 | 20.46 to 28.99 | 11.20 to 12.73 | 35.84 to 45.44 | 49.28 to 64.57 | 27.01 to 33.58 | 11.96 to 13.86 |
| (ii): slip minus band means, paired per date | -0.06 (-0.16 to +0.04) | -0.19 (-0.35 to -0.06) | -0.14 (-0.27 to -0.03) | -0.24 (-0.37 to -0.10) | +0.06 (-0.10 to +0.21) | -0.20 (-0.29 to -0.11) | +0.19 (-0.11 to +0.53) | +0.81 (-0.04 to +2.08) | -0.19 (-0.41 to +0.03) | -0.22 (-0.32 to -0.10) |
| (ii): slip minus V1, paired per date | -0.17 (-0.36 to +0.03) | +0.02 (-0.78 to +0.84) | -0.13 (-0.36 to +0.10) | -0.51 (-0.77 to -0.25) | -0.05 (-0.30 to +0.19) | -0.39 (-0.61 to -0.11) | +0.10 (-0.28 to +0.52) | +0.85 (-0.12 to +2.24) | -0.43 (-0.75 to -0.09) | -0.35 (-0.61 to -0.03) |
| Band means + slip (i) | 17.13 | 11.58 | 11.38 | 12.62 | 24.73 | 12.20 | 40.49 | 56.54 | 30.19 | 13.03 |
| (i): slip minus band means, paired per date | +0.09 (-0.12 to +0.41) | -0.02 (-0.14 to +0.11) | +0.14 (-0.09 to +0.52) | +0.03 (-0.25 to +0.50) | +0.13 (-0.09 to +0.41) | +0.02 (-0.22 to +0.42) | +0.20 (-0.10 to +0.52) | +0.63 (-0.12 to +1.59) | -0.14 (-0.36 to +0.08) | -0.10 (-0.33 to +0.28) |

Direction changes with flagged turns: V1 39.91, band means 39.82, + slip (ii) 40.04, + slip (i) 40.02.

- Slip explains a small, real part of V1's residual on gripping turns with the session's own ratio: 0.20 of the gripping row
  (0.11 to 0.29) beyond the band means. With ratios from fit dates the same line gives nothing in the figure's rows (+0.02).
- A line in slip does not help the long slides: +0.81 on runs of 0.3 s or more.

### 3.12 My header predictions against the results

| Prediction | Predicted | Found | |
|---|---|---|---|
| T0 recall | 12 (5 to 22) | 8.1 | in range |
| T1 recall | 17 (8 to 28) | 11.1 | in range |
| T2 recall | 30 (18 to 45) | 8.1 | missed, too high |
| TX recall | 45 (30 to 65) | 5.9 | missed, too high |
| Areas T0 / T1 / T2 | 0.70 / 0.73 / 0.80 | 0.684 / 0.718 / 0.740 | in range |
| T2 minus T1, recall | +13 (+4 to +25) | -3.0 | missed |
| Held out by circuit, T0 / T1 / T2 | 7 / 10 / 22 | 3.7 / 4.4 / 5.2 | T2 missed |
| Short runs, T0 / T1 / T2 | 6 / 8 / 12 | 6.9 / 11.0 / 10.2 | in range |
| Decision 0.60 s before onset, T1 / T2 | 12 / 22 | 12.7 / 9.7 | T2 too high |
| Decision at onset, T1 / T2 | 22 / 38 | 11.0 / 26.5 | too high |
| Decision 0.32 s after onset, T1 / T2 | 35 / 50 | 48.5 / 59.6 | too low |
| Planted T1 / T0 | 85 or more / under 40 | 100 / 37.8 | held |
| Placebo | 2 to 6%, 0.50 to 0.62 | 3.0 to 6.7%, 0.57 to 0.60 | held (T1 0.7 over) |
| Ladder | both reproduce within 2 points; window, then threshold, then base | within 0.3; window, then ratio, then base | ratio not foreseen |
| Long runs above 5 / 8 / 10%, (ii) | 50 / 25 / 16 | 44.8 / 12.7 / 4.5 | 8 and 10% too high |
| Same-place base | 14 / 5 / 2 | 13.1 / 2.0 / 0.5 | 8 and 10% too high |
| Numerics's first kill | 0.70, fires | 0.787, does not fire | missed |
| Physics's kill | 4 times; 0.71 against 0.66; does not fire | 4.7 times; 0.756 against 0.658 | held |
| Slip passes 5% over 0.25 s before onset | 25% (base 8%) | 36.8% (13.3%) | too low |
| Gear constant between sessions | sd 1.0%, within a date under 0.5% | 1.04%, 0.55% | held |
| Zero check (i) within 2% | 85% of sessions or more | 71 of 72 | held |
| Item 7 | 1 to 4%, above zero | 4.1% (1.9 to 6.2) | held |

## 4. Limits

- **A miss shows only that this learner with these features missed.** The planted label shows the pipeline can find a two-input
  interaction among T1 inputs at this prevalence; it does not show it would find any function of them.
- **Few positives.** 135 turns on 23 dates. Recall at 2% carries an interval of about 6 points either side; tier differences under
  about 8 points cannot be told from zero.
- **The label.** Onset is located to about a quarter second (section 3.9). "0.32 s before onset" is somewhere from just before to
  about 0.6 s before the true start; "at onset" may already be inside the slide for some turns.
- **The false-alarm unit** is one gripping pass of a place where some long slide began, read once. It is not a rate per turn or
  per fix, and not Y3's "2% of unflagged turns". A detector run at every fix would alarm more often.
- **Thresholds set on fit dates** give 5 to 7.5% false alarms on check dates and 17 to 22% on an unseen circuit. Some of that may
  be score scale between the inner and the final models, not a shift between dates (3.2).
- **The lead-in stops at the window's start.** 5% of examples have under 1.52 s of history; the full-history subset agrees (3.2).
- **TX is not causal:** lat_g is centred over 0.5 s. It still adds nothing before onset.
- **The frozen slip features looked 0.32 s ahead** through their missing values (section 2, item 3). The rerun removes that; the
  slip tables of items 4 to 6 keep the two-sided rule, where it is a property of the measurement and not an input.
- **Slip.** rpm is refreshed about every 0.1 s; slip is unknown for 18% of fixes (gear 0, gear changes, low rpm); a gear change just
  before a window's start is not seen. rpm reads the differential, not a wheel.
- **Numerics's first kill depends on the reading:** 0.787 within place (the header's), 0.713 pooled over places.
- **Item 7** measures a line in slip inside bands of a forbidden signal, on V1's residual; it is not a model.
- The decision-time table is one classifier per decision fix, not one detector run over time. The short runs were not scored with
  the long runs' classifier.
- All of this is on the 27 development dates. Nothing held out was read.

## 5. Nonblockers

- `session_start` in `dev_extra.pkl` holds the window's first time stamp, not the session's start.
- Session `2026-04-06_090128_Inferno-86_fuji_a4813` is in setup period C but has the gear constant of periods A and B (+5.5%).
- Header erratum: T0 has 31 features, not 33.
