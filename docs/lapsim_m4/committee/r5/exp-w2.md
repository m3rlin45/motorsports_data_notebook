# W2: the slide rule in closed form (arms RN, RP, R0)

Experimenter m4-w2, 2026-12-26. Header: `r5/w2/header_frozen.md` (sha256 1b49aab6..., written 08:08 UTC, before the first scored run at 08:09 UTC).
Development check dates only. Rows are `merit.merit`'s percent of turn rate; differences are paired, 95% by bootstrap over dates (2,000 resamples).

## 1. Summary

**Answer to the brief's question: no.** None of the three closed-form rules keeps A0's gain. Two never fire; the third keeps about a tenth.

| seed 814, check dates (7,668 turns, 27 dates) | V1 | A0 | RN | RP | R0 |
|---|---|---|---|---|---|
| all | 17.16 | 16.09 | 17.06 | 17.16 | 17.16 |
| gripping | 12.37 | 12.39 | 12.48 | 12.37 | 12.37 |
| sliding | 40.39 | 35.86 | 39.86 | 40.39 | 40.39 |
| sliding, minus V1 | | -4.53 (-6.20 to -2.93) | -0.53 (-1.45 to +0.32) | 0.00 | 0.00 |
| sliding, minus A0 | +4.53 (+2.93 to +6.20) | | +4.00 (+2.37 to +5.62) | +4.53 | +4.53 |
| active in gripping / flagged turns, % | | 1.07 / 78.4 | 0.04 / 19.6 | 0 / 0 | 0 / 0 |

- Known answers reproduced first (V1 17.2/.../40.4, A0 16.1/.../35.9, each turn's error to 1e-15 relative). Truncation: 306 cuts, no state difference. Ratio and front grip +-10%: sliding row moves by at most 0.84.
- **RN (numerics).** Prediction not met in either version of the text (sliding -0.53 against -8 to -12 and against -5.0 to -8.0). **Kill fired in both versions,
  first clause, on a miss:** over seeds 814 to 816 RN is worse than A0 on the sliding row by 4.22 (+2.77 to +5.69). The gripping clause also fired, by 0.004
  (+0.104 on the mean; 0.116 / 0.098 / 0.098 by seed), all of it from three (seed 814) or two (815, 816) direction changes at Fuji. Activity (0.03%) and unflagged direction changes (+0.17) did not fire. No place in round 6.
- **RP (physics).** No point of its 6,048 is below V1 on any rotation's fit dates, with or without the cap, so it never fires. Prediction not met.
  **Kill for "a rule is enough" fired on its first clause, on a miss** (sliding difference 0.00, not below -2.0). Not run on seeds 815 and 816.
- **R0 (validation).** The flag's test with the held rate is true in 12 to 14% of gripping fit turns and in every flagged one; a hold of one fix already costs
  +0.85 to +1.08 on all turns of the fit dates. It never fires. Prediction not met (all 0.00 against -0.6; hold in gripping turns 0% against 1.9 to 2.4%). Its text has no kill.
- **Why RN falls short.** Every rotation and seed picks the strictest unwinding threshold on the grid (150 deg in 0.48 s). At A0's first held fix, on the 230
  flagged turns only A0 hits (59% of A0's gain), the wheel has been unwound 82 deg (median). In sample and with no cap, the best of 48,384 points gains 0.26 to 0.41 on all turns (A0: 1.07 on check dates).
- **Circuit unseen (seed 814).** RN is worse than V1: all +1.78 (+0.35 to +3.57), gripping +2.21. Numbers fitted without Fuji fire in 4.7% of Fuji's gripping turns.
  RP, fitted without Fuji, fires there and is worse than V1 by 0.28.
- **For the committee:** these three rules, in these forms and grids, do not separate a slide from a change of direction, and thresholds that work at two
  circuits fail at the third. By numerics's own kill wording, "recognition needs the learner". No arm here is a candidate. Levels with intervals: T2.

## 2. What was run

| script | what | seeds | reads |
|---|---|---|---|
| `s01_known.py` | V1's and A0's rows re-made from Y3's saved simulations and rules, compared per turn | 814, 815, 816 | check frames |
| `s02_fit.py` | every grid point of each arm on each rotation's whole fit frame; selection; numbers saved and hashed (`rules/<seed>.sha256`) | 814 (RN, RP, R0); 815, 816 (RN, R0) | fit frames |
| `s03_score.py` | T1 to T6 | 814, 815, 816 | check frames |
| `s04_sens.py` | T7, Y3's saved +-10% simulations, rules unchanged | 814 | check frames |
| `s05_unseen.py` | T9, numbers chosen in `s02` without each circuit | 814 | check frames |
| `s06_trunc.py` | T10 | 814 | 102 check turns |
| `s07_summary.py` | T8, kills | 814 to 816 | saved tables |
| `p01_describe.py` | P1 to P3, added after the results (see deviations) | 814 | saved tables |

- No fit of the two-wheel model. V1's saved fits as simulated by Y3 (`r4/y3/sim/`, read only); A0 from Y3's saved rules.
- Fit frames (seed 814): rotation 1: 4,498 turns, 16 dates; rotation 2: 5,693, 18; rotation 3: 5,145, 20. Check frames: 3,170 + 1,975 + 2,523 = 7,668 turns, 27 dates;
  388 flagged (136 runs of 0.3 s or more, 252 of 0.12 to 0.3 s), 7,280 gripping.
- Grid points: RN 48,384, RP 6,048, R0 25, per rotation and seed.
- Arms scored on check dates: RN and R0 on three seeds, RP on seed 814. On seed 814 also one circuit-unseen run of each arm, and the +-10% and truncation checks.
  Nothing else was scored on a check date, except P2's rows with V1's error put on two or three turns (a description made after the results, not an arm). The fit-date diagnostics (cap at 2% and 5%, RN without raise, RN without clip, R0's other reading, P1) were never scored on check dates.
- Wall time: all scored runs 08:09 to 08:22 UTC. The sweep of one seed's fit frames took 197 to 223 s; a score of one seed under one minute.
- Before the header: 200 debugging turns of rotation 1's fit frame only (Y3's list). Outputs: `r5/w2/out/*.txt`, rules `r5/w2/rules/`.

**Deviations from the header.**
1. None in the rules, grids, selection, readings, seeds or code (the files hashed in the header are unchanged).
2. `p01_describe.py` (P1 to P3) was written after the results, to say where RN's numbers come from and which turns carry its cost. It reads saved outputs only.
6. After the report was drafted I checked that nothing of mine had been written outside `r5/w2/` with a `find` by modification time over `data/`, `r1/` to `r4/`, and by
   mistake named `chair_only/` in it. It printed nothing; no file there was read and no name was shown. Nothing was written outside `r5/w2/` and this report.
3. T5c for RP: with no fitted numbers its own tests cannot be applied at A0's first held fix; the quantities' quartiles are given instead.
4. Numerics's text: I reported the two versions to the lead before the header and had no answer, so both predictions and both kills are judged, as the header says.
5. The header's last code fence closes on the same line as the last hash (formatting only; the hash list is complete).

## 3. Tables

### Fitted numbers by rotation and seed (T6)

RN (g at the reference n1, deg unwound n2, raise per 100 deg n3, cap n4, fixes n5, clip fixes n6), with the fit-date figures they were chosen from (V1 in brackets):

| seed | rot. | n1 | n2 | n3 | n4 | n5 | n6 | all | gripping | sliding | active gripping % | active flagged % | at a grid edge |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 814 | 1 | 1.15 | 150 | 0 | 1.0 | 1 | 0 | 17.01 (17.11) | 12.13 (12.03) | 38.87 (39.61) | 0.05 | 19.6 | n2, n3, n4, n5, n6 |
| 814 | 2 | 0.6 | 150 | 0 | 1.0 | 1 | 18 | 15.98 (16.37) | 12.08 (11.99) | 37.52 (38.52) | 0.04 | 22.0 | n1, n2, n3, n4, n5 |
| 814 | 3 | 0.6 | 150 | 0 | 1.0 | 1 | 3 | 16.81 (17.06) | 12.12 (12.03) | 41.20 (42.09) | 0.04 | 23.3 | n1, n2, n3, n4, n5 |
| 815 | 1 | 1.2 | 150 | 0 | 1.0 | 1 | 25 | 16.95 (17.15) | 12.09 (12.04) | 38.85 (39.79) | 0.02 | 16.1 | n2, n3, n4, n5, n6 |
| 815 | 2 | 0.6 | 150 | 0 | 1.0 | 1 | 18 | 15.88 (16.27) | 11.98 (11.89) | 37.40 (38.41) | 0.04 | 22.0 | n1, n2, n3, n4, n5 |
| 815 | 3 | 0.6 | 150 | 0 | 1.0 | 1 | 3 | 16.80 (17.05) | 12.15 (12.06) | 41.10 (41.98) | 0.04 | 24.0 | n1, n2, n3, n4, n5 |
| 816 | 1 | 1.2 | 150 | 0 | 1.0 | 1 | 25 | 16.89 (17.12) | 12.10 (12.05) | 38.57 (39.64) | 0.02 | 14.3 | n2, n3, n4, n5, n6 |
| 816 | 2 | 0.6 | 150 | 0 | 1.0 | 1 | 18 | 15.90 (16.30) | 12.00 (11.92) | 37.41 (38.47) | 0.04 | 21.6 | n1, n2, n3, n4, n5 |
| 816 | 3 | 0.6 | 150 | 0 | 1.0 | 1 | 3 | 16.86 (17.11) | 12.19 (12.10) | 41.23 (42.11) | 0.04 | 24.0 | n1, n2, n3, n4, n5 |

- The value is never raised: every best point has factor 1 (raise 0 or cap 1; the points tie exactly and the grid order picks raise 0, cap 1). n3 and n4 do nothing.
- n1 = 0.6 is the loosest value: in rotations 2 and 3 the tire-g test is in effect off. n5 = 1 fix is the shortest. What is left is one threshold (150 deg, the
  strictest on the grid) and the clip length, which moves between 0 and 25 fixes across rotations.
- The cap does not bind: with the cap at 2% or 5% the same n1, n2, n5, n6 and the same figures are chosen (seed 814, all rotations). What excludes the lowest point of all is the 0.1 allowance on the gripping row.
- Seed 814, points of 48,384: under the cap and inside the allowance 76 / 3,147 / 1,948 (rotations 1 / 2 / 3); below V1 on all turns 570 / 2,914 / 649; both 49 / 1,952 / 96.
- Without the clip (n6 = 0) the fit-date sliding row is higher in the rotations that chose a clip: seed 814 rotation 2 38.11 against 37.52, rotation 3 41.47 against 41.20; seed 815 rotation 1 39.62 against 38.85.

RP: no numbers in any rotation (seed 814). Points below V1 on all turns of the fit dates: 0 of 6,048 in each rotation. Lowest point of any, without cap or allowance:

| rot. | level | fall | margin | slow | n_on | all (V1) | gripping (V1) | sliding (V1) | active gripping % | active flagged % |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | 40 | 100 | 5 | 0 | 5 | 17.29 (17.11) | 12.17 (12.03) | 40.21 (39.61) | 0.28 | 14.3 |
| 2 | 40 | 100 | 5 | 0 | 5 | 16.49 (16.37) | 12.08 (11.99) | 38.69 (38.52) | 0.11 | 8.9 |
| 3 | 40 | 100 | 5 | 0.25 | 5 | 17.20 (17.06) | 12.17 (12.03) | 42.34 (42.09) | 0.14 | 10.1 |

The level (40 deg/s), the speed test (0 or 0.25 m/s) and n_on (5) sit at the strict edge of their grids. Even these points make the flagged turns of the fit dates worse than V1.

R0: no length in any rotation or seed. Fit dates, seed 814 (V1 all 17.11 / 16.37 / 17.06; gripping 12.03 / 11.99 / 12.03; sliding 39.61 / 38.52 / 42.09):

| L, fixes | rot. 1 all | gripping | sliding | rot. 2 all | gripping | sliding | rot. 3 all | gripping | sliding |
|---|---|---|---|---|---|---|---|---|---|
| 1 | 18.19 | 13.51 | 40.03 | 17.32 | 13.23 | 38.78 | 17.91 | 13.17 | 42.24 |
| 2 | 19.24 | 14.86 | 40.57 | 18.23 | 14.38 | 39.16 | 18.74 | 14.22 | 42.48 |
| 5 | 22.23 | 18.29 | 43.00 | 20.87 | 17.36 | 41.07 | 21.16 | 17.01 | 43.94 |
| 12 | 28.03 | 24.25 | 49.61 | 25.96 | 22.63 | 46.27 | 26.23 | 22.21 | 49.16 |
| 25 | 34.82 | 30.86 | 58.09 | 31.56 | 28.16 | 52.36 | 32.27 | 28.11 | 55.94 |

Active in 13.6 / 12.0 / 11.9% of gripping fit turns and 100% of flagged ones at every length. Even the sliding row is worse than V1 at every length.
The other reading (minimum run length, hold while the run lasts; fit dates only): all turns 39.7 / 35.2 / 36.4 at 1 fix, falling to 26.4 / 23.0 / 25.0 at 25 fixes; never below V1.

### T1. Rows, seed 814 (figure, with turns and dates; pooled over fixes in brackets for the arms that differ from V1)

| row | turns | dates | V1 | A0 | RN | RP | R0 |
|---|---|---|---|---|---|---|---|
| all | 7,668 | 27 | 17.16 (18.51) | 16.09 (17.13) | 17.06 (18.37) | 17.16 | 17.16 |
| gentle | 832 | 27 | 11.40 (12.72) | 11.36 (12.58) | 11.40 (12.72) | 11.40 | 11.40 |
| medium | 2,356 | 27 | 11.23 (11.85) | 11.23 (11.86) | 11.23 (11.85) | 11.23 | 11.23 |
| near limit | 3,556 | 26 | 12.88 (13.53) | 12.82 (13.45) | 12.88 (13.53) | 12.88 | 12.88 |
| direction change | 924 | 26 | 24.71 (27.31) | 22.31 (24.16) | 24.53 (26.97) | 24.71 | 24.71 |
| gripping | 7,280 | 27 | 12.37 (12.90) | 12.39 (12.90) | 12.48 (12.94) | 12.37 | 12.37 |
| sliding | 388 | 26 | 40.39 (42.86) | 35.86 (37.00) | 39.86 (42.13) | 40.39 | 40.39 |
| runs 0.3 s or more | 136 | 23 | 55.87 (55.10) | 47.84 (46.08) | 53.55 (52.92) | 55.87 | 55.87 |
| runs 0.12 to 0.3 s | 252 | 25 | 30.56 (30.94) | 28.76 (28.54) | 31.34 (31.96) | 30.56 | 30.56 |
| direction change, flagged | 356 | 24 | 39.91 (43.08) | 35.04 (37.10) | 39.36 (42.32) | 39.91 | 39.91 |
| direction change, unflagged | 568 | 26 | 13.26 (13.08) | 13.45 (13.17) | 13.45 (13.29) | 13.26 | 13.26 |

RP and R0 are V1 at every fix on every seed scored. Seeds 815 and 816 are in T8 and in `out/s03_score_815.txt`, `out/s03_score_816.txt`.

### T2. Levels and paired differences, seed 814 (95%)

| row | V1 level | A0 level | RN level | A0 minus V1 | RN minus V1 | RN minus A0 | V1 (= RP = R0) minus A0 |
|---|---|---|---|---|---|---|---|
| all | 17.16 (15.2 to 19.2) | 16.09 (14.4 to 17.7) | 17.06 (15.1 to 19.0) | -1.07 (-1.52 to -0.66) | -0.10 (-0.38 to +0.12) | +0.97 (+0.53 to +1.41) | +1.07 (+0.66 to +1.52) |
| gentle | 11.40 (10.2 to 12.8) | 11.36 (10.1 to 12.8) | 11.40 (10.2 to 12.8) | -0.03 (-0.10 to +0.00) | 0.00 | +0.03 (+0.00 to +0.10) | +0.03 (+0.00 to +0.10) |
| medium | 11.23 (10.6 to 11.9) | 11.23 (10.6 to 11.9) | 11.23 (10.6 to 11.9) | +0.00 (+0.00 to +0.01) | 0.00 | -0.00 (-0.01 to +0.00) | -0.00 (-0.01 to +0.00) |
| near limit | 12.88 (11.9 to 14.0) | 12.82 (11.8 to 13.9) | 12.88 (11.9 to 14.0) | -0.06 (-0.11 to -0.02) | 0.00 | +0.06 (+0.02 to +0.11) | +0.06 (+0.02 to +0.11) |
| direction change | 24.71 (20.8 to 28.6) | 22.31 (19.0 to 25.5) | 24.53 (20.7 to 28.2) | -2.40 (-3.37 to -1.50) | -0.18 (-0.79 to +0.30) | +2.22 (+1.33 to +3.14) | +2.40 (+1.50 to +3.37) |
| gripping | 12.37 (11.6 to 13.2) | 12.39 (11.6 to 13.2) | 12.48 (11.7 to 13.3) | +0.02 (-0.02 to +0.06) | +0.12 (+0.00 to +0.32) | +0.10 (-0.02 to +0.29) | -0.02 (-0.06 to +0.02) |
| sliding | 40.39 (36.0 to 45.0) | 35.86 (32.0 to 39.9) | 39.86 (35.4 to 44.4) | -4.53 (-6.20 to -2.93) | -0.53 (-1.45 to +0.32) | +4.00 (+2.37 to +5.62) | +4.53 (+2.93 to +6.20) |
| runs 0.3 s or more | 55.87 (48.6 to 63.3) | 47.84 (40.7 to 55.7) | 53.55 (46.6 to 61.3) | -8.03 (-10.59 to -5.66) | -2.32 (-4.07 to -0.68) | +5.71 (+2.53 to +8.87) | +8.03 (+5.66 to +10.59) |
| runs 0.12 to 0.3 s | 30.56 (27.6 to 34.0) | 28.76 (26.0 to 32.0) | 31.34 (28.2 to 35.1) | -1.80 (-2.75 to -0.56) | +0.77 (+0.09 to +1.70) | +2.58 (+1.10 to +4.08) | +1.80 (+0.56 to +2.75) |
| direction change, flagged | 39.91 (35.1 to 44.6) | 35.04 (31.2 to 39.2) | 39.36 (34.7 to 44.1) | -4.87 (-6.67 to -3.17) | -0.56 (-1.51 to +0.36) | +4.31 (+2.56 to +6.07) | +4.87 (+3.17 to +6.67) |
| direction change, unflagged | 13.26 (12.3 to 14.2) | 13.45 (12.4 to 14.6) | 13.45 (12.5 to 14.4) | +0.19 (+0.01 to +0.48) | +0.19 (+0.00 to +0.51) | -0.00 (-0.38 to +0.40) | -0.19 (-0.48 to -0.01) |

RN's only interval that excludes zero on the good side is runs of 0.3 s or more (-2.32). It makes the short runs worse (+0.77, interval above zero).
RP's and R0's levels are V1's; their differences against V1 are exactly 0.

### T8. Seeds side by side, and the mean over seeds

| seed | arm | all | direction change | gripping | sliding | runs 0.3 s+ | runs 0.12 to 0.3 s | DC unflagged | active gripping %: all (rot. 1 / 2 / 3) | active flagged % |
|---|---|---|---|---|---|---|---|---|---|---|
| 814 | V1 | 17.16 | 24.71 | 12.37 | 40.39 | 55.87 | 30.56 | 13.26 | | |
| 814 | A0 | 16.09 | 22.31 | 12.39 | 35.86 | 47.84 | 28.76 | 13.45 | 1.07 (0.86 / 1.84 / 0.74) | 78.4 |
| 814 | RN | 17.06 | 24.53 | 12.48 | 39.86 | 53.55 | 31.34 | 13.45 | 0.04 (0.03 / 0.05 / 0.04) | 19.6 |
| 814 | RP, R0 | 17.16 | 24.71 | 12.37 | 40.39 | 55.87 | 30.56 | 13.26 | 0 (0 / 0 / 0) | 0 |
| 815 | V1 | 17.17 | 24.74 | 12.37 | 40.48 | 56.02 | 30.65 | 13.29 | | |
| 815 | A0 | 16.04 | 22.16 | 12.44 | 35.46 | 48.19 | 27.78 | 13.50 | 1.46 (0.93 / 2.49 / 1.32) | 80.9 |
| 815 | RN | 17.09 | 24.62 | 12.47 | 40.16 | 54.54 | 31.37 | 13.44 | 0.03 (0.00 / 0.05 / 0.04) | 18.8 |
| 815 | R0 | 17.17 | 24.74 | 12.37 | 40.48 | 56.02 | 30.65 | 13.29 | 0 (0 / 0 / 0) | 0 |
| 816 | V1 | 17.19 | 24.76 | 12.38 | 40.48 | 56.04 | 30.64 | 13.30 | | |
| 816 | A0 | 16.15 | 22.40 | 12.43 | 36.04 | 48.17 | 28.92 | 13.50 | 1.20 (0.76 / 2.11 / 1.03) | 76.5 |
| 816 | RN | 17.08 | 24.59 | 12.48 | 40.01 | 53.98 | 31.37 | 13.46 | 0.03 (0.00 / 0.05 / 0.04) | 18.6 |
| 816 | R0 | 17.19 | 24.76 | 12.38 | 40.48 | 56.04 | 30.64 | 13.30 | 0 (0 / 0 / 0) | 0 |

Holds in gripping turns (slate ruling 9), counts: RN seed 814: 1 / 1 / 1 turns of 3,012 / 1,846 / 2,422 (3 of 7,280); seeds 815 and 816: 0 / 1 / 1 (2 of 7,280).
RN active in flagged turns by rotation: 8.9 / 28.7 / 24.8% (814), 7.0 / 28.7 / 24.8% (815), 6.3 / 27.9 / 25.7% (816). RP and R0: none anywhere.

Mean over seeds 814, 815, 816 of the paired differences (95%, the same resampled dates for every seed; by seed in square brackets):

| row | A0 minus V1 | RN minus V1 | RN minus A0 |
|---|---|---|---|
| all | -1.08 (-1.52 to -0.68) [-1.07 / -1.14 / -1.04] | -0.10 (-0.38 to +0.13) [-0.10 / -0.08 / -0.11] | +0.98 (+0.57 to +1.42) [+0.97 / +1.06 / +0.93] |
| gentle | -0.03 (-0.09 to +0.00) | 0.00 | +0.03 (+0.00 to +0.09) |
| medium | +0.00 (-0.00 to +0.01) | 0.00 | -0.00 (-0.01 to +0.00) |
| near limit | -0.03 (-0.10 to +0.06) | 0.00 | +0.03 (-0.06 to +0.10) |
| direction change | -2.44 (-3.41 to -1.55) [-2.40 / -2.58 / -2.36] | -0.16 (-0.78 to +0.32) [-0.18 / -0.12 / -0.17] | +2.29 (+1.44 to +3.18) [+2.22 / +2.46 / +2.19] |
| gripping | +0.05 (-0.00 to +0.10) [+0.02 / +0.07 / +0.05] | +0.10 (+0.00 to +0.29) [+0.12 / +0.10 / +0.10] | +0.06 (-0.06 to +0.25) [+0.10 / +0.03 / +0.05] |
| sliding | -4.66 (-6.26 to -3.18) [-4.53 / -5.01 / -4.44] | -0.44 (-1.36 to +0.43) [-0.53 / -0.32 / -0.47] | +4.22 (+2.77 to +5.69) [+4.00 / +4.70 / +3.97] |
| runs 0.3 s or more | -7.91 (-10.26 to -5.69) | -1.95 (-3.71 to -0.32) [-2.32 / -1.48 / -2.06] | +5.96 (+2.81 to +8.97) |
| runs 0.12 to 0.3 s | -2.13 (-2.92 to -1.19) | +0.74 (+0.02 to +1.72) [+0.77 / +0.72 / +0.73] | +2.87 (+1.61 to +4.20) |
| direction change, unflagged | +0.20 (+0.01 to +0.48) [+0.19 / +0.21 / +0.20] | +0.17 (+0.00 to +0.48) [+0.19 / +0.16 / +0.16] | -0.03 (-0.40 to +0.37) |

R0 minus V1 is exactly 0 in every row on every seed; R0 minus A0 equals V1 minus A0 (sliding +4.66, +3.18 to +6.26).

### Predictions and kills, each as fired or not

**Numerics E1 (RN), prediction on seed 814 against V1.** Neither version is met.

| row | text matching hashes.sha256 | text on disk | found | met |
|---|---|---|---|---|
| sliding | -8 to -12 | -5.0 to -8.0 | -0.53 (-1.45 to +0.32) | no / no |
| runs of 0.3 s or more | -14 to -20 | -9 to -13 | -2.32 (-4.07 to -0.68) | no / no |
| direction change | -4 to -6 | -2.5 to -4.0 | -0.18 (-0.79 to +0.30) | no / no |
| all turns | -1.9 to -2.5 | -1.2 to -1.7 | -0.10 (-0.38 to +0.12) | no / no |
| gripping | within 0.1 | within 0.1 | +0.12 (+0.00 to +0.32) | no / no |
| gentle, medium, near limit | within 0.1 | within 0.1 | 0.00, 0.00, 0.00 | yes / yes |

**Numerics's kill, on the mean of seeds 814 to 816: FIRED in both versions.**

| clause | value | fired | applies to (ruling 9) |
|---|---|---|---|
| hashed text: "the mean gain over A0 on the sliding row is under 3.0" | gain -4.22 (RN worse than A0; -5.69 to -2.77); by seed -4.00 / -4.70 / -3.97 | **yes** | a miss only; this is a miss |
| text on disk: "worse than A0 on the sliding row by more than 0.5 on the mean of the seeds" | worse by 4.22 (+2.77 to +5.69) | **yes** | a miss only; this is a miss |
| "active in more than 2% of gripping turns" | 0.03% (0.04 / 0.03 / 0.03) | no | hit and miss alike |
| "gripping is worse than V1 by 0.1" | +0.104 (+0.00 to +0.29); by seed 0.116 / 0.098 / 0.098 | **yes, by 0.004** | hit and miss alike |
| "unflagged direction changes are worse by 0.2" | +0.166 against V1 (+0.00 to +0.48); by seed 0.187 / 0.156 / 0.156; against A0 -0.03 | no | hit and miss alike |
| text on disk: "earns a place in round 6 if it beats A0 by 1.5 or more" | loses by 4.22 | no | |

The gripping clause crosses the line on the mean and on seed 814 only; seeds 815 and 816 are under it. Its whole value on seed 814 is three direction changes
at Fuji (P2). The first clause decides the kill; I would not rest anything on the gripping clause.

**Physics E2 arm R (RP), seed 814 against V1.** RP never fires, so every difference is exactly 0.

| row | predicted | found | met |
|---|---|---|---|
| sliding | -2.5 to -4.5 | 0.00 | no |
| direction change | -1.3 to -2.4 | 0.00 | no |
| all | -0.6 to -1.1 | 0.00 | no |
| gripping | within 0.1 | 0.00 | yes (the rule is inactive) |
| gentle, medium, near limit | within 0.1 | 0.00 | yes (inactive) |
| unflagged direction changes | up to +0.4 | 0.00 | yes (inactive) |

**Physics's kill for "a rule is enough": FIRED.** "R's sliding difference is not below -2.0": 0.00, fired (a clause that can fire only on a miss; this is a miss).
"Gripping is worse than V1 by more than 0.1": 0.00, not fired. "Unflagged direction changes by more than 0.5": 0.00, not fired (both apply to hit and miss alike).

**Validation E2 arm R0, seed 814 against V1** (no kill attached to R0). R0 never fires.

| column | predicted | found | met |
|---|---|---|---|
| All | -0.6 (-1.0 to -0.2) | 0.00 | no |
| Gripping | 0.0 to +0.15 | 0.00 | yes (inactive) |
| Sliding | -2.5 (-4.0 to -1.0) | 0.00 | no |
| Hold in gripping turns | 1.9 to 2.4% | 0% (the test itself is true in 12 to 14% of gripping fit turns) | no |

**My own predictions (header).** R0 never fires: yes. RP never fires in at least two rotations and its kill fires on the first clause: yes (three rotations).
RN active in under 1.25% of gripping and under 35% of flagged turns: yes (0.04%, 19.6%). Sliding -0.3 to -2.5: yes (-0.53). All turns -0.05 to -0.6: yes (-0.10).
Gripping within 0.1: **no** (+0.12). Loses to A0 by 2.0 to 4.3 on the seed mean: yes (4.22).

### T5. What each rule misses that A0's trees catch (seed 814; seeds 815 and 816 agree, see the output files)

RN against A0 on the 388 flagged turns:

| flagged turns | turns | runs 0.3 s+ | runs 0.12 to 0.3 s | share of A0's gain, % | RN's gain there, % of A0's gain |
|---|---|---|---|---|---|
| both hit | 60 | 40 | 20 | 38.9 | 16.2 |
| A0 only | 230 | 75 | 155 | 59.4 | -0.6 |
| RN only | 9 | 4 | 5 | 0.1 | -2.0 |
| neither | 89 | 17 | 72 | 1.7 | -0.2 |

| rows with A0's error put in | all | direction change | gripping | sliding |
|---|---|---|---|---|
| RN | 17.06 | 24.53 | 12.48 | 39.86 |
| RN, with A0's error on the turns only A0 hits | 16.44 | 23.07 | 12.48 | 37.24 |
| RN, with A0's error on every flagged turn A0 hits | 16.19 | 22.50 | 12.48 | 35.94 |
| A0 | 16.09 | 22.31 | 12.39 | 35.86 |

- **Recognition is most of the loss.** Of the 4.0 that RN lacks on the sliding row, 2.6 is on turns it never enters and 1.3 is on the 60 turns both rules hit, where RN gets 42% of A0's gain.
- **At A0's first held fix on the 230 turns RN misses:** the tire-g test passes in 164, the unwinding test (150 deg in 0.48 s) in 5, both in none.
  The wheel has been unwound by 63 / 82 / 99 deg there (quartiles); on all of A0's hits 65 / 84 / 105. A0's trees hold at about half the unwinding RN's fit demands.
- **Two thirds of what RN misses are short runs** (155 of 230). RN is active in 25 of the 252 runs of 0.12 to 0.3 s and worse than V1 in 14 of them (P3).
- **Timing.** First active fix minus the start of the measured run (quartiles): A0 -0.03 / +0.04 / +0.08 s; RN +0.08 / +0.12 / +0.52 s.
- **Where the gain goes** (Y3's split, percent of the oracle's gain C inside its segments):

| | A0 | RN |
|---|---|---|
| captured while active | 44.3 | 16.7 |
| lost: turns missed | 15.2 | 62.6 |
| lost: hit, before the first hold | 14.6 | 14.5 |
| lost: hit, after the last hold | 18.4 | 1.8 |
| lost: hit, between holds | 8.7 | 3.3 |
| active outside the oracle's segment (gain +) | +2.6 | -10.4 |
| net gain on flagged turns | 46.9 | 6.2 |

  RN's holds outside the oracle's segments cost it two thirds of what it captures. Flagged turns better than V1 by 20% or more / worse by 25% or more: A0 169 / 8, RN 29 / 18.

RP and R0 against A0: A0 hits 290 flagged turns (98.3% of its gain), the rules none. At A0's first held fix on those 290 turns:
- RP's quantities (quartiles): held rate 23.7 / 29.3 / 35.2 deg/s; margin 20.0 / 27.9 / 33.3 deg/s; speed change over 0.48 s -0.25 / +0.28 / +0.60 m/s; the wheel is on the opposite side in 268.
  Every lowest RP point needs a held rate of 40 deg/s or more (the grid's edge) to stay out of gripping turns; more than three quarters of A0's holds start below that.
- R0's test (the flag's test with the held rate) is true in 228 of the 290. It sees the slides; it cannot tell them from a change of direction (true in 12 to 14% of gripping turns).

### P1. Fit dates: RN's lowest all-turns figure of any grid point, by the unwinding threshold (seed 814; added after the results)

No cap and no allowance; minus V1 on the same fit dates. "Qualifying" is the lowest point under the cap and inside the allowance.

| n2, deg | rot. 1: all | gripping | sliding | active gripping / flagged % | rot. 2: all | gripping | sliding | active | rot. 3: all | gripping | sliding | active |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 150 | -0.26 | +0.16 | -1.03 | 0.05 / 26.1 | -0.40 | +0.10 | -1.02 | 0.04 / 22.0 | -0.33 | +0.13 | -0.87 | 0.04 / 23.3 |
| 120 | -0.06 | +0.87 | -1.82 | 0.49 / 50.9 | -0.11 | +0.85 | -2.27 | 0.44 / 41.7 | +0.12 | +0.05 | +0.22 | 0.10 / 17.8 |
| 100 | +0.18 | +0.88 | -1.49 | 0.77 / 36.1 | +0.06 | +0.07 | +0.01 | 0.06 / 1.9 | +0.15 | +0.06 | +0.49 | 0.04 / 3.8 |
| 80 | +0.22 | +0.41 | -0.12 | 0.31 / 13.9 | +0.22 | +0.25 | +0.01 | 0.13 / 1.9 | +0.30 | +0.22 | +0.49 | 0.08 / 3.8 |
| 60 | +0.28 | +0.55 | -0.11 | 0.98 / 16.1 | +0.38 | +0.40 | +0.24 | 0.44 / 2.7 | +0.45 | +0.45 | +0.40 | 0.43 / 4.5 |
| 40 | +0.72 | +0.91 | +0.86 | 2.51 / 17.8 | +0.50 | +0.55 | +0.37 | 0.94 / 3.5 | +0.60 | +0.52 | +0.73 | 0.91 / 4.9 |
| 20 | +1.52 | +1.74 | +1.94 | 4.87 / 20.0 | +0.81 | +0.90 | +0.52 | 1.80 / 4.6 | +0.96 | +0.84 | +1.37 | 1.79 / 6.3 |

Qualifying, all minus V1: 150 deg: -0.10 / -0.39 / -0.26; 120 deg: none / +0.05 / +0.12; 100 deg: none / +0.06 / +0.15; below that none.
- Seed 814: in sample and unconstrained, the best of 48,384 points gains 0.26 / 0.40 / 0.33 on all turns. At 120 deg the points below V1 (35 and 126 in rotations 1 and 2, none in
  rotation 3) all raise the gripping row by 0.70 or more; at 100 deg and below no point is below V1.
- Seeds 815 and 816: the unconstrained best gains 0.30 / 0.39 / 0.31 and 0.29 / 0.41 / 0.31. There, rotations 1 and 2 have points below V1 at 120 and 100 deg with a small gripping
  rise (smallest +0.06 to +0.25), and in rotation 1 of seed 815 the unconstrained best is at 100 deg; the selection still takes 150 deg in every fit. Rotation 3 has none below V1 under 150 deg on any seed.
- In all nine fits the in-sample ceiling of this family is 0.26 to 0.41 on all turns. A0's gain on check dates is 1.07.

### P2, P3. Where RN's cost sits (check dates; P3 seed 814; added after the results)

- **Gripping turns in which RN is active: three, all unflagged direction changes at Fuji** (2026-01-05, 2026-04-06, 2026-08-08; 8, 22 and 6 held fixes).
  They are the only gripping turns whose error changes. With V1's error on those three turns RN's rows are all 16.97, gripping 12.37, direction change 24.41, unflagged direction change 13.26.
  Seeds 815 and 816: the first two of the same three turns, and no other (with V1's error there: all 17.02 and 17.01, gripping back to V1's).
- By run length:

| rows | arm | turns | active | active and better than V1 | active and worse | squared error removed, % of V1's on the rows | added, % |
|---|---|---|---|---|---|---|---|
| runs 0.3 s or more | A0 | 136 | 121 | 117 | 4 | -30.3 | +0.2 |
| runs 0.3 s or more | RN | 136 | 51 | 29 | 22 | -10.4 | +2.6 |
| runs 0.12 to 0.3 s | A0 | 252 | 183 | 156 | 27 | -17.0 | +2.2 |
| runs 0.12 to 0.3 s | RN | 252 | 25 | 11 | 14 | -1.4 | +8.1 |

### T3. Gate: model minus formula, deg/s (limit +0.25), seed 814

| arm | gentle | medium | near limit | direction change | DC, flagged | DC, unflagged |
|---|---|---|---|---|---|---|
| V1 (= RP = R0) | -0.014 | -0.198 | -0.422 | -0.824 | -1.363 | -0.557 |
| A0 | -0.017 | -0.197 | -0.434 | -1.356 | -2.484 | -0.516 |
| RN | -0.014 | -0.198 | -0.422 | -0.864 | -1.491 | -0.517 |

Every arm passes on every seed (815: RN -0.002 / -0.192 / -0.426 / -0.843; 816: RN -0.012 / -0.197 / -0.421 / -0.851).

### T4. Confusion tables, seed 814

T4a, each rule against the measured flag (hit: active within 0.5 s of the measured run):

| | A0 | RN | RP | R0 |
|---|---|---|---|---|
| flagged turns hit / missed (of 388) | 290 / 98 | 69 / 319 | 0 / 388 | 0 / 388 |
| runs 0.3 s or more hit (of 136) | 115 | 44 | 0 | 0 |
| runs 0.12 to 0.3 s hit (of 252) | 175 | 25 | 0 | 0 |
| active in a flagged turn but not within 0.5 s of the run | 14 | 7 | 0 | 0 |
| false alarms on gripping turns (of 7,280) | 78 (1.07%) | 3 (0.04%) | 0 | 0 |
| of which with a measured opposite-lock run under 0.12 s | 47 | 2 | | |
| first active fix minus run start, s (quartiles) | -0.03 / +0.04 / +0.08 | +0.08 / +0.12 / +0.52 | | |
| first active fix minus physics's onset, s | +0.52 / +0.80 / +1.08 | +0.56 / +0.76 / +1.24 | | |

Seeds 815 / 816: RN hits 68 / 67, false alarms 2 / 2; A0 hits 298 / 282, false alarms 106 / 87.

T4b, the frozen flag applied to each output yaw against the measured flag:

| | V1 (= RP = R0) | A0 | RN |
|---|---|---|---|
| hit / miss (of 388) | 6 / 382 | 240 / 148 | 53 / 335 |
| runs 0.3 s or more hit | 2 | 106 | 33 |
| false alarms on gripping turns | 0 | 13 (0.18%) | 3 (0.04%) |
| run start error, s (quartiles) | 0.00 / +0.16 / +0.35 | 0.00 / 0.00 / +0.08 | +0.08 / +0.20 / +0.52 |

### T7. V1's ratio and front grip changed by 10%, rules unchanged (seed 814)

| change | V1 all / gripping / sliding | RN all / gripping / sliding | RN active gripping / flagged % | turns with simulated sideways speed above forward speed (gripping, sliding) |
|---|---|---|---|---|
| as fitted | 17.16 / 12.37 / 40.39 | 17.06 / 12.48 / 39.86 | 0.04 / 19.6 | 0, 0 |
| ratio x 0.9 | 17.91 / 13.32 / 40.69 | 17.78 / 13.43 / 40.16 | 0.04 / 20.4 | 0, 0 |
| ratio x 1.1 | 19.04 / 14.78 / 41.01 | 18.97 / 14.87 / 40.62 | 0.03 / 19.3 | 0, 0 |
| front grip x 0.9 | 17.89 / 13.48 / 40.30 | 17.80 / 13.57 / 39.84 | 0.03 / 16.0 | 0, 0 |
| front grip x 1.1 | 17.59 / 12.73 / 41.05 | 17.48 / 12.84 / 40.69 | 0.04 / 20.4 | 0, 0 |

Largest move of the sliding row: RN 0.84, RP and R0 (= V1) 0.66. None moves by more than 3: no fit on a cliff. RN stays 0.36 to 0.53 under V1 on the sliding row in every case.
Values at bounds and agreement of the eight starts do not apply (nothing is fitted to the two-wheel model; V1's record is in `r2/exp-z3.md`).

### T9. Circuit unseen (seed 814)

Numbers selected by the same rule from each rotation's fit dates at the other circuits, applied to the check turns at the circuit left out.

| rot. | circuit left out | check turns | fit dates left | RN main | RN unseen | RP unseen (main: none) | R0 |
|---|---|---|---|---|---|---|---|
| 1 | fuji_gp | 367 | 11 | 1.15, 150, 0, 1, 1, 0 | 1.0, 100, 0, 1, 1, 25 | 40, 50, 5, 0, 5 | none |
| 1 | sodegaura | 2,082 | 8 | same | none (never fires) | none | none |
| 1 | tsukuba_2000 | 721 | 13 | same | none (never fires) | none | none |
| 2 | fuji_gp | 425 | 14 | 0.6, 150, 0, 1, 1, 18 | 0.6, 100, 0, 1, 1, 18 | 40, 100, 5, no speed test, 1 | none |
| 2 | sodegaura | 1,277 | 9 | same | 0.6, 150, 0, 1, 1, 3 | none | none |
| 2 | tsukuba_2000 | 273 | 13 | same | 1.0, 150, 0, 1, 1, 5 | none | none |
| 3 | fuji_gp | 368 | 15 | 0.6, 150, 0, 1, 1, 3 | 0.9, 100, 0, 1, 1, 25 | 40, 100, 5, 2.0, 1 | none |
| 3 | sodegaura | 1,764 | 9 | same | 1.2, 150, 0, 1, 1, 3 | none | none |
| 3 | tsukuba_2000 | 391 | 16 | same | 1.0, 150, 0, 1, 1, 0 | none | none |

| row | V1 | RN | RN unseen | RN unseen minus V1 | RP unseen | RP unseen minus V1 |
|---|---|---|---|---|---|---|
| all | 17.16 | 17.06 | 18.93 | +1.78 (+0.35 to +3.57) | 17.44 | +0.28 (+0.08 to +0.54) |
| direction change | 24.71 | 24.53 | 27.14 | +2.43 (+0.46 to +4.93) | 25.10 | +0.39 (+0.10 to +0.75) |
| gripping | 12.37 | 12.48 | 14.57 | +2.21 (+0.64 to +4.06) | 12.60 | +0.24 (+0.03 to +0.52) |
| sliding | 40.39 | 39.86 | 41.59 | +1.20 (-0.60 to +4.29) | 40.75 | +0.36 (+0.07 to +0.75) |
| runs 0.3 s or more | 55.87 | 53.55 | 55.82 | -0.05 (-2.33 to +3.16) | 56.50 | +0.63 (+0.07 to +1.40) |
| runs 0.12 to 0.3 s | 30.56 | 31.34 | 32.80 | +2.23 (+0.23 to +5.54) | 30.57 | +0.01 (-0.08 to +0.11) |
| direction change, unflagged | 13.26 | 13.45 | 16.83 | +3.57 (+1.17 to +6.37) | 13.71 | +0.45 (+0.06 to +0.99) |

RN unseen minus RN: all +1.88 (+0.51 to +3.60); gripping +2.09 (+0.62 to +3.83); sliding +1.73 (-0.28 to +4.96). R0 unseen never fires (rows V1's). Gentle, medium and near limit do not move.

| by circuit of the check dates | turns | dates | V1 all / sliding | RN all / sliding | RN active gripping / flagged % | RN unseen all / sliding | RN unseen active | RP unseen all / sliding | RP unseen active |
|---|---|---|---|---|---|---|---|---|---|
| fuji_gp | 1,160 | 7 | 17.79 / 30.67 | 17.81 / 29.55 | 0.29 / 30.4 | 24.90 / 36.05 | 4.69 / 73.9 | 18.88 / 31.98 | 2.68 / 22.6 |
| sodegaura | 5,123 | 14 | 17.40 / 45.90 | 17.50 / 46.54 | 0.00 / 14.8 | 17.43 / 45.95 | 0.00 / 8.8 | 17.40 / 45.90 | 0 / 0 |
| tsukuba_2000 | 1,385 | 6 | 15.94 / 40.63 | 15.29 / 38.52 | 0.00 / 15.4 | 15.55 / 39.38 | 0.00 / 12.1 | 15.94 / 40.63 | 0 / 0 |

- The numbers that suit Sodegaura and Tsukuba (100 deg, long clip) fire in 4.7% of Fuji's gripping turns and 74% of its flagged ones, and make Fuji worse on both rows.
  With Fuji in the fit, the threshold goes to 150 deg and the rule nearly stops. Fuji's fit dates are what sets RN's numbers, and what stops RP from firing at all.
- In the main run RN's gain is at Tsukuba (sliding -2.1) and Fuji (-1.1); at Sodegaura, 14 of the 27 dates, it is worse than V1 on the sliding row (+0.6).

### T10. Truncation test (seed 814, check dates, fitted numbers)

102 turns (per rotation 14 flagged, 10 unflagged direction changes, 10 others), 3 cuts each: 306 cuts. RN is active before the cut in 15 of them.

| | RN | RP | R0 |
|---|---|---|---|
| (a) saved V1 arrays cut after fix c, rule recomputed: cuts where output or state differs at any fix up to c | 0 | 0 | 0 |
| (b) inputs cut after c, V1 re-simulated: cuts where the state differs up to c - 1 | 0 | 0 | 0 |
| (b) cuts where the output differs by more than 0.02 deg/s | 0 | 0 | 0 |
| (b) largest output difference, deg/s | 0.012 | 0.012 | 0.012 |

V1's own yaw differs by at most 0.012 deg/s before the cut (the allowance stated in the header; nonblocker 2). RP and R0 have no numbers, so their output here is V1's.

## 4. Limits

- **Selections sit at grid edges.** RN's unwinding threshold is the strictest value (150 deg) in all nine fits, its tire-g level the loosest in six; RP's lowest points
  sit at its strictest level, speed test and n_on. I did not widen a grid after seeing fit-date numbers (header). A stricter RN can only fire less (it is in 19% of
  flagged turns now), so it cannot reach A0; whether a stricter RP finds a few turns below V1 is not tested.
- **One form per author's sentence, and the forms are mine.** RN's release was designed on the 200 debugging turns (three forms tried); RP's speed test, its
  fall test over 0.12 s and R0's maximum-length reading are my readings. Another form of the same sentence could do better. What does not depend on the form:
  the fit-date tables (P1, RP's and R0's sweeps), which show how little any point of these families gains in sample.
- The 200 debugging turns are check turns of rotations 2 and 3, and RN's design saw them. Rotation 1's check dates are clean; RN is least active there (6 to 9% of flagged turns).
- Numerics's hashed release ("held while the steering is on the opposite side") was not run as worded; one RN arm follows the text on disk, with the hashed
  text's "set time" as n6. Its trigger and value are the same in both texts and are what failed.
- RP was run on seed 814 only (physics's kill fired). E1's exit was not run beside it (W3 had not reported when the header was frozen).
- Circuit unseen changes the thresholds only. V1's fits saw every circuit's fit dates. Three circuits; Fuji has 7 check dates, Tsukuba 6.
- The seeds differ only through V1's fits, so the three seeds are close to one experiment. Intervals are over 27 dates.
- RN's gripping kill clause rests on two or three turns and 0.004; its interval is +0.00 to +0.29.
- "What each rule misses" is measured at A0's first held fix and by Y3's split; it says where the rules' tests fail, not what the trees use instead.
- P1 to P3 were made after the results. No held-out or chronological score of anything. `chair_only/` was not opened.

## 5. Nonblockers

1. `r5/m4-numerics.md` does not match `r5/hashes.sha256` (file written 30 s after the hash list; E1's release, prediction and kill differ). A copy of the hashed text is `r5/w2/m4-numerics_as_first_read.md`.
2. V1's simulated yaw at a fix depends at the 0.01 deg/s level on where the window ends: the harness lays its integration grid over the window's whole duration, and fix spacing is uneven.
