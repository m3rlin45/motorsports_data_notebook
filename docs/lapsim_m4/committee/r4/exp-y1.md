# Y1: the floor from repeat passes (experimenter report, round 4)

## 1. Summary

**Verdict.** No row is a plateau. In every read row the three correctors differ by far more than 0.5 (2.4 to 9.1), so by the
brief's rule the test has failed for that row; every row is open and enters the grid at zero. **Y1 closes no milestone: 14, 12 and
10 stay open on this evidence.** Runs of 0.3 s or more: no floor available (35 of 136 have a twin at 20%, 1 at 10%).
Other-date pairs, steering and speed matched, tightest rung that holds; % of the measured turn rate on the scored fixes [5 to 95%]:

| Row | Rung | Pairs / dates | Windows covered | Partner over root two | Corrected (V1) | Corrected (formula) | Residual transfer | V1, same fixes |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Gripping gentle | 15% | 717 / 24 | 28% | 10.4 [9.9, 11.1] | 6.2 [5.1, 7.3] | 6.4 [5.4, 7.5] | 7.3 [6.5, 8.3] | 10.0 [8.8, 11.4] |
| Gripping medium | 10% | 518 / 24 | 14% | 8.1 [7.8, 8.5] | 6.0 [5.5, 6.6] | 5.8 [5.2, 6.4] | 6.1 [5.7, 6.7] | 9.2 [8.1, 10.7] |
| Gripping near limit | 10% | 582 / 23 | 10% | 8.4 [8.0, 9.0] | 6.2 [5.8, 6.6] | 5.7 [5.2, 6.1] | 6.6 [6.2, 7.1] | 9.6 [8.7, 10.4] |
| Unflagged direction changes | 15% | 455 / 21 | 27% | 11.1 [10.3, 11.9] | 6.4 [5.8, 7.2] | 5.2 [4.2, 6.2] | 8.1 [7.6, 8.6] | 10.7 [9.8, 11.8] |
| **Gripping** | 10% | 1,257 / 24 | 10.5% | **8.4 [7.9, 8.8]** | **6.1 [5.7, 6.4]** | 5.6 [5.3, 6.0] | 6.5 [6.1, 6.9] | 9.2 [8.6, 9.8] |

- **Gripping by rung (20, 15, 10; then 7%, which does not hold):** uncorrected 11.1, 9.8, 8.4, 7.6, still falling; corrected 6.2,
  6.3, 6.1, 5.6, flat. Bracketed, not measured: at most about 8.4, about 6 if V1 responds to a mismatch as the car does.
- **In grid units** (12.4 x value / V1 on the same fixes) the bracket is 7.6 to 11.3. It holds the 9 that milestone 10 needs and the
  closing level 10.7; its upper end falls with every rung (12.9, 12.4, 11.3, then 10.8) and is 9.4 to 11.6 in the variants of 3.8.
- **Predictions.** Mine: reading right, corrected value in range (6.1 in 6 to 8.5); my kill fired on one clause (uncorrected 8.36
  below 8.5). Validation's need a plateau: not decided; its 8 to 10 holds the uncorrected 8.4, every corrected value is below it.
- **Pedals, gear, rpm** (same windows, other date, 10%): throttle and brake change the gripping floor by -0.10 [-0.23, +0.02]
  uncorrected, -0.06 [-0.23, +0.11] corrected: no lowering. Gear and rpm on top: not resolved at 10%, none at 15, 20% (3.7).
- **Partner as a predictor** (fit-date partners): 11.8 against V1's 9.1 on the same fixes at 10% (+2.7 [2.2, 3.2]); never at or
  below V1 at a rung that holds, so nothing is shown "reachable by a corner-aware predictor".

## 2. What was run

| Step | Script | Output | Wall time |
|---|---|---|---|
| Header frozen and hashed | | `r4/y1/header_frozen.md`, `header.sha256` (466a381a...), `scripts_at_header.sha256` | 2026-12-26 05:54 UTC |
| V1 and formula on all 7,668 windows under each rotation's parameters | `sim.py` | `pred.pkl`, `v1_check.pkl`, `out_sim.txt` | 40 s, 3 processes |
| Pairing: 2,757,752 candidate pairs, 440,352 kept (steering within 20%) | `pairs.py` | `pairs.pkl`, `out_pairs.txt` | 419 s, 4 workers |
| Tables, reading rule, tiers, sensitivities, grid | `analyse.py` | `out_analyse.txt`, `tables.csv`, `tiers.csv`, `reading_*.csv` | 43 s |
| Added after the header, descriptive only | `extras.py`, `summary_tables.py`, `summary_rows.py`, `summary_intervals.py` | `out_extras.txt`, `out_summary.txt`, `out_rows.txt`, `out_intervals.txt` | seconds |

- Data: the 27 development dates, 7,668 windows; V1 from the saved seed-814 fits (`r2/z3/eval/V1_r{k}_814.pkl`), nothing fitted
  but the formula (`h.formula_fit` on each rotation's fit frame). Bootstrap: 2,000 resamples of reference dates, seed 814.
- Before the header: `look.py`, `look2.py` (structure and inputs only) and the 200-turn debugging run (`debug/`,
  `debug_look.py`, `debug_look2.py`), as the header states.
- **V1 check:** re-simulated V1 through `merit.merit` gives 17.16 / 11.40 / 11.23 / 12.88 / 24.71 / 12.37 / 40.39, the required
  17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4; the largest difference from `chair_target_dc.pkl` per window is 6e-11. The
  replica of the figure used for subsets of fixes matches `merit.merit` on the seven rows to 0.0.
- The four scripts hashed at the header were not changed afterwards (`sha256sum -c scripts_at_header.sha256`: all OK).
- Disclosure: one closing shell line of mine ran a directory listing of `chair_only/` with its output discarded. No file there
  was opened and no name was shown or read.

**Where the brief could not be carried out as written (all three are in the frozen header).**
1. The 1 s of lead-in is the first second of the overlap, matched and not scored. Windows of a session are 1 s or more apart
   and the development files hold nothing between them, so no lead-in exists before a window.
2. Subsets of fixes are scored with a replica of the figure (`y1lib.figure`), because `merit.merit` takes whole windows only.
3. The 0.5 rule is read on the three values at the two tightest rungs that hold, not on intercepts: the extrapolation to zero
   mismatch was not carried into the brief.

The rule that an overlap must hold 60% of the reference window was added during the 200-turn debugging, after a first debugging
table without it showed that the closest pairs were short overlaps; it is in the header and its absence is a sensitivity (3.8).

**Deviations from the header.**
1. Four scripts were added after the header (last row of the table; `summary_intervals.py` writes `out_intervals.txt`). They reformat `tables.csv` and add descriptions: where the
   alignment shift ends up, which windows can never be a reference, where the pairs come from, differences against V1, and the grid
   rows for the residual-transfer and formula-corrected values. No number of `analyse.py` depends on them.
2. `out_analyse.txt` and `tables.csv` carry a row labelled "all". It is the covered windows pooled (99% gripping). It is not an
   all-turns figure and none is given: the sliding row never has 80% of its windows.
3. Nothing else. The estimator, tolerances, rungs, pools and the reading are as frozen.

**My prediction against the result (other date, tier 1, tightest rung that holds).**

| Row | Uncorrected, predicted | Result | Corrected, predicted | Result | Rung, predicted | Result |
|---|---|---:|---|---:|---|---|
| Gripping gentle | 9.5 to 13 | 10.4 | 6.5 to 10 | 6.2 (miss) | 20% or none | 15% (miss) |
| Gripping medium | 9 to 11 | 8.1 (miss) | 6 to 8.5 | 6.0 | 15% | 10% (miss) |
| Gripping near limit | 8.5 to 10.5 | 8.4 (miss) | 6 to 8.5 | 6.2 | 15% or 10% | 10% |
| Unflagged direction changes | 9 to 11.5 | 11.1 | 5 to 8 | 6.4 | 20% or none | 15% (miss) |
| Gripping | 9 to 11 | 8.4 (miss) | 6 to 8.5 | 6.1 | 10% | 10% |

- Right: the test fails in every row with two rungs that hold; the uncorrected gripping value changes by more than 0.3 (1.41); no
  plateau; grid units (uncorrected 11.3 in 11 to 14, corrected 8.2 in 8 to 11); same date lower than other date by 0.86 (0.5 to 2);
  both tier changes; sliding coverage under 80%.
- Wrong: every miss is on the low side. Also residual transfer 6.5 (predicted 7 to 9), V1 on the same fixes 9.2 (9.5 to 12.5),
  formula-corrected below V1-corrected by 0.42 at 10% (0.5 to 2.5), and 35 runs of 0.3 s or more have a twin at 20% (I said
  fewer than 14) and one at 10% (I said none).
- Kill: fired on the uncorrected clause (8.36 outside 8.5 to 11.5); not on the corrected clause; no row is a plateau.

## 3. Tables

All values are percent of the measured turn rate on the scored fixes, date mean as in `merit.py`; brackets are 5 to 95% over
2,000 resamples of reference dates. "Pairs" are distinct unordered pairs; a rung holds with 200 pairs on 15 dates.
P = partner's yaw as a predictor; F = P over root two; B = known-answer bias (V1's simulated yaw in both passes, over root two).
The bias columns carry no interval. Every level of every row and rung is in `out_intervals.txt` with its interval.

### 3.1 V1 re-simulated on check dates, whole windows (`out_analyse.txt`)

| Row | V1 | 5 to 95% | Pooled | Turns | Dates |
|---|---:|---|---:|---:|---:|
| All | 17.16 | 15.42 to 18.89 | 18.51 | 7,668 | 27 |
| Gentle | 11.40 | 10.35 to 12.61 | 12.72 | 832 | 27 |
| Medium | 11.23 | 10.70 to 11.82 | 11.85 | 2,356 | 27 |
| Near limit | 12.88 | 12.04 to 13.77 | 13.53 | 3,556 | 26 |
| Direction change | 24.71 | 21.29 to 27.99 | 27.31 | 924 | 26 |
| Direction change, unflagged | 13.26 | 12.45 to 14.02 | 13.08 | 568 | 26 |
| Direction change, flagged | 39.91 | 35.97 to 43.94 | 43.08 | 356 | 24 |
| Gripping | 12.37 | 11.66 to 13.04 | 12.90 | 7,280 | 27 |
| Sliding | 40.39 | 36.62 to 44.17 | 42.86 | 388 | 26 |
| Runs of 0.3 s or more | 55.87 | 49.83 to 62.04 | 55.10 | 136 | 23 |
| Runs of 0.12 to 0.3 s | 30.56 | 28.13 to 33.22 | 30.94 | 252 | 25 |

### 3.2 Main case: other date, steering and speed, gripping row, by rung

| Rung | Pairs | Windows | Dates | Covered windows / fixes | P | F | B (V1) | Corrected (V1) | B (formula) | Corrected (formula) | Transfer | V1, same fixes | P minus V1 | Holds |
|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|
| 20% | 52,427 | 5,075 | 24 | 69.7% / 46.4% | 15.7 [15.4, 16.0] | 11.1 [10.9, 11.3] | 9.1 | 6.2 [5.8, 6.6] | 10.0 | 4.7 [4.2, 5.2] | 8.2 [7.8, 8.5] | 10.7 [10.1, 11.2] | +5.0 [4.6, 5.5] | yes |
| 15% | 14,706 | 3,225 | 24 | 44.3% / 27.0% | 13.8 [13.5, 14.2] | 9.8 [9.5, 10.0] | 7.4 | 6.3 [5.9, 6.7] | 8.0 | 5.4 [5.0, 5.8] | 7.3 [6.9, 7.7] | 9.7 [9.2, 10.3] | +4.1 [3.7, 4.5] | yes |
| 10% | 1,257 | 763 | 24 | 10.5% / 4.7% | 11.8 [11.2, 12.5] | 8.4 [7.9, 8.8] | 5.6 | 6.1 [5.7, 6.4] | 6.1 | 5.6 [5.3, 6.0] | 6.5 [6.1, 6.9] | 9.2 [8.6, 9.8] | +2.7 [2.2, 3.1] | yes |
| 7% | 122 | 98 | 21 | 1.3% / 0.4% | 10.7 [9.5, 12.3] | 7.6 [6.7, 8.7] | 4.5 | 5.6 [4.6, 6.7] | 4.6 | 5.5 [4.6, 6.7] | 5.7 [4.7, 6.8] | 8.7 [7.6, 10.2] | +2.0 [1.3, 2.8] | no |
| 5% | 19 | 16 | 7 | 0.2% / 0.04% | 12.3 [10.5, 13.9] | 8.7 [7.4, 9.8] | 4.0 | 7.4 [6.0, 8.6] | 3.3 | 7.8 [6.5, 8.9] | 7.7 [6.9, 8.5] | 11.1 [9.3, 13.1] | +1.2 [-1.5, 3.5] | no |

- Pooled over fixes instead of the date mean, at 20 / 15 / 10%: P 15.7 / 13.8 / 11.3, V1 11.1 / 10.1 / 9.0.
- Dates clipped at zero in the quadrature: none at 20, 15 and 10%; two of 21 at 7%.
- Differences against V1 on the same fixes at 10% (`out_extras.txt`): F -0.81 [-1.25, -0.36]; corrected -3.10 [-3.61, -2.66];
  transfer -2.70 [-3.13, -2.29]. As a share of V1: F 1.04, 1.00, 0.91, 0.87 at 20, 15, 10, 7%; corrected 0.58, 0.64, 0.66, 0.64.
- Disjoint bands (pairs whose tightest rung is that one) agree with the cumulative rungs: F 11.4, 9.8, 8.4, 7.6 and corrected
  6.2, 6.3, 6.1, 5.6 at 20, 15, 10, 7% (40,488, 13,701, 1,158 and 108 pairs).

### 3.3 Reading rule, other date, tier 1 (`reading_other_date_tier1.csv`)

| Row | Rungs that hold | Two tightest | F | Corrected (V1) | Corrected (formula) | Change, F | Change, corrected | Spread of the three | Reading |
|---|---|---|---|---|---|---:|---:|---|---|
| Gripping gentle | 20, 15 | 15, 20 | 10.43, 11.77 | 6.20, 6.12 | 6.40, 6.17 | 1.34 | 0.08 | 4.23, 5.65 | open: test failed |
| Gripping medium | 20, 15, 10 | 10, 15 | 8.12, 9.96 | 6.02, 6.39 | 5.76, 5.76 | 1.84 | 0.37 | 2.36, 4.20 | open: test failed |
| Gripping near limit | 20, 15, 10 | 10, 15 | 8.44, 9.67 | 6.16, 6.43 | 5.67, 5.51 | 1.23 | 0.28 | 2.77, 4.16 | open: test failed |
| Unflagged direction changes | 20, 15 | 15, 20 | 11.06, 12.01 | 6.43, 5.44 | 5.17, 2.91 | 0.95 | 0.98 | 5.89, 9.09 | open: test failed |
| Gripping | 20, 15, 10 | 10, 15 | 8.36, 9.77 | 6.06, 6.27 | 5.64, 5.43 | 1.41 | 0.21 | 2.72, 4.33 | open: test failed |
| Sliding | 20 | | | | | | | | open: one rung holds |
| Runs of 0.3 s or more | none | | | | | | | | no floor available |
| Runs of 0.12 to 0.3 s | none | | | | | | | | open: no rung holds |

- The uncorrected value fails the plateau test in every row on its own (change 0.95 to 1.84). The corrected value passes it for
  gentle, near limit and gripping (0.08, 0.28, 0.21), which the rule does not accept alone.
- **What makes the test fail.** The two correctors nearly agree at the tightest rung (gripping at 10%: 6.06 with V1, 5.64 with the
  formula, 0.42 apart). The spread comes from the uncorrected value, 2.3 above them: the mismatch is still most of the difference.
- The same reading holds for the same-date pool, for tiers 2 and 3, and for all three sensitivities (section 3.8).
- **Beside validation's ranges** (not decided: no plateau). Uncorrected: gentle 10.4 in 9 to 11; medium 8.1 below 8.5 to 10; near
  limit 8.4 in 7.5 to 9.5; unflagged direction changes 11.1 above 8 to 10; gripping 8.4 in 8 to 10. Corrected (6.0 to 6.4): below
  every range. Its kill (a gripping plateau under 7 or over 11) cannot fire without a plateau.
- By type the rows sit at different rungs, so they do not rank the types. At a common rung (15%) the types are alike:
  F 10.4, 10.0, 9.7, 11.1 and corrected 6.2, 6.4, 6.4, 6.4 for gentle, medium, near limit, unflagged direction changes.

### 3.4 Coverage and the flagged rows (other date, tier 1)

Share of the row's windows with a partner, percent:

| Row | 20% | 15% | 10% | 7% | 5% |
|---|---:|---:|---:|---:|---:|
| Gentle | 41.1 | 28.1 | 10.1 | 3.2 | 0.7 |
| Medium | 74.1 | 51.7 | 14.1 | 2.0 | 0.3 |
| Near limit | 75.5 | 45.6 | 9.6 | 0.7 | 0.1 |
| Direction change | 42.5 | 19.4 | 0.8 | 0 | 0 |
| Direction change, unflagged | 54.9 | 27.3 | 1.1 | 0 | 0 |
| Direction change, flagged | 22.8 | 6.7 | 0.3 | 0 | 0 |
| Gripping | 69.7 | 44.3 | 10.5 | 1.3 | 0.2 |
| Sliding | 23.2 | 7.0 | 0.3 | 0 | 0 |
| Runs of 0.3 s or more | 25.7 | 9.6 | 0.7 | 0 | 0 |
| Runs of 0.12 to 0.3 s | 21.8 | 5.6 | 0 | 0 | 0 |

- No row reaches 80% at any rung, so there is no all-turns figure.
- **Runs of 0.3 s or more with a twin, of 136:** other date 35, 13, 1, 0, 0 at 20, 15, 10, 7, 5% (150 pairs on 12 dates at
  20%: the row never holds); same date 33, 9, 0, 0, 0. No floor available.
- The flagged turns that do have a twin are the mild ones: V1 scores 14.6 on the 90 covered sliding windows at 20% against 40.4
  for the row. Their values (`out_rows.txt`) say nothing about slides.

### 3.5 The figure's rows for the partner predictor (other date, fit dates only, tier 1; `out_rows.txt`)

| Row | Rung | Turns | Dates | Pairs | P | P pooled | V1, same fixes | V1 pooled | P minus V1 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Gentle | 15% | 222 | 24 | 616 | 14.8 [14.0, 15.6] | 13.7 | 10.2 [9.0, 11.6] | 8.4 | +4.6 [3.5, 5.5] |
| Medium | 10% | 307 | 24 | 464 | 11.4 [10.9, 11.9] | 11.3 | 9.2 [8.1, 10.7] | 8.9 | +2.1 [0.9, 3.1] |
| Near limit | 10% | 316 | 23 | 529 | 11.8 [11.1, 12.7] | 11.0 | 9.4 [8.7, 10.3] | 8.7 | +2.4 [1.7, 3.2] |
| Direction change | 15% | 173 | 21 | 449 | 15.2 [14.5, 16.1] | 14.4 | 11.3 [10.2, 12.5] | 10.5 | +3.9 [2.9, 4.9] |
| Direction change, unflagged | 15% | 150 | 20 | 400 | 15.1 [14.4, 16.0] | 14.3 | 10.6 [9.7, 11.7] | 9.9 | +4.5 [3.7, 5.3] |
| Direction change, flagged | 20% | 72 | 18 | 259 | 16.9 [15.8, 18.0] | 17.3 | 14.7 [13.2, 16.2] | 15.7 | +2.2 [0.6, 4.0] |
| Gripping | 10% | 702 | 24 | 1,121 | 11.8 [11.2, 12.5] | 11.2 | 9.1 [8.5, 9.8] | 8.8 | +2.7 [2.2, 3.2] |
| Sliding | 20% | 80 | 20 | 275 | 17.2 [16.1, 18.4] | 17.4 | 14.8 [13.4, 16.2] | 15.7 | +2.4 [1.0, 3.9] |
| Runs of 0.3 s or more | 20% | 33 | 12 | 137 | 17.4 [16.1, 18.7] | 18.1 | 15.7 [13.5, 17.9] | 14.9 | +1.7 [-0.2, 3.9] |
| Runs of 0.12 to 0.3 s | 20% | 47 | 19 | 140 | 17.0 [15.9, 18.2] | 16.9 | 15.0 [13.3, 16.7] | 16.3 | +2.0 [0.0, 4.1] |

Each row is at its tightest rung that holds (the two run rows never hold; shown at 20%). The partner is worse than V1 in every
row. No all-turns row (coverage).

### 3.6 Same date beside other date (gripping, tier 1)

| Rung | Pairs / dates | Covered windows | F | Corrected (V1) | Corrected (formula) | Transfer | V1, same fixes | F in grid units |
|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 20% | 33,647 / 27 | 73.9% | 10.4 [10.2, 10.7] | 5.8 [5.4, 6.2] | 4.6 [4.2, 5.0] | 7.3 [6.9, 7.7] | 10.7 [10.1, 11.2] | 12.1 |
| 15% | 12,318 / 27 | 50.3% | 9.1 [8.8, 9.3] | 5.8 [5.4, 6.1] | 5.0 [4.7, 5.3] | 6.4 [6.0, 6.8] | 10.0 [9.4, 10.5] | 11.2 |
| 10% | 1,570 / 27 | 14.7% | 7.5 [7.2, 7.9] | 5.4 [5.1, 5.9] | 5.1 [4.7, 5.5] | 5.6 [5.2, 6.1] | 9.4 [8.8, 10.0] | 9.9 |
| 7% (does not hold) | 138 / 21 | 2.0% | 6.5 [5.8, 7.5] | 5.2 [4.4, 6.3] | 5.0 [4.2, 6.1] | 5.2 [4.5, 6.1] | 9.3 [8.4, 10.4] | 8.7 |

Same date is lower than other date by 0.7 to 0.9 uncorrected and 0.4 to 0.6 corrected at the rungs that hold. Reading: open, test
failed (spread 2.45 and 4.08).

### 3.7 Do more matched inputs lower it? (same reference windows, gripping; `tiers.csv`)

Windows with a partner in the higher tier; the floor from their lower-tier partners against the floor from their higher-tier
partners. Change = higher minus lower.

| Pool | Tiers | Rung | Windows / dates | Pairs, lower / higher | F change | Corrected change |
|---|---|---:|---:|---:|---:|---:|
| Other date | steering, speed -> + throttle, brake | 20% | 3,574 / 24 | 46,851 / 18,537 | -0.19 [-0.26, -0.11] | -0.05 [-0.14, +0.06] |
| | | 15% | 1,607 / 24 | 10,937 / 4,002 | -0.06 [-0.16, +0.04] | +0.04 [-0.13, +0.22] |
| | | 10% | 263 / 23 | 549 / 380 | -0.10 [-0.23, +0.02] | -0.06 [-0.23, +0.11] |
| Other date | + throttle, brake -> + gear, rpm | 20% | 3,177 / 24 | 18,058 / 15,630 | -0.02 [-0.04, 0.00] | -0.04 [-0.07, -0.02] |
| | | 15% | 1,339 / 24 | 3,720 / 3,220 | -0.02 [-0.04, +0.01] | -0.02 [-0.06, +0.01] |
| | | 10% | 188 / 21 | 314 / 274 | -0.02 [-0.07, +0.03] | -0.14 [-0.41, +0.02] |
| Other date | steering, speed -> all six | 20% | 3,177 / 24 | 45,248 / 15,630 | -0.22 [-0.29, -0.15] | -0.14 [-0.23, -0.05] |
| | | 15% | 1,339 / 24 | 10,097 / 3,220 | -0.06 [-0.17, +0.05] | +0.04 [-0.14, +0.22] |
| | | 10% | 188 / 21 | 457 / 274 | -0.05 [-0.17, +0.07] | -0.24 [-0.52, +0.01] |
| Same date | steering, speed -> + throttle, brake | 20% | 4,060 / 27 | 31,000 / 16,208 | -0.32 [-0.38, -0.26] | -0.23 [-0.31, -0.15] |
| | | 15% | 1,996 / 27 | 9,499 / 4,659 | -0.22 [-0.30, -0.13] | -0.20 [-0.26, -0.14] |
| | | 10% | 431 / 26 | 813 / 543 | -0.12 [-0.21, -0.04] | -0.09 [-0.17, -0.02] |
| Same date | + throttle, brake -> + gear, rpm | 20% | 3,755 / 27 | 15,930 / 14,839 | -0.04 [-0.05, -0.02] | -0.03 [-0.05, -0.01] |
| | | 15% | 1,789 / 27 | 4,489 / 4,128 | -0.03 [-0.05, -0.02] | -0.03 [-0.04, -0.02] |
| | | 10% | 366 / 26 | 492 / 456 | -0.02 [-0.04, -0.01] | -0.02 [-0.03, 0.00] |
| Same date | steering, speed -> all six | 20% | 3,755 / 27 | 30,329 / 14,839 | -0.36 [-0.42, -0.31] | -0.25 [-0.33, -0.16] |
| | | 15% | 1,789 / 27 | 9,113 / 4,128 | -0.27 [-0.36, -0.17] | -0.24 [-0.30, -0.18] |
| | | 10% | 366 / 26 | 757 / 456 | -0.16 [-0.26, -0.07] | -0.14 [-0.22, -0.05] |

- By the reading fixed in the header, **other date:** throttle and brake "do not lower it" at every rung that holds (both
  intervals inside -0.3 to +0.3). Gear and rpm on top: "does not" at 20 and 15%, "not resolved" at 10% (the corrected interval
  reaches -0.41). All six against steering and speed: "does not" at 20 and 15%, "not resolved" at 10%.
- **Same date:** throttle and brake are "not resolved" at 20% (-0.32, interval to -0.38) and "do not lower it" at 15 and 10%;
  gear and rpm on top "do not" at any rung; all six are "not resolved" at 20 and 15% and "do not" at 10%. The same-date changes
  from throttle and brake are all negative with intervals clear of zero, 0.1 to 0.3 in size: a small effect, at or under the
  0.3 line.
- No comparison reads "lowers it" (below -0.3, corrected and uncorrected alike).
- Of the 1,257 gripping pairs within 10% on steering and speed, 380 are also within the throttle and brake tolerances and 274
  within all six.
- Which criterion drops pairs (other date, ordered pairs, 60% overlap, `out_analyse.txt`): at 10% steering keeps 5,070, speed
  leaves 1,623, throttle 528, brake 499, gear 385, rpm 363. Speed is the criterion that binds.

### 3.8 Sensitivities (other date, tier 1, gripping; the two tightest rungs that hold)

| Variant | Rung | Pairs | F | Corrected (V1) | Corrected (formula) | V1, same fixes | F in grid units |
|---|---:|---:|---:|---:|---:|---:|---:|
| Main | 10% | 1,257 | 8.4 [7.9, 8.8] | 6.1 [5.7, 6.4] | 5.6 [5.3, 6.0] | 9.2 [8.6, 9.8] | 11.3 |
| | 15% | 14,706 | 9.8 [9.5, 10.0] | 6.3 [5.9, 6.7] | 5.4 [5.0, 5.8] | 9.7 [9.2, 10.3] | 12.4 |
| Every overlap fix scored (no lead-in left out) | 10% | 1,257 | 8.5 [8.2, 8.8] | 6.1 [5.8, 6.5] | 5.8 [5.5, 6.2] | 9.0 [8.5, 9.6] | 11.6 |
| | 15% | 14,706 | 10.2 [9.9, 10.4] | 6.4 [6.0, 6.8] | 5.8 [5.4, 6.1] | 9.8 [9.3, 10.3] | 12.8 |
| No alignment shift | 10% | 669 | 7.7 [7.4, 8.1] | 5.4 [5.1, 5.7] | 4.9 [4.5, 5.2] | 8.7 [8.2, 9.4] | 10.9 |
| | 15% | 9,739 | 9.2 [9.0, 9.5] | 5.5 [5.1, 5.8] | 4.3 [3.8, 4.8] | 9.5 [9.0, 10.0] | 12.1 |
| Any overlap of 1.5 s or more (no 60% rule) | 5% | 499 | 8.5 [7.7, 9.4] | 7.0 [6.3, 7.6] | 6.9 [6.3, 7.5] | 11.2 [9.8, 12.7] | 9.4 |
| | 7% | 1,874 | 9.2 [8.6, 9.8] | 7.3 [6.9, 7.6] | 7.1 [6.7, 7.4] | 10.6 [9.8, 11.5] | 10.7 |

- Every variant reads "open: test failed" for every read row (spread of the three at the tightest rung: 2.7, 2.7, 2.8, 1.6).
- **The upper end of the bracket in grid units depends on the variant:** 11.3 main, 11.6 with the lead-in scored, 10.9 without
  the shift, 9.4 without the 60% rule, 9.9 on the same date (3.6). Only some of these are above the closing level 10.7.
- Scoring the lead-in changes the read rows by 0.1 to 0.7 uncorrected and under 0.3 corrected (`out_analyse.txt`).
- Without the 60% rule the 7 and 5% rungs hold, but a short overlap can be a stretch where the steering is small beside the
  turn's own RMS, so the tolerance means less there. The corrected values are higher (7.0 to 7.3) and the three closer.

### 3.9 The grid

By the rule: no row has a plateau, so every row enters at zero error and no milestone is closed. With validation's levels: 10%
would close at a gripping plateau of 10.7; there is none.

For orientation only, the grid with gripping at each estimate from the 10% rung (none is a plateau; grid units =
12.37 x value / V1 on the same fixes; arithmetic on V1's per-window errors as `levels.py` does; `out_extras.txt`; the raw values'
intervals are in 3.2):

| Gripping at | Raw | Grid units | All turns, sliding as V1 (40.4) | All turns, sliding at zero | Sliding needed for 14 | for 12 | for 10 |
|---|---:|---:|---:|---:|---:|---:|---:|
| V1 today | | 12.37 | 17.16 | 11.64 | 24.1 | 8.7 | none |
| Uncorrected F (upper estimate) | 8.36 | 11.28 | 16.42 | 10.61 | 28.8 | 17.1 | none |
| Residual transfer (upper estimate if independent) | 6.46 | 8.72 | 14.81 | 8.21 | 37.0 | 28.0 | 17.7 |
| Corrected with V1 (no guaranteed sign) | 6.06 | 8.18 | 14.49 | 7.70 | 38.3 | 29.7 | 20.1 |
| Corrected with the formula (no guaranteed sign) | 5.64 | 7.61 | 14.17 | 7.16 | 39.7 | 31.3 | 22.2 |

- **14:** open. Gripping at any of these estimates still needs sliding at 29 to 40; with sliding untouched the best is 14.2.
- **12:** open. It needs sliding at 17 to 31, depending on where in the bracket the gripping floor is.
- **10:** open. It needs sliding at about 18 to 22 if the floor is at the lower three estimates. If the floor were at the
  uncorrected value, 10 would be out of reach even with every flagged turn at zero (10.6). That value is not a plateau: in grid
  units it reads 12.9, 12.4, 11.3 at 20, 15, 10% and 10.8 at 7%.

## 4. Limits

- **The test failed under its own rule.** Input mismatch at the rungs that hold is as large as the floor (bias 5.6 at 10%
  against F 8.4). The result is a bracket, and which end is right depends on whether V1 responds to a mismatch as the car does.
- **Coverage.** The 10% rung covers 10.5% of gripping windows and 4.7% of their fixes, the passes that repeat best: V1 scores
  9.2 there against 12.4 for the row. Grid units assume the floor is the same share of V1's error on the uncovered turns.
- **What cannot be a reference.** 205 windows shorter than 1.52 s (105 medium, 98 gentle, 2 near limit), and 418 windows on
  three dates with no other date in the same circuit and setup period. The first second of every overlap is not scored.
- **Choices of mine in the header:** speed held to half the steering share, pedal and gear scales, the 60% overlap, the
  alignment shift of up to 6 m (19 to 25% of main-case pairs end at -6 or +6 m), every window weighted once.
- **Intervals** resample reference dates only. Partner dates are shared between resamples and most pairs are counted from both
  sides, so the intervals are too narrow by an amount I did not measure.
- **Corner-aware.** Twins share the place, so this is a floor for a model that may know the corner. A model within the rules
  cannot, and its floor is no lower.
- Reading the partner's yaw by linear interpolation smooths its noise a little, which lowers F; position error raises it.
  Neither was measured.
- Tiers: the comparison says matching pedals, gear and rpm adds under 0.3 on gripping turns that have twins. It says nothing
  about slides, which have no twins, and it is not a test of a model that uses those inputs.
- Model-arm checks of the common brief (gate, bounds, starts, extremes, confusion table) do not apply: no model arm.

## 5. Nonblockers

- `session_start` in `data/dev_extra.pkl` equals each window's own first sample time, not the session's start.
- Every `uv run` prints a deprecation warning for the pre-release mode `if-necessary-or-explicit`.
- The closing level 10.7 is a whole-row value; the rules do not say how a floor measured on the covered part of a row converts.

## Files (`r4/y1/`)

`header_frozen.md`, `header.sha256`, `scripts_at_header.sha256`; `y1lib.py`, `sim.py`, `pairs.py`, `analyse.py`; `extras.py`,
`summary_tables.py`, `summary_rows.py`, `summary_intervals.py`; `out_sim.txt`, `out_pairs.txt`, `out_analyse.txt`, `out_extras.txt`,
`out_summary.txt`, `out_rows.txt`, `out_intervals.txt`; `tables.csv`, `tiers.csv`, `reading_*.csv`; `pred.pkl`, `v1_check.pkl`, `pairs.pkl` (derived, can be deleted
when the cycle closes); `look.py`, `look2.py`, `debug_look.py`, `debug_look2.py`, `debug/` (before the header).
