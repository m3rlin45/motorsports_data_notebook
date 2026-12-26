# W1: the learner without the place, and where in the slide its gain sits (round 5, experimenter m4-y7)

Header `r5/w1/header_frozen.md`, sha256 d329f6d7...bce89c, hashed 2026-12-26 07:58 UTC before any new check-date score; it
checks unchanged. Evidence only: no candidate arm. Figures are % of turn rate on the check dates of the three rotations
(7,668 turns, 27 dates), 95% intervals from a bootstrap over dates (2,000).

## Summary

1. **Without the place, the learner on today's inputs is worse than V1 on gripping turns,** the rows that count (2): circuit never
   seen (U0) +3.4 [+1.3, +5.8], corner never seen (K0) +4.0 [+1.9, +6.5]. All turns with flagged turns at V1's error: 19.8
   [17.5, 22.0] and 20.2 [17.9, 22.5] against V1's 17.2 [15.2, 19.3]. As measured: 17.9 [15.6, 20.3] and 18.2 [16.0, 20.8].
2. **Ruling 6: not all three conditions hold, so W1 reads on gripping rows only.** Truncation: not met as frozen, under reading A
   (399 of 402 cuts) and under B (1 of 402), each time only through V1's own outputs (3.5). Placebo: met (-0.11 [-0.19, -0.02]).
   Numerics's kill: met, it does not fire.
3. **Ruling 7:** with flagged turns at V1's error no arm shows 14, 12 or 10. With flagged rows counted, only P0 (circuit seen)
   would show 14 (12.2 [11.3, 13.1]; 12 and 10 not shown); U0, K0 and PU show nothing either way.
4. **Numerics.** (1) holds on the point values: T0 removes 46.5% [27.5, 59.4] of V1's squared error between onset and the unwinding
   fix and 85.8% [83.4, 88.2] from there to the end of the lock. The first interval reaches above 50; with the other unwinding
   reference it is 50.6%. **Kill: does not fire.** (2) misses: gripping +3.4. (3) gripping holds: -1.9 [-2.5, -1.2].
5. **Validation.** All eight predicted differences are outside their ranges as measured, on the worse side. **Kill:** gripping clause
   does not fire (K0 +4.0 against the mark -1.5); sliding clause not judged (as measured -9.8 [-14.9, -4.2], weaker than -12).

| Paired against V1 | Gripping (counts) | All, flagged turns at V1's error (level) | All, as measured (not counted) | Sliding, as measured (not counted) |
|---|---|---|---|---|
| T0, Y7 (place seen; void stands) | -3.08 [-3.77, -2.41] | 15.3 [13.3, 17.4] | -6.34 [-7.95, -4.80] | -19.5 [-22.2, -16.5] |
| P0, no bank, grade, time, period | -1.88 [-2.54, -1.21] | 16.0 [14.1, 18.0] | -4.91 [-6.41, -3.47] | -16.6 [-19.3, -13.6] |
| U0, circuit never seen | +3.39 [+1.25, +5.83] | 19.8 [17.5, 22.0] | +0.76 [-1.62, +3.42] | -9.0 [-13.1, -4.2] |
| K0, corner never seen | +4.03 [+1.89, +6.51] | 20.2 [17.9, 22.5] | +1.09 [-1.47, +4.02] | -9.8 [-14.9, -4.2] |
| PU, P0 with the circuit never seen | +2.17 [+0.30, +4.32] | 18.8 [16.6, 21.0] | -0.50 [-2.65, +1.86] | -10.0 [-13.8, -5.9] |

**What the committee should conclude.** On gripping turns the place buys 7.1 [5.2, 9.3] (K0 minus T0), and it is the corner itself:
the rest of the circuit does not replace it (U0 minus K0: -0.6 [-1.3, 0.0]). Y7's 13.4 [12.2, 14.5] with the circuit unseen had
pedals, gear and rpm (its rpm reference is not repaired, section 1); on today's inputs this learner does not show 14 within reach
without the place. Bank, grade, time and period carry little of the place. In a slide the gain sits after the driver starts to
unwind. One decision for the chair: whether V1's own outputs count in the truncation test (3.5).

## 1. What was run

- **Arms** as in the header, on Y7's saved feature table and V1's saved fits, seed 814, within the worker budget: U0 (9 fits),
  K0 (9), P0 (3, Y7's capacity procedure), PU (9; ruling 9's circuit-unseen run for P0), the placebo PL on T0 features (3), and
  R0 (1; Y7's T0 fitted again by this round's script). 34 fits, 11 minutes. T0 is Y7's saved run, not refitted.
  arms.md lists three W1 learner arms; with PU four were scored, plus the placebo.
- **Checks that passed.** V1 from the saved simulation: 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4. R0 against Y7's saved T0
  corrections, rotation 1: largest difference 0 deg/s over 615,008 fixes. No chosen fit stopped at 1,000 rounds (P0: 251, 561,
  377 rounds).
- **K0's places.** 12 k-means cells per circuit, dealt into three groups by angle; a group's fit drops its cells and every fix
  within 30 m: 54 to 60% of the fit fixes stay (252 to 338 thousand), on 16 to 20 dates and 3,911 to 5,133 turns. Every check fix
  is scored once, by the model that never saw its place.
- **U0's fits** keep 176 to 474 thousand fixes on 8 to 16 dates (fewest when Sodegaura is held out).
- **Step 1** from Y7's saved T0 corrections, no fit; the same split for the new arms and for Y7's T2 circuit-unseen run.
- **Truncation test:** 300 random check fixes and 102 fixes inside slides, V1 simulated again on the cut inputs, all 258 columns.

**Required by the brief and not carried out.** "The rpm reference of the circuit-unseen arm built without the held-out circuit's
dates." The governing texts and arms.md give W1 circuit-unseen arms on T0 inputs only (U0; PU is a subset of T0). Neither has an
rpm input, so there was no reference to rebuild. I did not add a T2 arm: none is in the slate, and the header was frozen. Y7's
T2 circuit-unseen run (13.4 [12.2, 14.5]) therefore still carries that limit: its rpm reference saw fit dates of the held-out
circuit. The header says the same (its section 2).

**Deviations from the header.**
1. One check fit added after the scores, because U0 came out far from Y7's T2 circuit-unseen run (17.9 against 13.4): Y7's run
   fitted again by this round's script, rotation 1, Fuji held out. It reproduces Y7's saved corrections exactly (largest
   difference 0 deg/s over 94,129 fixes). The held-out branch of the script is therefore not the cause.
2. Two looks after the scores, not in the header: gripping turns by circuit, rotation and cell (3.10), and the cuts that moved
   most in the truncation test (3.5). They explain; they do not change any reading.
3. The phase table also carries Y7's T2 circuit-unseen run, which the header did not list.
4. The header states a thread count, which the experimenter brief keeps out of reports. It cannot be edited now.

## 2. Rulings 6, 7 and 9

**Ruling 6.**

| Condition | Result | Evidence |
|---|---|---|
| 1. Truncation, reading A (as written) | **not met** | 399 of 402 cuts change, all through V1's outputs (398 at the cut fix) |
| 1. Truncation, reading B (shipped effort excepted) | **not met** as frozen | 1 of 402 cuts beyond my 0.02 allowance (0.024), through V1's outputs; the other 401 within 0.0064 |
| 2. The placebo gains nothing | met | all turns -0.11 [-0.19, -0.02] (mark: above -0.2); gripping -0.10; sliding -0.23 [-0.36, -0.11] |
| 3. Numerics's kill does not fire | met | 46.5% [27.5, 59.4] between onset and the unwinding fix (mark 70%) |

So the flagged rows do not count, for a hit and a miss alike, and every sliding prediction below is "not judged". The measured
sliding rows are printed. **Decision for the chair:** both failures of condition 1 come from V1's own simulation and from no
column of the learner (3.5). If V1's outputs are excepted, all three conditions hold and the flagged rows count under the label
"replay predictor, may read the driver's correction". No reading of a milestone changes for U0, K0 or PU; P0 would show 14.

**Ruling 7** (all turns; shown only if the upper end of the interval is at or below the milestone).

```
                               arm                                        reading         all_turns     at 14     at 12     at 10
  T0 (Y7, circuit and corner seen)            flagged rows counted (ruling 6 met) 10.8 [10.1, 11.5]     shown     shown not shown
  T0 (Y7, circuit and corner seen) flagged turns at V1's error (ruling 6 not met) 15.3 [13.3, 17.4] not shown not shown not shown
                 U0 circuit unseen            flagged rows counted (ruling 6 met) 17.9 [15.6, 20.3] not shown not shown not shown
                 U0 circuit unseen flagged turns at V1's error (ruling 6 not met) 19.8 [17.5, 22.0] not shown not shown not shown
                  K0 corner unseen            flagged rows counted (ruling 6 met) 18.2 [16.0, 20.8] not shown not shown not shown
                  K0 corner unseen flagged turns at V1's error (ruling 6 not met) 20.2 [17.9, 22.5] not shown not shown not shown
                P0 no place inputs            flagged rows counted (ruling 6 met) 12.2 [11.3, 13.1]     shown not shown not shown
                P0 no place inputs flagged turns at V1's error (ruling 6 not met) 16.0 [14.1, 18.0] not shown not shown not shown
PU no place inputs, circuit unseen            flagged rows counted (ruling 6 met) 16.7 [14.6, 18.8] not shown not shown not shown
PU no place inputs, circuit unseen flagged turns at V1's error (ruling 6 not met) 18.8 [16.6, 21.0] not shown not shown not shown
          PL placebo (T0 features)            flagged rows counted (ruling 6 met) 17.0 [15.1, 19.1] not shown not shown not shown
          PL placebo (T0 features) flagged turns at V1's error (ruling 6 not met) 17.1 [15.1, 19.2] not shown not shown not shown
```

T0 is Y7's saved run, shown for comparison only: ruling 5 keeps its void. PL is the placebo.

**Ruling 9.** Circuit unseen beside the main rows: U0 beside T0 and K0, PU beside P0 (3.1). Truncation test: 3.5. Holds in
gripping turns: the learner has no hold; the frozen flag on each arm's yaw rate stands in (3.7): false alarms on gripping turns
rise from 38 (T0) to 118 (U0) and 130 (K0) of 7,280, in every rotation. Clauses, hit or miss: 3.9.

## 3. Tables

### 3.1 Figure by row

```
                                              V1 T0 (Y7, circuit and corner seen)  U0 circuit unseen   K0 corner unseen P0 no place inputs PU no place inputs, circuit unseen PL placebo (T0 features)
all                            17.2 [15.2, 19.3]                10.8 [10.1, 11.5]  17.9 [15.6, 20.3]  18.2 [16.0, 20.8]  12.2 [11.3, 13.1]                  16.7 [14.6, 18.8]        17.0 [15.1, 19.1]
gentle                         11.4 [10.2, 12.9]                  9.1 [8.0, 10.5]  15.3 [12.1, 19.4]  12.3 [11.0, 13.7]   10.1 [8.9, 11.6]                  11.6 [10.1, 13.6]        11.9 [10.5, 13.5]
medium                         11.2 [10.6, 11.9]                   8.9 [8.2, 9.7]  13.0 [11.7, 14.5]  12.9 [12.0, 13.8]   10.3 [9.6, 11.1]                  11.6 [10.8, 12.4]        11.3 [10.6, 12.0]
near limit                     12.9 [11.9, 14.0]                   9.1 [8.6, 9.8]  13.2 [12.3, 14.2]  13.2 [12.4, 14.1]   10.1 [9.4, 11.0]                  11.9 [11.2, 12.9]        12.7 [11.8, 13.8]
direction change               24.7 [20.5, 28.8]                13.8 [12.2, 15.4]  22.8 [19.6, 26.0]  22.6 [19.4, 26.1]  15.7 [13.9, 17.5]                  21.7 [18.7, 24.6]        24.5 [20.4, 28.6]
gripping                       12.4 [11.5, 13.2]                   9.3 [8.8, 9.7]  15.8 [13.8, 18.0]  16.4 [14.4, 18.8]   10.5 [9.9, 11.1]                  14.5 [12.7, 16.6]        12.3 [11.5, 13.1]
sliding                        40.4 [36.1, 44.9]                20.9 [18.3, 23.9]  31.4 [28.0, 35.2]  30.6 [27.0, 34.6]  23.8 [20.7, 27.3]                  30.4 [27.3, 33.9]        40.2 [35.8, 44.7]
runs 0.3 s or more             55.9 [49.0, 63.0]                27.3 [22.1, 32.8]  38.7 [33.5, 44.3]  36.5 [31.4, 41.7]  31.1 [25.4, 36.9]                  37.7 [32.3, 43.4]        55.6 [48.6, 62.8]
runs 0.12 to 0.3 s             30.6 [27.8, 33.9]                16.6 [14.7, 19.3]  25.5 [22.1, 29.6]  25.4 [21.8, 30.0]  19.1 [16.7, 22.6]                  24.4 [21.4, 28.2]        30.3 [27.5, 33.6]
direction change, flagged      39.9 [35.4, 44.8]                20.0 [17.7, 22.9]  30.6 [27.1, 34.2]  29.4 [25.9, 32.7]  22.6 [20.0, 25.5]                  29.6 [26.5, 32.9]        39.7 [35.1, 44.6]
direction change, not flagged  13.3 [12.3, 14.2]                  9.9 [9.2, 10.7]  18.2 [15.0, 21.8]  19.1 [15.7, 23.1]  11.2 [10.3, 12.2]                  17.2 [14.5, 20.4]        13.1 [12.2, 14.0]
```

PL is the placebo. Sliding rows, run rows and flagged direction changes are measured and not counted (ruling 6).

### 3.2 Paired difference against V1 (arm minus V1)

```
                              T0 (Y7, circuit and corner seen)        U0 circuit unseen         K0 corner unseen       P0 no place inputs PU no place inputs, circuit unseen PL placebo (T0 features)
all                                       -6.34 [-7.95, -4.80]     +0.76 [-1.62, +3.42]     +1.09 [-1.47, +4.02]     -4.91 [-6.41, -3.47]               -0.50 [-2.65, +1.86]     -0.11 [-0.19, -0.02]
gentle                                    -2.29 [-3.14, -1.42]     +3.95 [+1.12, +7.64]     +0.88 [+0.12, +1.71]     -1.26 [-2.00, -0.52]               +0.25 [-0.86, +1.50]     +0.54 [+0.19, +0.89]
medium                                    -2.34 [-2.78, -1.81]     +1.77 [+0.67, +3.03]     +1.63 [+0.95, +2.33]     -0.96 [-1.35, -0.54]               +0.34 [-0.19, +0.90]     +0.02 [-0.14, +0.21]
near limit                                -3.76 [-4.36, -3.16]     +0.28 [-0.48, +1.11]     +0.34 [-0.26, +0.98]     -2.76 [-3.23, -2.29]               -0.93 [-1.44, -0.42]     -0.14 [-0.25, -0.01]
direction change                        -10.90 [-13.59, -8.18]     -1.86 [-5.76, +2.58]     -2.06 [-6.48, +2.97]    -9.02 [-11.55, -6.34]               -2.97 [-6.50, +1.06]     -0.17 [-0.26, -0.09]
gripping                                  -3.08 [-3.77, -2.41]     +3.39 [+1.25, +5.83]     +4.03 [+1.89, +6.51]     -1.88 [-2.54, -1.21]               +2.17 [+0.30, +4.32]     -0.10 [-0.18, +0.01]
sliding                                -19.53 [-22.20, -16.48]    -8.99 [-13.13, -4.18]    -9.82 [-14.85, -4.21]  -16.59 [-19.30, -13.63]             -10.02 [-13.76, -5.85]     -0.23 [-0.36, -0.11]
runs 0.3 s or more                     -28.54 [-32.35, -24.37]  -17.19 [-21.51, -12.47]  -19.37 [-24.98, -13.41]  -24.82 [-28.26, -21.16]            -18.18 [-22.06, -14.05]     -0.28 [-0.45, -0.09]
runs 0.12 to 0.3 s                     -13.94 [-15.95, -11.79]     -5.05 [-8.99, -0.25]     -5.15 [-9.22, -0.31]   -11.51 [-13.73, -9.05]               -6.12 [-9.67, -1.89]     -0.24 [-0.37, -0.12]
direction change, flagged              -19.89 [-22.83, -16.74]    -9.27 [-13.84, -4.35]   -10.55 [-15.89, -4.67]  -17.32 [-20.12, -14.20]             -10.32 [-14.46, -5.89]     -0.24 [-0.37, -0.11]
direction change, not flagged             -3.36 [-4.21, -2.39]     +4.92 [+1.62, +8.73]    +5.84 [+2.30, +10.07]     -2.07 [-3.07, -0.91]               +3.97 [+1.15, +7.31]     -0.14 [-0.23, -0.04]
```

Dates below V1, all turns: T0 27 of 27, P0 26, PU 18, U0 16, K0 13. Gripping turns: T0 25, P0 24, PU 12, U0 8, K0 5. Per date:
`r5/w1/out_score.txt` S8.

### 3.3 Between arms (first minus second; positive = the first is worse)

```
                                             K0 - T0                 U0 - T0               U0 - K0               P0 - T0               PU - P0               PU - U0
all                             +7.43 [+5.42, +9.75]    +7.10 [+5.16, +9.28]  -0.33 [-1.05, +0.36]  +1.43 [+1.13, +1.72]  +4.41 [+2.87, +6.11]  -1.26 [-1.79, -0.82]
gentle                          +3.16 [+2.53, +3.81]    +6.24 [+3.52, +9.75]  +3.08 [+0.48, +6.39]  +1.03 [+0.52, +1.53]  +1.51 [+0.77, +2.44]  -3.71 [-6.44, -1.60]
medium                          +3.96 [+3.49, +4.45]    +4.10 [+3.14, +5.17]  +0.14 [-0.78, +1.16]  +1.38 [+1.02, +1.71]  +1.30 [+1.00, +1.60]  -1.42 [-2.37, -0.63]
near limit                      +4.10 [+3.55, +4.62]    +4.04 [+3.43, +4.71]  -0.06 [-0.57, +0.47]  +1.00 [+0.71, +1.31]  +1.82 [+1.55, +2.10]  -1.22 [-1.68, -0.82]
direction change               +8.84 [+5.86, +12.28]   +9.03 [+6.44, +11.89]  +0.20 [-0.92, +1.30]  +1.88 [+1.40, +2.39]  +6.05 [+3.98, +8.39]  -1.10 [-1.88, -0.41]
gripping                        +7.11 [+5.21, +9.26]    +6.48 [+4.67, +8.54]  -0.63 [-1.29, +0.01]  +1.20 [+0.93, +1.48]  +4.05 [+2.60, +5.71]  -1.22 [-1.71, -0.78]
sliding                        +9.71 [+6.56, +13.25]  +10.54 [+7.93, +13.40]  +0.83 [-0.51, +2.21]  +2.94 [+1.94, +4.00]  +6.57 [+4.37, +9.01]  -1.03 [-2.01, -0.05]
runs 0.3 s or more             +9.18 [+5.91, +12.70]  +11.35 [+9.06, +13.77]  +2.18 [-0.08, +4.40]  +3.73 [+2.29, +5.22]  +6.63 [+4.61, +8.84]  -0.99 [-2.50, +0.50]
runs 0.12 to 0.3 s             +8.79 [+5.71, +12.33]   +8.88 [+6.08, +12.16]  +0.09 [-1.01, +1.19]  +2.42 [+1.42, +3.59]  +5.39 [+3.35, +7.81]  -1.07 [-1.82, -0.31]
direction change, flagged      +9.34 [+6.08, +12.89]  +10.62 [+7.90, +13.57]  +1.28 [-0.18, +2.74]  +2.57 [+1.65, +3.54]  +7.00 [+4.77, +9.40]  -1.05 [-1.99, -0.15]
direction change, not flagged  +9.19 [+6.04, +12.73]   +8.28 [+5.45, +11.50]  -0.92 [-1.98, +0.19]  +1.29 [+0.95, +1.65]  +6.04 [+3.78, +8.59]  -0.95 [-1.75, -0.28]
```

K0 minus T0 is what knowing the corner buys (validation's "what the owner's place ruling buys"), row by row. U0 minus K0 is what
knowing the rest of the circuit buys when the corner is unknown: nothing that the intervals separate from zero on gripping turns.
P0 minus T0 is what bank, grade, time and period carry with the circuit seen: 1.4 on all turns, 1.2 on gripping turns. With the
circuit unseen, dropping them helps (PU minus U0: -1.3 [-1.8, -0.8]).

### 3.4 By rotation and by circuit (all turns / gripping / sliding)

```
                                                     1                   2                   3
V1                                  17.2 / 12.6 / 42.3  17.9 / 12.2 / 43.4  16.1 / 12.2 / 34.1
T0 (Y7, circuit and corner seen)     11.0 / 9.5 / 22.1   11.0 / 9.0 / 23.2   10.4 / 9.2 / 16.2
U0 circuit unseen                   18.2 / 16.0 / 32.2  17.9 / 15.2 / 35.4  17.5 / 16.1 / 25.4
K0 corner unseen                    17.0 / 15.2 / 29.3  19.5 / 17.2 / 36.2  18.7 / 17.4 / 25.4
P0 no place inputs                  12.4 / 10.7 / 24.9  12.4 / 10.2 / 26.6  11.8 / 10.4 / 18.7
PU no place inputs, circuit unseen  16.6 / 14.4 / 31.5  16.6 / 14.0 / 33.6  16.8 / 15.4 / 24.8
PL placebo (T0 features)            17.1 / 12.5 / 42.1  17.9 / 12.2 / 43.2  16.0 / 12.0 / 33.7

                                               fuji_gp           sodegaura        tsukuba_2000
turns                                             1160                5123                1385
dates                                                7                  14                   6
V1                                  17.8 / 12.1 / 30.7  17.4 / 13.5 / 45.9  15.9 / 10.2 / 40.6
T0 (Y7, circuit and corner seen)    11.7 / 10.1 / 16.5   10.7 / 9.4 / 24.2   10.0 / 8.1 / 19.3
U0 circuit unseen                   27.3 / 24.7 / 37.0  15.0 / 13.1 / 31.8  13.9 / 11.7 / 24.3
K0 corner unseen                    28.5 / 25.8 / 38.8  15.3 / 14.0 / 29.7  13.1 / 11.2 / 23.2
P0 no place inputs                  13.4 / 11.7 / 18.8  12.4 / 10.7 / 27.7   10.7 / 8.6 / 21.9
PU no place inputs, circuit unseen  24.6 / 22.2 / 33.8  14.4 / 12.6 / 31.3  12.7 / 10.4 / 24.7
PL placebo (T0 features)            17.8 / 12.2 / 30.6  17.2 / 13.3 / 45.6  15.8 / 10.1 / 40.3
```

The loss without the place is in all three rotations. By circuit it is uneven: at Sodegaura U0 is at V1's level on gripping
turns (13.1 against 13.5), at Tsukuba 1.5 above, at Fuji 12.6 above.

### 3.5 Truncation test (402 cuts on 386 check turns; 25 of the 300 random cuts fall on flagged turns)

| Columns | Reading A: cuts changed, before the cut fix / at it | Reading B: before / at | Largest relative change |
|---|---|---|---|
| T0 other than V1's outputs (92 columns) | 0 / 0 | 0 / 0 | 0 |
| T0, V1's outputs (yaw rate, sideslip, lateral tyre g; 48 columns with lags) | 162 / 398 | 163 / 141 | A 0.024 before, 0.018 at; B 0.024 before, 0.003 at |
| T1 (pedals, gear) | 0 / 0 | 0 / 0 | 0 |
| T2 (rpm, ratio, slip) | 0 / 0 | 0 / 0 | 0 |

- Control: the whole window built again equals the saved table in 402 of 402 cuts.
- **Reading A fails** because V1's simulated outputs at the cut fix use the speed one fix later (the shipped effort is a centred
  difference). V1's yaw rate at the cut fix moves by a median of 0.025 deg/s, 95th percentile 0.11, largest 0.27; over 0.1 in 26
  cuts. No sign of V1's yaw rate flips.
- **Reading B fails on one cut.** With speed and clock known one fix further, V1's outputs still move before the cut fix in 163
  cuts: the simulation's time grid is laid between the first and last fix of the window, so the window's end shifts it. The
  largest move is 0.043 deg/s (0.024 relative; one slide cut at Sodegaura); the next are 0.013 and 0.008 deg/s (0.002 and 0.006
  relative); 159 cuts are exactly unchanged. My allowance of 0.02 was set from the debugging turns, where the largest was 0.006.
- **The learner's own output is not smooth.** Under B, with V1's outputs moved by thousandths of a deg/s, the correction at some
  earlier fix moves by over 0.1 deg/s in 30 (U0), 30 (K0) and 50 (P0) of 402 cuts, at most 1.86 deg/s (median size of a
  correction: 0.8 to 1.0 deg/s on random fixes, 2.6 to 3.0 in slides). Trees step at thresholds.
- No pedal, gear, rpm, steering, speed, bank or grade column reads past the cut. Y2's look-ahead through missing values is absent.
- Full output: `r5/w1/out_trunc.txt`, `r5/w1/out_look2.txt`.

### 3.6 Step 1: removal of V1's squared error by phase, 388 flagged check turns

Onset to the unwinding fix lasts 0.20 s at the median (quartiles 0.12 to 0.32); unwinding fix to the start of the lock 0.56 s
(0.32 to 0.80); the lock 0.24 s. Four turns have no unwinding fix before the lock starts; none lacks one by its end.

```
                           phase  turns  fixes_pct  v1_sq_error_pct  v1_rms   removed by T0 %        removed by U0 %        removed by K0 %   removed by P0 %       removed by PU % removed by loco7 %
   0a more than 1 s before onset    378       47.2              8.3     4.1 62.3 [55.0, 65.8] -126.0 [-212.0, -26.5] -146.9 [-212.1, -45.9] 52.4 [42.2, 57.9] -84.5 [-138.2, -12.4]  22.2 [10.3, 38.1]
         0b the 1 s before onset    388        7.5              3.9     7.0 66.0 [56.5, 73.1]     28.8 [-16.0, 46.1]     30.7 [-23.9, 52.5] 62.8 [53.3, 67.6]      42.1 [9.7, 54.0]  61.0 [44.1, 68.7]
                  0 before onset    388       54.7             12.1     4.6 63.5 [57.6, 67.0]    -76.6 [-158.6, 4.6]   -90.3 [-165.0, -3.4] 55.7 [48.5, 60.0]   -44.1 [-99.8, 16.6]  34.6 [20.5, 51.1]
        1 onset to unwinding fix    388        1.9              2.5    11.2 46.5 [27.5, 59.4]      20.1 [-0.7, 25.9]       36.1 [0.5, 49.2] 46.1 [28.1, 59.0]     23.5 [12.4, 30.5]  35.8 [29.0, 49.3]
2 unwinding fix to start of lock    384        4.5             15.9    18.3 81.2 [76.9, 84.7]      61.8 [56.9, 65.5]      68.9 [64.4, 72.2] 76.5 [72.7, 79.6]     67.0 [61.5, 71.0]  85.3 [81.5, 87.6]
                 3 opposite lock    388        2.5             50.3    43.9 87.3 [84.6, 90.5]      73.0 [65.7, 81.8]      81.2 [76.5, 86.8] 82.5 [77.4, 87.9]     75.6 [67.4, 84.1]  81.5 [75.7, 87.6]
                4 after the lock    382       36.4             19.1     7.1 60.8 [50.5, 67.7]       22.9 [4.8, 40.9]      19.5 [-2.8, 43.1] 44.7 [29.9, 56.1]      21.3 [1.7, 40.2]  52.1 [42.1, 63.8]
2+3 unwinding fix to end of lock    388        7.0             66.2    30.0 85.8 [83.4, 88.2]      70.3 [64.7, 77.1]      78.3 [74.9, 82.1] 81.0 [77.3, 85.1]     73.5 [67.2, 80.2]  82.4 [77.9, 87.0]
      1+2+3 onset to end of lock    388        8.9             68.7    27.1 84.4 [81.1, 87.1]      68.5 [62.5, 75.4]      76.7 [73.3, 80.4] 79.8 [76.0, 83.9]     71.7 [65.0, 78.7]  80.7 [74.8, 86.1]
              whole flagged turn    388      100.0            100.0     9.7 77.3 [74.1, 79.9]      42.2 [27.2, 53.5]      45.5 [28.0, 61.0] 70.1 [66.8, 72.8]     48.0 [36.9, 56.7]  69.6 [64.8, 73.8]
```

loco7 is Y7's T2 run with the circuit unseen. With the unwinding measured from the steering at onset instead (sensitivity):

```
                           phase  turns  fixes_pct  v1_sq_error_pct  v1_rms   removed by T0 %        removed by U0 %        removed by K0 %   removed by P0 %       removed by PU % removed by loco7 %
                  0 before onset    388       54.7             12.1     4.6 63.5 [57.6, 67.0]    -76.6 [-158.6, 4.6]   -90.3 [-165.0, -3.4] 55.7 [48.5, 60.0]   -44.1 [-99.8, 16.6]  34.6 [20.5, 51.1]
        1 onset to unwinding fix    388        2.1              4.2    13.8 50.6 [34.8, 62.4]       16.5 [1.4, 21.0]       45.7 [3.4, 55.8] 50.4 [36.9, 55.9]     18.3 [12.9, 27.0]  26.4 [21.2, 49.5]
2+3 unwinding fix to end of lock    386        6.8             64.5    30.0 86.6 [84.3, 89.1]      71.9 [66.4, 78.6]      78.7 [75.3, 82.9] 81.7 [77.7, 85.9]     75.2 [68.8, 82.2]  84.3 [80.2, 88.8]
      1+2+3 onset to end of lock    388        8.9             68.7    27.1 84.4 [81.1, 87.1]      68.5 [62.5, 75.4]      76.7 [73.3, 80.4] 79.8 [76.0, 83.9]     71.7 [65.0, 78.7]  80.7 [74.8, 86.1]
```

- Phase 1 is small: 1.9% of the fixes and 2.5% of V1's squared error on flagged turns. Its interval is wide.
- T0 removes less between onset and the unwinding fix (46.5%) than before onset (63.5%). The removal before onset needs the
  place: U0 and K0 do not have it.
- With the place unknown the order is plain: U0 is worse than V1 before onset, removes 20% [-1, 26] in phase 1 and 70% [65, 77]
  from the unwinding fix to the end of the lock. K0: 36% [1, 49] and 78% [75, 82].
- By run length and by rotation: `r5/w1/out_phase.txt` P3 to P5. Phase 1 for T0: 48.6% on runs of 0.3 s or more, 37.3% on shorter
  ones; 34.0%, 58.4% and 40.5% in rotations 1 to 3. Rotation 2's point value is above 50 and none is above 70.

### 3.7 Frozen flag applied to each arm's yaw rate (ruling 9)

```
                                    sliding_turns   hits  gripping_turns  false_alarms  false_alarm_pct
arm                                                                                                    
V1                                          388.0    6.0          7280.0           0.0             0.00
T0 (Y7, circuit and corner seen)            388.0  336.0          7280.0          38.0             0.52
U0 circuit unseen                           388.0  263.0          7280.0         118.0             1.62
K0 corner unseen                            388.0  281.0          7280.0         130.0             1.79
P0 no place inputs                          388.0  304.0          7280.0          37.0             0.51
PU no place inputs, circuit unseen          388.0  259.0          7280.0         116.0             1.59
PL placebo (T0 features)                    388.0    5.0          7280.0           0.0             0.00
  by rotation (false alarms on gripping turns / hits):
rotation                                   1         2        3
arm                                                            
V1                                     0 / 2     0 / 1    0 / 3
T0 (Y7, circuit and corner seen)    17 / 134   9 / 115  12 / 87
U0 circuit unseen                    47 / 98   30 / 97  41 / 68
K0 corner unseen                    49 / 113   39 / 94  42 / 74
P0 no place inputs                  14 / 118  13 / 102  10 / 84
PU no place inputs, circuit unseen  44 / 101   31 / 91  41 / 67
PL placebo (T0 features)               0 / 2     0 / 1    0 / 2
```

### 3.8 Capacity

P0 chose 255 leaves / 251 rounds, 63 / 561 and 255 / 377 (inner removal 51.5, 45.0, 51.3%; T0 had 60.1, 55.5, 61.0%). PL chose
9 to 22 rounds (inner removal 1.1 to 1.4%). U0 and K0 took T0's choice (255 / 390, 63 / 880, 255 / 682), PU took P0's. No chosen
fit stopped at 1,000 rounds; in the inner search the 15-leaf trials of P0 (all rotations) and R0 ran to 995 to 1,000 rounds and
were not chosen. Every fit:
`r5/w1/out_score.txt` S9.

### 3.9 Predictions and kills, clause by clause

| Clause | Predicted | Measured | Verdict | Applies to |
|---|---|---|---|---|
| Numerics (1), onset to unwinding fix | under 50% | 46.5% [27.5, 59.4]; 50.6% with the other reference | holds on the point value; interval reaches across | both |
| Numerics (1), unwinding fix to end of lock | over 80% | 85.8% [83.4, 88.2] | holds | both |
| Numerics's kill | over 70% in phase 1 | 46.5% [27.5, 59.4] | **does not fire** | both |
| Numerics (2), U0 all | -2.2 to -3.0 (14.2 to 15.0) | +0.8 [-1.6, +3.4] (17.9); +2.6 [+0.9, +4.7] with flagged turns at V1's error | misses either way | both |
| Numerics (2), U0 gripping | 0 to -0.5 | +3.4 [+1.3, +5.8] | misses | both |
| Numerics (2), U0 sliding | -13 to -16 | -9.0 [-13.1, -4.2] | not judged (as measured: misses) | both |
| Numerics (3), P0 gripping | -0.9 to -2.1 | -1.9 [-2.5, -1.2] | holds | both |
| Numerics (3), P0 sliding | within 1.5 of -19.5 | -16.6 [-19.3, -13.6] | not judged (as measured: misses) | both |
| Validation, U0 all / gripping | -3.3 (-5.2 to -1.6) / -0.2 (-1.3 to +0.9) | +0.8 (+2.6 with flagged turns at V1's error) / +3.4 | both miss | both |
| Validation, U0 sliding / runs 0.3 s or more | -16.5 (-20 to -13) / -25 (-31 to -19) | -9.0 / -17.2 | not judged (as measured: miss) | both |
| Validation, K0 all / gripping | -4.6 (-6.2 to -3.0) / -0.8 (-1.6 to 0.0) | +1.1 (+3.1 with flagged turns at V1's error) / +4.0 | both miss | both |
| Validation, K0 sliding / runs 0.3 s or more | -18 (-21 to -15) / -27 (-32 to -22) | -9.8 / -19.4 | not judged (as measured: miss) | both |
| Validation, milestones | U0 13.9 and K0 12.6; 14 "not clear" in both, 12 not shown | 17.9 and 18.2; 14 not shown, 12 not shown | first part misses | both |
| Validation's kill, gripping clause | K0 stronger than -1.5 | +4.03 [+1.89, +6.51] | **does not fire** | both |
| Validation's kill, sliding clause | K0 weaker than -12 | -9.82 [-14.85, -4.21] | not judged; as measured it fires on the point value, interval reaches across | both |
| Placebo mark | above -0.2, or interval includes zero | -0.11 [-0.19, -0.02] | passes | both |
| Mine (all wrong but the placebo and reading A), U0 / K0 / PU all | 14.3 / 13.0 / 14.4 | 17.9 / 18.2 / 16.7 | miss | |
| Mine, P0 all / gripping | 11.3 / -2.5 | 12.2 / -1.9 | miss | |
| Mine, step 1 | 74% then 86%; kill fires | 46.5% then 85.8%; does not fire | first part and the kill miss | |
| Mine, truncation | A fails, B passes | A fails, B fails on one cut | second part misses | |

Numerics's E2 text changed after `r5/hashes.sha256` was written (Nonblockers). The header quotes the later text (differences
against V1). The earlier text gave (2) and (3) as levels (all 14.2 to 15.0, sliding 24 to 27, gripping 11.9 to 12.4; P0 gripping
10.3 to 11.5, sliding within 1.5 of 20.9). Measured levels: 17.9, 31.4, 15.8; 10.5, 23.8. Every verdict is the same.

On validation's mechanism. "The gripping gain is memory of corners" is not killed and is stronger than written: without the
corner the gain is not small, it is a loss. "The sliding gain travels" is not judged; as measured about half of it travels
(-19.5 with the place, -9.0 and -9.8 without).

### 3.10 Looks after the scores (not in the header)

Gripping turns, pooled over fixes, by circuit and rotation (loco7: Y7's T2 run with the circuit unseen):

```
                         V1    T0  loco7    U0    K0    P0    PU     fixes  rms corr U0  rms corr T0  rms corr loco7  rms yaw
circuit      rotation                                                                                                        
fuji_gp      1         12.1  10.3   13.4  28.2  26.0  12.5  24.6   80627.0          5.4          2.2             2.7     20.0
             2         11.8   9.6   14.5  20.4  23.2  11.0  18.3   88484.0          3.4          1.9             2.4     19.1
             3         13.4  10.6   16.8  26.4  27.8  12.4  24.8   71922.0          4.7          2.2             3.0     20.0
sodegaura    1         14.4  10.0   12.5  14.1  13.7  11.5  13.4  368949.0          1.7          2.0             2.1     19.6
             2         13.9   9.2   10.9  12.5  14.4  10.5  12.0  233688.0          1.8          2.0             2.0     19.1
             3         13.1   9.2   10.2  12.3  14.4  10.3  12.4  324516.0          1.9          2.2             2.0     19.6
tsukuba_2000 1          9.7   8.7    9.2  11.4  10.8   8.5   9.8  120894.0          1.6          1.6             1.7     20.8
             2         11.2   7.3    9.2  12.1  12.0   8.4  11.3   50179.0          1.8          1.8             1.7     21.4
             3          9.6   7.2    9.1  11.2  10.8   8.0  10.2   84108.0          1.7          1.7             1.6     21.5
```

Gripping turns at Fuji by cell (pg: place group):

```
           V1    T0  loco7    U0    K0    P0    PU    fixes  rms corr U0  rms corr T0  rms corr loco7  rms yaw
pg cell                                                                                                       
0  2     12.8   8.8   11.4  11.9  11.0   9.6  11.8  19077.0          2.4          2.8             2.5     24.8
   3     12.7   9.8   11.7  13.7  14.4  10.7  12.0  32408.0          1.9          1.8             2.0     19.7
   7     14.3  12.7   20.0  25.5  18.4  13.6  17.0  14089.0          2.4          0.9             1.8      9.2
   11    13.8   9.7    9.8  11.3  11.9  11.3  12.6  16494.0          2.1          2.3             2.2     19.3
1  0     15.5  12.4   31.6  33.7  16.9  12.9  18.8  10901.0          1.9          1.0             1.8      8.1
   4     12.4   9.7   10.5  12.2  11.9  10.4  11.1  12474.0          1.7          1.5             1.6     15.2
   6     15.0  15.1   22.4  39.1  53.0  17.6  30.9  13147.0          4.1          1.6             2.1     12.4
   10    12.8   8.9   10.7  13.4  12.7   9.4  12.5  31625.0          2.1          1.7             1.7     16.3
2  1     11.2  11.8   23.8  49.7  50.4  16.4  45.4  20057.0         13.8          3.6             6.4     29.2
   5     17.5  13.4   16.8  20.7  18.3  14.3  15.7  25440.0          2.6          1.9             2.3     14.0
   8     11.8   9.3    9.7  11.4  10.9   9.9  11.2  22323.0          1.8          2.0             2.2     21.7
   9      9.7   8.4    8.9  11.5  11.9   9.4  10.5  22998.0          2.3          2.0             2.2     25.4
```

- At Fuji, 1% of the gripping fixes carry 56% of U0's squared error; the 99th percentile of its correction is 23 deg/s (T0: 7.6).
  Cell 1, the tightest place (rms yaw rate 29 deg/s), is at 50% for U0 and for K0 against V1's 11%.
- U0's and K0's corrections at Fuji correlate at 0.91 with each other and at 0.28 and 0.29 with T0's. Knowing the other corners
  of Fuji does not change what the learner does at an unseen one.
- Y7's T2 run shows the same places, less strongly (cell 1: 24%). It was also above V1 on gripping turns at Fuji in every rotation.

## 4. Limits

- **Capacity.** U0, K0 and PU use a tree size and round count chosen with the place seen, which rewards memory of the place. A
  capacity chosen with the place held out might lose less. The loss is the same for both sizes chosen (rotation 2 has 63 leaves,
  rotations 1 and 3 have 255), but no smaller model was tried. These numbers are this learner's, not a floor for every learner.
- **Three circuits.** "Circuit never seen" at Fuji means fitted on Sodegaura and Tsukuba only. Most of the loss on gripping turns
  is at Fuji, and much of that at one place. The loss is not only there: K0 is below V1 on gripping turns on 5 of 27 dates.
- **K0's places** are my construction: 12 cells, a 30 m buffer, groups by angle. Features at a check fix reach 2 s back into road
  the model has seen. Other cell sizes were not tried.
- **Step 1.** Onset comes from a label (measured sideslip). Phase 1 holds 2.5% of the squared error and its interval runs from
  27.5 to 59.4; the "under half" reading flips with the unwinding reference (46.5 against 50.6). The kill's reading does not.
- **P0 keeps V1's outputs,** which carry bank, grade and the period's fit. It measures the learner's direct use of those inputs.
- **Truncation.** The allowance in reading B was mine, set on 110 debugging cuts. The learner's output steps by up to 1.9 deg/s
  when V1's outputs move by thousandths; this was measured on U0, K0 and P0 models, not on Y7's T0, T1 or T2 models (not saved).
- **Ruling 6's reading** rests on condition 1 alone. Conditions 2 and 3 hold.
- The same 27 development dates have served every round. One seed. No held-out or chronological score.
- Arm count: W1 scored U0, K0, P0 and PU, a placebo, and two reproduction checks.

## 5. Nonblockers

- `r5/m4-numerics.md` does not match `r5/hashes.sha256` (the other 15 files match); its E2 prediction was reworded from levels
  to differences after the hash.

- V1's simulated output at a fix depends on where the window ends, by up to 0.04 deg/s: `data/harness.py` `prepare` lays the
  time grid between the first and last fix.
