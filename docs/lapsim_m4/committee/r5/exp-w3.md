# W3: the shape of the hold, and Y3's recogniser without the place (experimenter report, round 5)

Header: `r5/w3/header_frozen.md`, sha256 `a4774388...5d42` (`r5/w3/header.sha256`), written before any rule was built and before any new check-date score.

## 1. Summary

| Check dates, seed 814 | All | Gentle | Medium | Near limit | Direction change | Gripping | Sliding | Runs 0.3 s or more | Hold in gripping turns |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| V1 | 17.2 | 11.4 | 11.2 | 12.9 | 24.7 | 12.4 | 40.4 | 55.9 | 0 |
| A0 (Y3, rerun) | 16.1 | 11.4 | 11.2 | 12.8 | 22.3 | 12.4 | 35.9 | 47.8 | 78 of 7,280 (1.07%) |
| **A0x** (shape chosen on fit dates) | 15.5 | 11.3 | 11.2 | 12.8 | 21.1 | 12.4 | 33.6 | 43.5 | 78 (1.07%) |
| A0x, circuit unseen | 19.3 | 11.4 | 11.2 | 12.8 | 27.1 | 15.6 | 40.0 | 51.3 | 163 (2.24%) |
| Bx (reads 1 s ahead; evidence only) | 14.1 | 11.3 | 11.2 | 12.7 | 17.5 | 12.4 | 26.3 | 32.1 | 77 (1.06%) |
| Cx (oracle + 0.2 s blend) | 14.1 | 11.2 | 11.1 | 12.7 | 17.3 | 12.4 | 24.0 | 33.1 | 0 |
| **N0** (A0 without bank and grade) | 16.6 | 11.4 | 11.2 | 12.9 | 23.5 | 12.4 | 38.1 | 51.2 | 46 (0.63%) |
| **N0, circuit unseen** | 18.3 | 11.4 | 11.2 | 12.9 | 26.0 | 14.1 | 39.7 | 53.0 | 133 (1.83%) |
| A0x minus V1 (95%, dates) | -1.64 (-2.34 to -0.98) | -0.10 | +0.00 | -0.10 | -3.59 | +0.02 (-0.04 to +0.10) | -6.75 (-9.29 to -4.23) | -12.34 | |
| A0x, seeds 815 / 816 | 15.3 / 15.6 | 11.4 / 11.3 | 11.3 / 11.2 | 12.8 / 12.8 | 20.7 / 21.2 | 12.4 / 12.4 | 32.6 / 33.7 | 44.0 / 44.0 | 1.26% / 1.20% |
| N0, seeds 815 / 816 | 16.7 / 16.7 | 11.5 / 11.4 | 11.3 / 11.2 | 12.8 / 12.8 | 23.7 / 23.5 | 12.4 / 12.4 | 38.4 / 38.3 | 52.3 / 51.4 | 0.43% / 0.51% |
| N0 unseen, seeds 815 / 816 | 18.2 / 18.0 | 11.5 / 11.4 | 11.3 / 11.2 | 12.9 / 12.9 | 26.0 / 25.6 | 14.0 / 13.8 | 39.7 / 39.6 | 52.7 / 53.1 | 1.40% / 1.37% |

- **The shape (physics E1): kill not fired; prediction hit on every row but near limit** (-0.102 against "within 0.1", a gain). A0x: all 15.5 (14.0 to 16.9), sliding 33.6 (30.1 to 37.5). A0x minus A0 on sliding: -2.22 (-3.31 to -1.11); -2.84 and -2.30 on seeds 815 and 816. Gripping +0.02 against V1, unflagged direction changes +0.22 (-0.02 to +0.56).
- **What the fit dates chose is the exit.** In 9 of 9 fits: a blend of 0.32 s (the longest offered), no ramp at entry, no persistence of the latch; the release threshold was raised to the entry threshold in 8 of 9. A0 with a fixed 0.2 s blend and nothing selected (A0b) gives -1.76 (-2.59 to -0.89) on sliding against A0; the selection adds -0.47 (-0.84 to -0.10).
- **Known answer and Bx:** Cx reproduces physics's 24.0 and 14.08 (23.96, 14.080). Bx (evidence only): all 14.1 (13.0 to 15.3), sliding 26.3 (22.8 to 30.3), -14.13 against V1, past physics's range.
- **Without bank and grade (physics E2): kill fired on all three seeds.** N0 keeps half of A0's sliding gain: -2.26 (-3.35 to -1.09) against -4.53. N0 minus A0: +2.26 (+1.04 to +3.73); +2.94 and +2.22. The out-of-fold figures on fit dates say the same.
- **Circuit unseen (validation E2): kill fired on all three seeds.** N0 unseen is worse than V1: all 18.3 (16.2 to 20.3), +1.13 (+0.16 to +2.30); gripping +1.78; sliding -0.65 (-2.33 to +1.63) against the clause's -2.3. It keeps 29%, 38% and 41% of N0's sliding gain by seed. Clause 2 does not fire (holds in 1.83%, 1.40%, 1.37% of gripping turns). N0 with the circuit seen is itself just past clause 1's line (-2.26, -2.08, -2.22), so that clause alone does not isolate the circuit; the gripping cost does.
- **The failure is at Fuji.** With Fuji unseen N0 holds in 73 of Fuji's 1,045 gripping turns (7.0%), 70 of them direction changes, and adds 148% to V1's squared error there (gripping +6.9). With Sodegaura or Tsukuba unseen: no gripping cost, 68 to 88% of N0's sliding gain kept.
- **A0x with the circuit unseen (ruling 9):** all 19.3 (16.7 to 21.9), +2.18 (+0.29 to +4.33) against V1; gripping +3.19; sliding -0.35; hold in 2.24% of gripping turns. A0 and Bx unseen fail the same way.
- **Milestones (ruling 7):** no arm shows 14: A0x 15.5 (upper end 16.9), Bx 14.1 (15.3), Cx 14.1 (15.2). "Not shown" for 14, 12 and 10.
- **Checks:** gate met by every arm on every seed; no extreme simulation; no cliff under +-10% (A0x's sliding row moves by +2.09 at most). Truncation: 0 failures for A0x, Bx, N0 with V1 held as given and with V1 re-simulated on its own grid (300 random cuts per arm, 857 cuts inside a hold). With the grid the harness lays on the cut window, V1's yaw moves before the cut in 175 of 300 cuts and 7 of 857 hold decisions change: a property of V1, reported in T10.
- **Conclusions as the header wrote them.** "The shape adds to the hold": yes, at the exit only. "Bank and grade are not doing the work": no. "The recogniser travels to an unseen circuit": no; at Fuji it costs more than the hold gains anywhere.
- **No setting of W3 was chosen on check turns** (section 2).

## 2. What was run

Everything is in `r5/w3/`. `r4/y3/` was read and not written (its files are unchanged; `y3lib.py` and `y3score.py` are used as byte copies).

- **Before the header:** `o00_orient.py` (metadata only; see deviation 1), `settings_before_debug.md` (the grids, hashed before any run), then plumbing on Y3's 200 debug turns of rotation 1's fit frame (`w01_debug.py`, `w01b_cut_probe.py`, outputs in `out/`), read as pass / fail.
- **After the header, on the same 200 debug turns:** `w03_score.py --debug` and `w04_tables.py --debug` (rules built on those turns in `rules_debug/`, output `out/w04_tables_debug.txt`), to test the scoring and table scripts while the rules were building. It changed no setting, no rule and no script that computes an arm.
- **Rules** (`w02_build.py`, `out/w02_build.txt`): 66 builds on fit frames only, saved and hashed (`rules/814.sha256`, `815`, `816`) before scoring. Seed 814: A0, B and N0 on each rotation's fit frame and on the fit frame without each circuit (36). Seeds 815, 816: A0, N0, and N0 without each circuit (15 each). A0 and B on the whole fit frame keep Y3's saved learner.
- **Out-of-fold scores rebuilt:** they reproduce the selection table saved in Y3's rule exactly (largest difference 0.0) and Y3's operating point in 12 of 12 builds. The shape grid at its nested point reproduces Y3's machine to 2e-14.
- **Scoring** (`w03_score.py`, per-turn tables `out/score_<seed>.pkl`): one pass per seed. Tables: `w04_tables.py` (`out/w04_tables_<seed>.txt`), `w07_extra.py`, `w08_md.py`.
- **Known answers, seed 814:** V1 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4 reproduced (largest relative difference of a turn's squared error against the saved table 7e-16). C 26.8 / 18.4 / 14.5 reproduced. A0, B and C per turn equal to `r4/y3/out/score_814.pkl` in 7,668 of 7,668 turns (difference 0.0); the same for A0 and C on 815 and 816. Cx: sliding 23.963, all 14.080 (expected 24.0 and 14.08).
- **Truncation** (`w05_trunc.py`, `w05b_trunc_hold.py`), **+-10%** (`w06_sens.py`, Y3's saved perturbed simulations).
- **Seeds 815 and 816:** N0 and N0 unseen as planned; A0x because its kill did not fire on 814; A0, A0b, C, Cx beside them.
- **Scored variants:** seed 814: A0x, Bx, Cx, N0, N0 unseen, A0b, Bb, and A0, A0x, B, Bx with the circuit unseen (11), plus the reruns V1, A0, B, C. Seeds 815, 816: A0x, A0b, N0, N0 unseen, Cx, plus the reruns. No variant was scored and left out.
- **Data:** development check dates of the three rotations, 7,668 turns, 27 dates, 388 flagged, 7,280 gripping. No fit of the two-wheel model.
- **Wall time on 6 processes:** rules 15 minutes (36 to 123 s per build); scoring about 2 minutes per seed; truncation, +-10% and tables a few minutes together.

**The arms in one paragraph.** A0x is Y3's A0 recogniser with seven numbers instead of three: Y3's (th_on, th_off, n_on), a ramp width d_in below th_on on which the output is weighted towards the held rate, n_off fixes under th_off before a latched hold ends, the return band, and k_b fixes of linear blend back to V1 after the last latched fix. The 3,168-point grid contains Y3's own machine; the point is chosen per rotation on fit dates from out-of-fold scores with Y3's objective, cap (1.25%) and gripping slack. N0 is Y3's A0 procedure with the learner retrained without bank and grade. "Circuit unseen" rebuilds the learner and its operating point without the circuit of the check turns, for each rotation and circuit. "Hold applied" in a turn means the output differs from V1's at any fix.

**Was any setting chosen on check turns (validation's question).**
- Not by W3. The new settings (ramp widths, n_off, bands, blend lengths, tie rule, the definition of "hold applied", the circuit-unseen procedure) were written in `settings_before_debug.md` before any run; the debug run was read as pass / fail and changed none of them. The values inside the grids are chosen per rotation on fit dates.
- Inherited from Y3 and not revisited: the top of the threshold grid (0.999) and the 1.25% cap were set in Y3 after its debug run on the same 200 turns, which lie on check dates of rotations 2 and 3.
- What the ranges owe to check dates: they were written knowing the round-4 and round-5 results every member has read. Cx's 0.2 s and the upper blend lengths follow physics's 0.2 to 0.32 s, which was picked on check groups with gyro timing.
- One test design changed after the debug run: the truncation test's second form (see deviation 3).

**Deviations from the header**

1. The header says "No check frame of any rotation has been opened by W3". That is not accurate as written: `o00_orient.py` loaded Y3's saved simulation of rotation 1's check frame (`r4/y3/sim/814_r1_check.pkl`) and printed its keys, its column names and its number of turns (3,170). No value of any turn and no score was read. It also read `merit.windows()` for circuit names and turn counts by rotation.
2. Added after the header: `w05b_trunc_hold.py` (the header's 300 random cuts met a hold before the cut in only 5 to 11 cuts per arm, so the same test was repeated with the cut inside or after a hold); `w07_extra.py` (by-seed summary, by-circuit intervals and false-alarm costs, input ranges). The by-circuit reading of the unseen arms was chosen after seeing that the damage was at Fuji; it is description, not a test.
3. Written into the header after the debug run, not in `settings_before_debug.md`: truncation form 2 cuts after fix c + 2 and keeps the full turn's integration grid; the harness's own grid on the cut turn is reported as form 3.
4. Steps 3 to 5 of the header's order ran side by side. No effect on any number.
5. No tracked file was changed in the worktree (`sl status` is empty), so there is no patch beside this report.
6. Not applicable, as in Y3: values at bounds and agreement of the eight starts. Nothing is fitted to the two-wheel model. V1's own record (`r2/exp-z3.md`): no fitted value within 0.5% of a bound, 8 of 8 starts within 1% in every fit.

## 3. Tables (seed 814 unless said; check dates of the three rotations together)

"N0 unseen" and the other "unseen" columns are the arms built without the check turns' circuit.

### T1. Percent of turn rate (`merit.merit`)

| Row | Turns | Dates | V1 | A0 | A0b | A0x | N0 | N0 unseen | B | Bb | Bx | C | Cx |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| all | 7668 | 27 | 17.2 | 16.1 | 15.6 | 15.5 | 16.6 | 18.3 | 15.0 | 14.4 | 14.1 | 14.5 | 14.1 |
| gentle | 832 | 27 | 11.4 | 11.4 | 11.3 | 11.3 | 11.4 | 11.4 | 11.3 | 11.3 | 11.3 | 11.3 | 11.2 |
| medium | 2356 | 27 | 11.2 | 11.2 | 11.2 | 11.2 | 11.2 | 11.2 | 11.2 | 11.2 | 11.2 | 11.1 | 11.1 |
| near limit | 3556 | 26 | 12.9 | 12.8 | 12.8 | 12.8 | 12.9 | 12.9 | 12.8 | 12.7 | 12.7 | 12.8 | 12.7 |
| direction change | 924 | 26 | 24.7 | 22.3 | 21.3 | 21.1 | 23.5 | 26.0 | 19.4 | 18.1 | 17.5 | 18.4 | 17.3 |
| gripping | 7280 | 27 | 12.4 | 12.4 | 12.4 | 12.4 | 12.4 | 14.1 | 12.4 | 12.4 | 12.4 | 12.4 | 12.4 |
| sliding | 388 | 26 | 40.4 | 35.9 | 34.1 | 33.6 | 38.1 | 39.7 | 30.3 | 27.5 | 26.3 | 26.8 | 24.0 |
| runs 0.3 s or more | 136 | 23 | 55.9 | 47.8 | 44.5 | 43.5 | 51.2 | 53.0 | 39.9 | 34.7 | 32.1 | 36.3 | 33.1 |
| runs 0.12 to 0.3 s | 252 | 25 | 30.6 | 28.8 | 28.1 | 28.0 | 29.7 | 31.8 | 24.3 | 22.9 | 22.1 | 21.3 | 18.5 |
| direction change, flagged | 356 | 24 | 39.9 | 35.0 | 33.3 | 32.9 | 37.4 | 39.1 | 29.1 | 26.3 | 25.0 | 26.9 | 24.3 |
| direction change, unflagged | 568 | 26 | 13.3 | 13.5 | 13.5 | 13.5 | 13.5 | 16.4 | 13.3 | 13.4 | 13.3 | 13.3 | 13.3 |

Pooled over fixes (100 x sqrt(sum of squared error / sum of squared measured yaw)):

| Row | V1 | A0 | A0b | A0x | N0 | N0 unseen | B | Bb | Bx | C | Cx |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| all | 18.5 | 17.1 | 16.5 | 16.4 | 17.8 | 19.2 | 15.9 | 15.2 | 15.0 | 15.4 | 14.9 |
| gentle | 12.7 | 12.6 | 12.4 | 12.3 | 12.7 | 12.7 | 12.5 | 12.3 | 12.2 | 12.2 | 12.1 |
| medium | 11.9 | 11.9 | 11.9 | 11.9 | 11.8 | 11.8 | 11.8 | 11.7 | 11.7 | 11.7 | 11.7 |
| near limit | 13.5 | 13.4 | 13.4 | 13.4 | 13.5 | 13.5 | 13.4 | 13.4 | 13.4 | 13.4 | 13.4 |
| direction change | 27.3 | 24.2 | 22.8 | 22.5 | 25.6 | 28.9 | 21.2 | 19.6 | 18.9 | 20.0 | 18.8 |
| gripping | 12.9 | 12.9 | 12.9 | 12.9 | 12.9 | 14.3 | 12.9 | 12.9 | 12.9 | 12.9 | 12.9 |
| sliding | 42.9 | 37.0 | 34.4 | 33.8 | 39.7 | 42.0 | 31.3 | 27.9 | 26.6 | 29.0 | 26.4 |
| runs 0.3 s or more | 55.1 | 46.1 | 42.3 | 41.2 | 50.3 | 52.7 | 39.4 | 35.0 | 33.0 | 35.3 | 33.0 |
| runs 0.12 to 0.3 s | 30.9 | 28.5 | 27.2 | 27.0 | 29.5 | 32.0 | 23.6 | 21.3 | 20.7 | 23.3 | 20.2 |
| direction change, flagged | 43.1 | 37.1 | 34.4 | 33.8 | 39.8 | 42.2 | 31.3 | 28.0 | 26.6 | 29.0 | 26.5 |
| direction change, unflagged | 13.1 | 13.2 | 13.2 | 13.2 | 13.3 | 18.5 | 13.2 | 13.3 | 13.2 | 13.1 | 13.1 |

### T2. Levels with 95% intervals, and paired differences against V1 (bootstrap over dates, 2,000 resamples, seed 814)

| Row | V1 | A0 | A0x | Bx | N0 | N0 unseen | Cx |
|---|---:|---:|---:|---:|---:|---:|---:|
| all | 17.2 (15.2 to 19.2) | 16.1 (14.4 to 17.7) | 15.5 (14.0 to 16.9) | 14.1 (13.0 to 15.3) | 16.6 (14.8 to 18.4) | 18.3 (16.2 to 20.3) | 14.1 (12.9 to 15.2) |
| gentle | 11.4 (10.2 to 12.8) | 11.4 (10.1 to 12.8) | 11.3 (10.1 to 12.8) | 11.3 (10.0 to 12.7) | 11.4 (10.2 to 12.8) | 11.4 (10.2 to 12.8) | 11.2 (10.0 to 12.6) |
| medium | 11.2 (10.6 to 11.9) | 11.2 (10.6 to 11.9) | 11.2 (10.6 to 11.9) | 11.2 (10.6 to 11.8) | 11.2 (10.6 to 11.9) | 11.2 (10.6 to 11.9) | 11.1 (10.5 to 11.8) |
| near limit | 12.9 (11.9 to 14.0) | 12.8 (11.8 to 13.9) | 12.8 (11.8 to 13.9) | 12.7 (11.8 to 13.8) | 12.9 (11.8 to 13.9) | 12.9 (11.9 to 14.0) | 12.7 (11.8 to 13.8) |
| direction change | 24.7 (20.8 to 28.6) | 22.3 (19.0 to 25.5) | 21.1 (18.3 to 24.0) | 17.5 (15.4 to 19.4) | 23.5 (19.9 to 27.0) | 26.0 (22.3 to 29.5) | 17.3 (15.1 to 19.5) |
| gripping | 12.4 (11.6 to 13.2) | 12.4 (11.6 to 13.2) | 12.4 (11.6 to 13.2) | 12.4 (11.6 to 13.2) | 12.4 (11.6 to 13.2) | 14.1 (12.7 to 15.5) | 12.4 (11.6 to 13.2) |
| sliding | 40.4 (36.0 to 45.0) | 35.9 (32.0 to 39.9) | 33.6 (30.1 to 37.5) | 26.3 (22.8 to 30.3) | 38.1 (34.0 to 42.2) | 39.7 (35.7 to 43.8) | 24.0 (20.9 to 27.6) |
| runs 0.3 s or more | 55.9 (48.6 to 63.3) | 47.8 (40.7 to 55.7) | 43.5 (36.6 to 51.2) | 32.1 (26.7 to 38.9) | 51.2 (43.8 to 59.0) | 53.0 (45.9 to 60.5) | 33.1 (26.3 to 41.1) |
| runs 0.12 to 0.3 s | 30.6 (27.6 to 34.0) | 28.8 (26.0 to 32.0) | 28.0 (25.3 to 31.4) | 22.1 (19.6 to 25.6) | 29.7 (26.7 to 33.1) | 31.8 (28.6 to 35.5) | 18.5 (16.9 to 20.0) |
| direction change, flagged | 39.9 (35.1 to 44.6) | 35.0 (31.2 to 39.2) | 32.9 (29.4 to 36.7) | 25.0 (21.8 to 28.9) | 37.4 (33.1 to 41.5) | 39.1 (35.0 to 43.3) | 24.3 (20.8 to 28.8) |
| direction change, unflagged | 13.3 (12.3 to 14.2) | 13.5 (12.4 to 14.6) | 13.5 (12.4 to 14.7) | 13.3 (12.4 to 14.2) | 13.5 (12.4 to 14.6) | 16.4 (14.4 to 18.7) | 13.3 (12.3 to 14.2) |

Paired differences against V1:

| Row | A0 | A0x | Bx | N0 | N0 unseen | Cx |
|---|---:|---:|---:|---:|---:|---:|
| all | -1.07 (-1.52 to -0.66) | -1.64 (-2.34 to -0.98) | -3.02 (-4.07 to -1.98) | -0.51 (-0.81 to -0.23) | +1.13 (+0.16 to +2.30) | -3.08 (-4.13 to -2.05) |
| gentle | -0.03 (-0.10 to +0.00) | -0.10 (-0.29 to +0.00) | -0.14 (-0.37 to +0.00) | +0.00 (+0.00 to +0.00) | +0.00 (+0.00 to +0.00) | -0.17 (-0.45 to +0.00) |
| medium | +0.00 (+0.00 to +0.01) | +0.00 (+0.00 to +0.01) | -0.04 (-0.08 to +0.00) | -0.00 (-0.00 to +0.00) | -0.00 (-0.00 to +0.00) | -0.10 (-0.19 to -0.02) |
| near limit | -0.06 (-0.11 to -0.02) | -0.10 (-0.18 to -0.04) | -0.15 (-0.26 to -0.05) | -0.02 (-0.04 to -0.01) | +0.03 (-0.06 to +0.18) | -0.15 (-0.28 to -0.04) |
| direction change | -2.40 (-3.37 to -1.50) | -3.59 (-5.06 to -2.23) | -7.26 (-9.55 to -5.08) | -1.23 (-1.81 to -0.70) | +1.32 (-0.26 to +3.26) | -7.46 (-9.71 to -5.18) |
| gripping | +0.02 (-0.02 to +0.06) | +0.02 (-0.04 to +0.10) | +0.03 (-0.07 to +0.16) | +0.05 (+0.00 to +0.13) | +1.78 (+0.64 to +3.05) | +0.00 (-0.00 to +0.00) |
| sliding | -4.53 (-6.20 to -2.93) | -6.75 (-9.29 to -4.23) | -14.13 (-16.62 to -11.50) | -2.26 (-3.35 to -1.09) | -0.65 (-2.33 to +1.63) | -16.43 (-19.53 to -13.43) |
| runs 0.3 s or more | -8.03 (-10.59 to -5.66) | -12.34 (-15.87 to -8.83) | -23.80 (-28.66 to -19.26) | -4.70 (-6.44 to -3.16) | -2.84 (-4.49 to -1.07) | -22.79 (-26.92 to -19.04) |
| runs 0.12 to 0.3 s | -1.80 (-2.75 to -0.56) | -2.53 (-4.17 to -0.47) | -8.44 (-10.46 to -6.30) | -0.85 (-1.98 to +0.78) | +1.27 (-0.63 to +4.24) | -12.03 (-14.86 to -9.70) |
| direction change, flagged | -4.87 (-6.67 to -3.17) | -7.05 (-9.72 to -4.35) | -14.86 (-17.63 to -12.10) | -2.56 (-3.76 to -1.30) | -0.77 (-2.58 to +1.64) | -15.57 (-18.19 to -12.89) |
| direction change, unflagged | +0.19 (+0.01 to +0.48) | +0.22 (-0.02 to +0.56) | +0.01 (-0.19 to +0.26) | +0.22 (+0.02 to +0.52) | +3.18 (+1.23 to +5.43) | +0.00 (-0.00 to +0.00) |

Paired differences between arms:

| Row | A0x minus A0 | A0b minus A0 | A0x minus A0b | Bx minus B | Cx minus C | N0 minus A0 | N0 unseen minus N0 |
|---|---:|---:|---:|---:|---:|---:|---:|
| all | -0.57 (-0.84 to -0.30) | -0.47 (-0.69 to -0.25) | -0.10 (-0.19 to -0.02) | -0.86 (-1.18 to -0.54) | -0.45 (-0.61 to -0.30) | +0.55 (+0.30 to +0.84) | +1.64 (+0.69 to +2.70) |
| gentle | -0.06 (-0.19 to +0.00) | -0.04 (-0.12 to +0.00) | -0.02 (-0.07 to +0.00) | -0.09 (-0.23 to +0.00) | -0.04 (-0.10 to +0.00) | +0.03 (+0.00 to +0.10) | +0.00 (+0.00 to +0.00) |
| medium | +0.00 (-0.01 to +0.01) | +0.00 (+0.00 to +0.01) | -0.00 (-0.01 to +0.00) | -0.01 (-0.03 to +0.00) | -0.01 (-0.03 to -0.00) | -0.00 (-0.01 to +0.00) | -0.00 (-0.00 to +0.00) |
| near limit | -0.04 (-0.08 to -0.02) | -0.04 (-0.07 to -0.02) | -0.00 (-0.01 to +0.01) | -0.04 (-0.07 to -0.01) | -0.05 (-0.09 to -0.01) | +0.04 (-0.00 to +0.09) | +0.05 (-0.02 to +0.19) |
| direction change | -1.19 (-1.77 to -0.64) | -0.98 (-1.46 to -0.54) | -0.22 (-0.40 to -0.04) | -1.98 (-2.65 to -1.34) | -1.14 (-1.46 to -0.81) | +1.17 (+0.58 to +1.86) | +2.55 (+1.14 to +4.22) |
| gripping | +0.00 (-0.03 to +0.06) | -0.00 (-0.03 to +0.03) | +0.01 (-0.01 to +0.03) | +0.00 (-0.03 to +0.03) | +0.00 (+0.00 to +0.00) | +0.03 (-0.01 to +0.09) | +1.73 (+0.62 to +2.96) |
| sliding | -2.22 (-3.31 to -1.11) | -1.76 (-2.59 to -0.89) | -0.47 (-0.84 to -0.10) | -4.06 (-5.12 to -2.95) | -2.86 (-3.57 to -2.17) | +2.26 (+1.04 to +3.73) | +1.62 (+0.37 to +3.04) |
| runs 0.3 s or more | -4.31 (-6.16 to -2.68) | -3.38 (-4.61 to -2.27) | -0.93 (-1.71 to -0.16) | -7.82 (-11.56 to -5.06) | -3.22 (-3.98 to -2.48) | +3.33 (+1.22 to +5.86) | +1.86 (-0.01 to +3.85) |
| runs 0.12 to 0.3 s | -0.72 (-1.64 to +0.28) | -0.64 (-1.36 to +0.24) | -0.08 (-0.30 to +0.12) | -2.17 (-3.00 to -1.32) | -2.81 (-3.69 to -1.96) | +0.96 (+0.30 to +1.61) | +2.11 (+0.87 to +3.62) |
| direction change, flagged | -2.17 (-3.26 to -1.02) | -1.76 (-2.59 to -0.82) | -0.42 (-0.77 to -0.06) | -4.00 (-5.10 to -2.87) | -2.59 (-3.16 to -1.98) | +2.31 (+0.96 to +3.94) | +1.79 (+0.45 to +3.27) |
| direction change, unflagged | +0.03 (-0.05 to +0.13) | +0.01 (-0.05 to +0.08) | +0.02 (-0.01 to +0.07) | -0.04 (-0.17 to +0.05) | +0.00 (+0.00 to +0.00) | +0.03 (-0.06 to +0.13) | +2.96 (+1.07 to +5.19) |

### T3. Gate: model minus formula, deg/s (limit +0.25 on the four types)

| Arm | gentle | medium | near limit | direction change | direction change, flagged | direction change, unflagged |
|---|---:|---:|---:|---:|---:|---:|
| V1 | -0.01 | -0.20 | -0.42 | -0.82 | -1.36 | -0.56 |
| A0 | -0.02 | -0.20 | -0.43 | -1.36 | -2.48 | -0.52 |
| A0b | -0.02 | -0.20 | -0.44 | -1.57 | -2.89 | -0.51 |
| A0x | -0.02 | -0.20 | -0.44 | -1.62 | -2.99 | -0.51 |
| N0 | -0.01 | -0.20 | -0.43 | -1.10 | -1.95 | -0.51 |
| N0 unseen | -0.01 | -0.20 | -0.42 | -0.53 | -1.54 | +0.12 |
| B | -0.02 | -0.20 | -0.45 | -2.00 | -3.86 | -0.54 |
| Bb | -0.02 | -0.20 | -0.45 | -2.30 | -4.49 | -0.53 |
| Bx | -0.03 | -0.20 | -0.45 | -2.44 | -4.79 | -0.55 |
| C | -0.03 | -0.21 | -0.44 | -2.23 | -4.35 | -0.56 |
| Cx | -0.03 | -0.21 | -0.45 | -2.48 | -4.95 | -0.56 |
| A0 unseen | -0.01 | -0.20 | -0.42 | -0.12 | -0.98 | +0.57 |
| A0x unseen | -0.01 | -0.20 | -0.44 | -0.30 | -1.47 | +0.60 |
| B unseen | -0.01 | -0.20 | -0.42 | -0.00 | -1.45 | +1.28 |
| Bx unseen | -0.01 | -0.20 | -0.43 | -0.28 | -2.06 | +1.32 |

Met by every arm on the four types (largest value -0.00), and on seeds 815 and 816 (largest -0.00; `out/w04_tables_815.txt`, `816`). The last column is not a gate type: with the circuit unseen the unflagged direction changes are worse than the formula.

### T4. Hold applied against the measured flag

A hit is a hold applied within 0.5 s of the measured longest run. Times are quartiles in seconds.

|  | A0 | A0b | A0x | N0 | N0 unseen | A0 unseen | A0x unseen | B | Bx | C |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Flagged turns hit, of 388 | 290 | 293 | 293 | 218 | 188 | 208 | 212 | 368 | 372 | 388 |
| Long runs hit, of 136 | 115 | 118 | 118 | 96 | 84 | 96 | 99 | 132 | 135 | 136 |
| Short runs hit, of 252 | 175 | 175 | 175 | 122 | 104 | 112 | 113 | 236 | 237 | 252 |
| Gripping turns with a hold, of 7,280 | 78 (1.07%) | 78 (1.07%) | 78 (1.07%) | 46 (0.63%) | 133 (1.83%) | 164 (2.25%) | 163 (2.24%) | 76 (1.04%) | 77 (1.06%) | 0 (0.00%) |
| First applied fix minus run start, s | -0.03 / +0.04 / +0.08 | -0.04 / +0.04 / +0.08 | -0.04 / +0.04 / +0.08 | +0.00 / +0.04 / +0.08 | -0.04 / +0.00 / +0.08 | -0.04 / +0.04 / +0.08 | -0.04 / +0.00 / +0.08 | -0.56 / -0.36 / -0.24 | -0.64 / -0.40 / -0.24 | -1.04 / -0.76 / -0.52 |
| First applied fix minus measured onset, s | +0.52 / +0.80 / +1.08 | +0.52 / +0.80 / +1.04 | +0.52 / +0.76 / +1.04 | +0.56 / +0.78 / +1.04 | +0.52 / +0.80 / +1.04 | +0.52 / +0.76 / +1.04 | +0.52 / +0.76 / +1.00 | +0.20 / +0.40 / +0.64 | +0.20 / +0.36 / +0.60 | +0.04 / +0.04 / +0.04 |
| Last applied fix minus the run's last fix, s | -0.08 / +0.04 / +0.08 | +0.08 / +0.24 / +0.28 | +0.20 / +0.32 / +0.40 | -0.16 / -0.04 / +0.04 | -0.12 / -0.04 / +0.08 | -0.16 / +0.00 / +0.08 | +0.04 / +0.24 / +0.36 | -0.08 / +0.00 / +0.08 | +0.20 / +0.28 / +0.36 | +0.00 / +0.00 / +0.00 |

Flagged turns better than V1 by 20% of their squared error / worse by 25%: A0 169 / 8, A0x 238 / 14, N0 105 / 2, N0 unseen 80 / 24, Bx 342 / 4, Cx 371 / 1.

**The frozen flag applied to each arm's output yaw** (hit: its run within 0.5 s of the measured run; run start error in s, quartiles):

| | V1 | A0 | A0b | A0x | N0 | N0 unseen | A0 unseen | A0x unseen | B | Bx | C | Cx |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Flagged turns hit, of 388 | 6 | 240 | 257 | 264 | 163 | 138 | 143 | 175 | 319 | 356 | 382 | 382 |
| Long runs hit, of 136 | 2 | 106 | 113 | 116 | 82 | 63 | 67 | 78 | 119 | 131 | 131 | 131 |
| Gripping turns flagged, of 7,280 | 0 | 13 (0.18%) | 17 (0.23%) | 18 (0.25%) | 9 (0.12%) | 61 (0.84%) | 93 (1.28%) | 93 (1.28%) | 23 (0.32%) | 34 (0.47%) | 0 | 0 |
| Run start error, s | +0.00 / +0.16 / +0.35 | +0.00 / +0.00 / +0.08 | +0.00 / +0.00 / +0.08 | +0.00 / +0.00 / +0.08 | +0.00 / +0.00 / +0.08 | +0.00 / +0.00 / +0.04 | +0.00 / +0.00 / +0.08 | +0.00 / +0.00 / +0.08 | +0.00 / +0.00 / +0.00 | +0.00 / +0.00 / +0.00 | +0.00 / +0.00 / +0.00 | +0.00 / +0.00 / +0.00 |

### T5. Where the oracle's gain goes

| Share of the oracle C's gain inside its segments, % | A0 | A0b | A0x | N0 | N0 unseen | B | Bx |
|---|---:|---:|---:|---:|---:|---:|---:|
| captured while held, % | 44.3 | 57.2 | 59.7 | 25.8 | 22.9 | 76.5 | 93.4 |
| held but other value, % | -1.2 | 1.2 | 2.5 | -0.4 | -0.3 | -3.7 | -2.7 |
| lost: turns missed, % | 15.2 | 13.8 | 13.8 | 32.9 | 43.6 | 2.9 | 1.5 |
| lost: hit, before first hold, % | 14.6 | 14.6 | 14.6 | 12.8 | 8.6 | 1.0 | 1.0 |
| lost: hit, after last hold, % | 18.4 | 8.7 | 6.0 | 23.0 | 19.6 | 15.3 | 3.5 |
| lost: hit, between holds, % | 8.7 | 4.5 | 3.3 | 5.8 | 5.5 | 8.0 | 3.3 |
| holds outside the oracle's segment (gain +), % | 2.6 | 8.3 | 10.2 | 0.4 | -15.9 | 9.4 | 19.6 |
| arm's net gain on flagged turns, % | 46.9 | 65.5 | 69.9 | 26.2 | 7.0 | 85.9 | 113.0 |
| gripping turns, net change of squared error (cost +), % | 0.1 | -0.4 | -0.3 | 0.7 | 31.6 | 0.3 | 0.3 |
| of the holds outside: after the oracle's segment (gain +), % | -0.3 | 3.8 | 5.2 | -0.8 | -5.9 | 3.8 | 12.1 |

In row units (percent of turn rate):

| Row | A0 | A0, gripping turns as V1 | A0, flagged turns as V1 | oracle on A0's hit turns only | oracle on A0's hit turns from its first held fix | A0x | A0x, gripping turns as V1 | A0x, flagged turns as V1 | oracle on A0x's hit turns only | oracle on A0x's hit turns from its first held fix |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| all | 16.1 | 16.1 | 17.2 | 15.1 | 15.5 | 15.5 | 15.5 | 17.2 | 15.0 | 15.4 |
| direction change | 22.3 | 22.3 | 24.7 | 20.0 | 21.1 | 21.1 | 21.1 | 24.8 | 19.9 | 21.0 |
| gripping | 12.4 | 12.4 | 12.4 | 12.4 | 12.4 | 12.4 | 12.4 | 12.4 | 12.4 | 12.4 |
| sliding | 35.9 | 35.9 | 40.4 | 30.8 | 33.4 | 33.6 | 33.6 | 40.4 | 30.6 | 33.2 |

Reading: the blend recovers most of what A0 lost after its last hold (18.4% to 6.0%) and between holds (8.7% to 3.3%). What is left to the oracle is the turns missed (13.8%) and the late start (14.6%), which the shape does not touch: A0x's first applied fix is still 0.76 s after the measured onset (median).

### T6. Operating points and shapes chosen on fit dates, and holds on check dates

Shape: (th_on, th_off, n_on; ramp width; fixes under th_off; return band in deg/s; blend fixes). Fit-date figures are out of fold.

| Seed | Rotation | Arm | Y3's machine (th_on, th_off, n_on) | Shape (th_on, th_off, n_on; d_in; n_off; band; k_b) | Fit dates, V1: all / sliding | Fit dates, Y3's machine: all / sliding / hold in gripping | Fit dates, shape: all / sliding / hold in gripping |
|---|---:|---:|---:|---:|---:|---:|---:|
| 814 | 1 | A0x | (0.7, 0.5, 3) | (0.7, 0.5, 3; 0; 1; 5; 8) | 17.11 / 39.61 | 16.12 / 35.32 / 1.01% | 15.50 / 32.92 / 1.01% |
| 814 | 1 | Bx | (0.6, 0.4, 1) | (0.6, 0.6, 1; 0; 1; 5; 8) | 17.11 / 39.61 | 14.80 / 29.52 / 1.03% | 13.91 / 25.06 / 1.03% |
| 814 | 1 | N0 | (0.7, 0.5, 3) |  | 17.11 / 39.61 | 16.44 / 36.83 / 0.84% |  |
| 814 | 2 | A0x | (0.8, 0.6, 1) | (0.8, 0.8, 1; 0; 1; 10; 8) | 16.37 / 38.52 | 15.47 / 33.18 / 1.07% | 14.87 / 30.43 / 1.07% |
| 814 | 2 | Bx | (0.6, 0.4, 1) | (0.8, 0.8, 1; 0.2; 1; 5; 8) | 16.37 / 38.52 | 14.39 / 27.61 / 1.18% | 13.76 / 24.38 / 1.18% |
| 814 | 2 | N0 | (0.9, 0.9, 1) |  | 16.37 / 38.52 | 16.10 / 37.25 / 0.35% |  |
| 814 | 3 | A0x | (0.7, 0.5, 3) | (0.7, 0.7, 3; 0; 1; 5; 8) | 17.06 / 42.09 | 16.20 / 38.07 / 0.99% | 15.60 / 35.54 / 0.99% |
| 814 | 3 | Bx | (0.7, 0.5, 1) | (0.6, 0.6, 1; 0; 1; 5; 8) | 17.06 / 42.09 | 15.04 / 32.55 / 0.99% | 14.18 / 28.00 / 1.19% |
| 814 | 3 | N0 | (0.8, 0.8, 1) |  | 17.06 / 42.09 | 16.55 / 39.39 / 1.15% |  |
| 815 | 1 | A0x | (0.8, 0.6, 1) | (0.8, 0.8, 1; 0; 1; 5; 8) | 17.15 / 39.79 | 16.19 / 35.28 / 1.24% | 15.59 / 32.81 / 1.24% |
| 815 | 1 | N0 | (0.8, 0.8, 3) |  | 17.15 / 39.79 | 16.68 / 37.79 / 0.42% |  |
| 815 | 2 | A0x | (0.6, 0.4, 3) | (0.8, 0.8, 1; 0; 1; 5; 8) | 16.27 / 38.41 | 15.58 / 34.40 / 1.18% | 15.05 / 31.84 / 0.96% |
| 815 | 2 | N0 | (0.9, 0.9, 1) |  | 16.27 / 38.41 | 16.01 / 37.05 / 0.31% |  |
| 815 | 3 | A0x | (0.8, 0.6, 1) | (0.8, 0.8, 1; 0; 1; 5; 8) | 17.05 / 41.98 | 16.23 / 38.02 / 1.19% | 15.63 / 35.54 / 1.19% |
| 815 | 3 | N0 | (0.8, 0.8, 3) |  | 17.05 / 41.98 | 16.69 / 40.61 / 0.64% |  |
| 816 | 1 | A0x | (0.7, 0.5, 3) | (0.7, 0.7, 3; 0; 1; 10; 8) | 17.12 / 39.64 | 16.26 / 35.76 / 1.08% | 15.62 / 33.06 / 1.08% |
| 816 | 1 | N0 | (0.8, 0.6, 1) |  | 17.12 / 39.64 | 16.27 / 36.16 / 0.96% |  |
| 816 | 2 | A0x | (0.8, 0.6, 1) | (0.8, 0.8, 1; 0; 1; 5; 8) | 16.30 / 38.47 | 15.46 / 33.84 / 1.16% | 14.88 / 31.32 / 1.16% |
| 816 | 2 | N0 | (0.9, 0.9, 1) |  | 16.30 / 38.47 | 16.04 / 37.22 / 0.28% |  |
| 816 | 3 | A0x | (0.7, 0.5, 3) | (0.7, 0.7, 3; 0; 1; 5; 8) | 17.11 / 42.11 | 16.37 / 38.58 / 1.11% | 15.79 / 35.82 / 1.11% |
| 816 | 3 | N0 | (0.9, 0.9, 1) |  | 17.11 / 42.11 | 16.63 / 39.99 / 0.45% |  |

Hold applied on check dates, by rotation and pooled (slate ruling 9):

| Seed | Arm | Rotation 1 | Rotation 2 | Rotation 3 | Pooled, of 7,280 | Pooled, latched | Flagged turns with a hold | Fixes changed |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| 814 | A0 | 26 of 3012 (0.86%) | 34 of 1846 (1.84%) | 18 of 2422 (0.74%) | 78 (1.07%) | 1.07% | 78.4% | 0.18% |
| 814 | A0x | 26 of 3012 (0.86%) | 34 of 1846 (1.84%) | 18 of 2422 (0.74%) | 78 (1.07%) | 1.07% | 78.4% | 0.39% |
| 814 | N0 | 20 of 3012 (0.66%) | 7 of 1846 (0.38%) | 19 of 2422 (0.78%) | 46 (0.63%) | 0.63% | 61.3% | 0.10% |
| 814 | N0 unseen | 42 of 3012 (1.39%) | 47 of 1846 (2.55%) | 44 of 2422 (1.82%) | 133 (1.83%) | 1.83% | 54.6% | 0.18% |
| 814 | A0 unseen | 55 of 3012 (1.83%) | 51 of 1846 (2.76%) | 58 of 2422 (2.39%) | 164 (2.25%) | 2.25% | 60.6% | 0.27% |
| 814 | A0x unseen | 55 of 3012 (1.83%) | 51 of 1846 (2.76%) | 57 of 2422 (2.35%) | 163 (2.24%) | 2.24% | 59.5% | 0.46% |
| 814 | B | 25 of 3012 (0.83%) | 35 of 1846 (1.90%) | 16 of 2422 (0.66%) | 76 (1.04%) | 1.04% | 96.1% | 0.52% |
| 814 | Bx | 25 of 3012 (0.83%) | 35 of 1846 (1.90%) | 17 of 2422 (0.70%) | 77 (1.06%) | 0.84% | 96.4% | 0.78% |
| 814 | B unseen | 52 of 3012 (1.73%) | 41 of 1846 (2.22%) | 58 of 2422 (2.39%) | 151 (2.07%) | 2.07% | 80.9% | 0.85% |
| 814 | Bx unseen | 53 of 3012 (1.76%) | 42 of 1846 (2.28%) | 58 of 2422 (2.39%) | 153 (2.10%) | 2.02% | 81.4% | 1.11% |
| 815 | A0 | 28 of 3012 (0.93%) | 46 of 1846 (2.49%) | 32 of 2422 (1.32%) | 106 (1.46%) | 1.46% | 80.9% | 0.21% |
| 815 | A0x | 28 of 3012 (0.93%) | 32 of 1846 (1.73%) | 32 of 2422 (1.32%) | 92 (1.26%) | 1.26% | 80.7% | 0.42% |
| 815 | N0 | 12 of 3012 (0.40%) | 12 of 1846 (0.65%) | 7 of 2422 (0.29%) | 31 (0.43%) | 0.43% | 55.4% | 0.07% |
| 815 | N0 unseen | 35 of 3012 (1.16%) | 31 of 1846 (1.68%) | 36 of 2422 (1.49%) | 102 (1.40%) | 1.40% | 46.4% | 0.17% |
| 816 | A0 | 23 of 3012 (0.76%) | 39 of 1846 (2.11%) | 25 of 2422 (1.03%) | 87 (1.20%) | 1.20% | 76.5% | 0.17% |
| 816 | A0x | 23 of 3012 (0.76%) | 39 of 1846 (2.11%) | 25 of 2422 (1.03%) | 87 (1.20%) | 1.20% | 76.5% | 0.37% |
| 816 | N0 | 24 of 3012 (0.80%) | 6 of 1846 (0.33%) | 7 of 2422 (0.29%) | 37 (0.51%) | 0.51% | 60.1% | 0.10% |
| 816 | N0 unseen | 37 of 3012 (1.23%) | 29 of 1846 (1.57%) | 34 of 2422 (1.40%) | 100 (1.37%) | 1.37% | 52.1% | 0.15% |

Above 2% by rotation: A0 and A0x on rotation 2 of seeds 815 (A0 only) and 816; N0 unseen on rotation 2 of seed 814; A0, A0x, B and Bx unseen on rotations 2 and 3. Pooled, only the unseen A0, A0x, B and Bx are above 2%.

### T7. Circuit unseen

Pooled over the three circuits, paired against V1:

| Row | A0 | A0 unseen | A0x | A0x unseen | N0 | N0 unseen | B | B unseen | Bx | Bx unseen |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| all | -1.07 (-1.52 to -0.66) | +2.52 (+0.63 to +4.57) | -1.64 (-2.34 to -0.98) | +2.18 (+0.29 to +4.33) | -0.51 (-0.81 to -0.23) | +1.13 (+0.16 to +2.30) | -2.16 (-2.92 to -1.42) | +3.84 (+0.60 to +7.53) | -3.02 (-4.07 to -1.98) | +3.40 (+0.03 to +7.21) |
| gripping | +0.02 (-0.02 to +0.06) | +3.09 (+1.07 to +5.28) | +0.02 (-0.04 to +0.10) | +3.19 (+1.13 to +5.37) | +0.05 (+0.00 to +0.13) | +1.78 (+0.64 to +3.05) | +0.02 (-0.06 to +0.14) | +5.30 (+2.10 to +8.87) | +0.03 (-0.07 to +0.16) | +5.41 (+2.16 to +9.02) |
| sliding | -4.53 (-6.20 to -2.93) | +1.65 (-1.29 to +4.86) | -6.75 (-9.29 to -4.23) | -0.35 (-3.19 to +2.83) | -2.26 (-3.35 to -1.09) | -0.65 (-2.33 to +1.63) | -10.07 (-11.97 to -8.13) | -0.07 (-4.85 to +5.45) | -14.13 (-16.62 to -11.50) | -2.53 (-7.77 to +3.63) |
| runs 0.3 s or more | -8.03 (-10.59 to -5.66) | -1.28 (-4.07 to +1.95) | -12.34 (-15.87 to -8.83) | -4.57 (-7.57 to -1.37) | -4.70 (-6.44 to -3.16) | -2.84 (-4.49 to -1.07) | -15.98 (-18.97 to -13.16) | -7.65 (-12.21 to -2.64) | -23.80 (-28.66 to -19.26) | -12.50 (-18.04 to -6.24) |
| direction change | -2.40 (-3.37 to -1.50) | +3.16 (+0.38 to +6.39) | -3.59 (-5.06 to -2.23) | +2.36 (-0.56 to +5.84) | -1.23 (-1.81 to -0.70) | +1.32 (-0.26 to +3.26) | -5.28 (-6.99 to -3.64) | +3.71 (-1.19 to +9.35) | -7.26 (-9.55 to -5.08) | +2.44 (-2.81 to +8.57) |
| direction change, unflagged | +0.19 (+0.01 to +0.48) | +5.27 (+1.90 to +8.97) | +0.22 (-0.02 to +0.56) | +5.41 (+2.03 to +9.17) | +0.22 (+0.02 to +0.52) | +3.18 (+1.23 to +5.43) | +0.06 (-0.09 to +0.25) | +8.61 (+3.54 to +14.46) | +0.01 (-0.19 to +0.26) | +8.76 (+3.59 to +14.69) |

By circuit of the check turns (bootstrap over that circuit's dates: 7, 14 and 6):

| Seed | Circuit of the check turns | Arm | Fit dates left (rotation 1 / 2 / 3) | All, minus V1 | Gripping, minus V1 | Sliding, minus V1 | Gripping turns with a hold | of them direction changes | Their net squared error, share of V1's on the circuit's gripping turns |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 814 | fuji_gp | N0 |  | -0.58 (-1.45 to +0.33) | +0.18 (+0.02 to +0.41) | -0.81 (-3.17 to +2.57) | 20 of 1045 (1.9%) | 17 | +4% |
| 814 | fuji_gp | N0 unseen | 11 / 14 / 15 | +5.35 (+3.38 to +7.69) | +6.89 (+4.75 to +8.66) | +3.29 (-1.68 to +10.37) | 73 of 1045 (7.0%) | 70 | +148% |
| 814 | fuji_gp | A0 |  | -1.26 (-2.24 to -0.25) | +0.06 (-0.04 to +0.15) | -3.53 (-7.76 to +0.43) | 24 of 1045 (2.3%) | 17 | +1% |
| 814 | fuji_gp | A0 unseen | 11 / 14 / 15 | +10.91 (+7.61 to +13.56) | +11.97 (+8.42 to +14.36) | +12.29 (+5.96 to +18.84) | 95 of 1045 (9.1%) | 91 | +294% |
| 814 | fuji_gp | A0x |  | -1.89 (-3.52 to -0.19) | +0.14 (-0.06 to +0.37) | -5.07 (-11.16 to +1.32) | 24 of 1045 (2.3%) | 17 | +2% |
| 814 | fuji_gp | A0x unseen | 11 / 14 / 15 | +10.75 (+7.86 to +13.29) | +12.39 (+9.20 to +14.46) | +9.94 (+5.21 to +16.11) | 94 of 1045 (9.0%) | 90 | +301% |
| 814 | fuji_gp | Bx |  | -3.28 (-5.27 to -1.11) | +0.19 (-0.17 to +0.67) | -10.83 (-15.01 to -6.64) | 41 of 1045 (3.9%) | 37 | +5% |
| 814 | fuji_gp | Bx unseen | 11 / 14 / 15 | +18.89 (+15.69 to +22.12) | +20.93 (+18.75 to +22.98) | +18.96 (+13.33 to +24.76) | 118 of 1045 (11.3%) | 113 | +611% |
| 814 | sodegaura | N0 |  | -0.47 (-0.80 to -0.23) | -0.01 (-0.02 to +0.00) | -2.66 (-3.83 to -1.55) | 20 of 4941 (0.4%) | 6 | -0% |
| 814 | sodegaura | N0 unseen | 8 / 9 / 9 | -0.43 (-0.66 to -0.22) | -0.03 (-0.05 to -0.00) | -2.35 (-3.20 to -1.48) | 58 of 4941 (1.2%) | 17 | -1% |
| 814 | sodegaura | A0 |  | -1.00 (-1.59 to -0.49) | -0.02 (-0.06 to +0.02) | -5.59 (-7.56 to -3.72) | 42 of 4941 (0.9%) | 17 | -0% |
| 814 | sodegaura | A0 unseen | 8 / 9 / 9 | -0.49 (-0.73 to -0.26) | -0.03 (-0.07 to +0.01) | -2.70 (-3.58 to -1.75) | 63 of 4941 (1.3%) | 21 | -1% |
| 814 | sodegaura | A0x |  | -1.51 (-2.34 to -0.79) | -0.05 (-0.12 to +0.00) | -8.42 (-11.13 to -5.61) | 42 of 4941 (0.9%) | 17 | -1% |
| 814 | sodegaura | A0x unseen | 8 / 9 / 9 | -0.82 (-1.18 to -0.47) | -0.06 (-0.10 to -0.01) | -4.65 (-5.94 to -3.11) | 63 of 4941 (1.3%) | 21 | -1% |
| 814 | sodegaura | Bx |  | -2.42 (-3.66 to -1.31) | -0.05 (-0.10 to -0.01) | -14.51 (-18.07 to -10.91) | 27 of 4941 (0.5%) | 18 | -1% |
| 814 | sodegaura | Bx unseen | 8 / 9 / 9 | -1.68 (-2.61 to -0.84) | -0.02 (-0.04 to -0.01) | -9.44 (-12.40 to -6.29) | 26 of 4941 (0.5%) | 4 | -0% |
| 814 | tsukuba_2000 | N0 |  | -0.52 (-0.93 to -0.17) | +0.04 (-0.00 to +0.12) | -3.12 (-4.73 to -1.38) | 6 of 1294 (0.5%) | 3 | +1% |
| 814 | tsukuba_2000 | N0 unseen | 13 / 13 / 16 | -0.22 (-0.49 to -0.04) | +0.04 (+0.00 to +0.14) | -1.77 (-3.51 to -0.29) | 2 of 1294 (0.2%) | 2 | +1% |
| 814 | tsukuba_2000 | A0 |  | -0.99 (-2.09 to -0.06) | +0.05 (+0.01 to +0.13) | -3.60 (-6.24 to -1.33) | 12 of 1294 (0.9%) | 4 | +1% |
| 814 | tsukuba_2000 | A0 unseen | 13 / 13 / 16 | -0.34 (-0.81 to -0.01) | +0.06 (+0.00 to +0.15) | -1.87 (-3.38 to -0.29) | 6 of 1294 (0.5%) | 4 | +1% |
| 814 | tsukuba_2000 | A0x |  | -1.61 (-3.26 to -0.09) | +0.05 (-0.01 to +0.15) | -5.42 (-9.81 to -1.63) | 12 of 1294 (0.9%) | 4 | +1% |
| 814 | tsukuba_2000 | A0x unseen | 13 / 13 / 16 | -0.88 (-2.01 to -0.10) | +0.05 (+0.00 to +0.11) | -3.57 (-6.37 to -1.05) | 6 of 1294 (0.5%) | 4 | +1% |
| 814 | tsukuba_2000 | Bx |  | -4.01 (-6.78 to -1.34) | +0.00 (-0.01 to +0.03) | -17.07 (-21.74 to -11.62) | 9 of 1294 (0.7%) | 5 | +0% |
| 814 | tsukuba_2000 | Bx unseen | 13 / 13 / 16 | -2.88 (-5.07 to -0.81) | +0.06 (+0.01 to +0.12) | -13.21 (-17.35 to -9.39) | 9 of 1294 (0.7%) | 4 | +1% |
| 815 | fuji_gp | N0 |  | -0.79 (-1.39 to -0.27) | +0.13 (-0.00 to +0.32) | -2.26 (-3.29 to -1.38) | 17 of 1045 (1.6%) | 13 | +3% |
| 815 | fuji_gp | N0 unseen | 11 / 14 / 15 | +4.71 (+2.42 to +7.25) | +6.48 (+3.84 to +8.98) | +1.79 (-5.35 to +10.43) | 67 of 1045 (6.4%) | 66 | +140% |
| 815 | sodegaura | N0 |  | -0.39 (-0.68 to -0.15) | +0.00 (-0.00 to +0.00) | -2.03 (-2.98 to -1.16) | 10 of 4941 (0.2%) | 5 | -0% |
| 815 | sodegaura | N0 unseen | 8 / 9 / 9 | -0.34 (-0.51 to -0.18) | -0.02 (-0.03 to -0.00) | -1.89 (-2.63 to -1.14) | 33 of 4941 (0.7%) | 11 | -0% |
| 815 | tsukuba_2000 | N0 |  | -0.37 (-0.72 to -0.09) | +0.01 (-0.00 to +0.04) | -1.96 (-2.99 to -0.79) | 4 of 1294 (0.3%) | 2 | +0% |
| 815 | tsukuba_2000 | N0 unseen | 13 / 13 / 16 | -0.16 (-0.34 to -0.04) | +0.04 (+0.00 to +0.12) | -1.52 (-3.16 to -0.27) | 2 of 1294 (0.2%) | 2 | +1% |
| 816 | fuji_gp | N0 |  | -0.59 (-1.41 to +0.29) | +0.07 (-0.09 to +0.28) | -0.79 (-3.22 to +3.05) | 18 of 1045 (1.7%) | 13 | +2% |
| 816 | fuji_gp | N0 unseen | 11 / 14 / 15 | +3.93 (+1.61 to +6.50) | +5.66 (+3.27 to +7.83) | +1.59 (-4.45 to +9.29) | 61 of 1045 (5.8%) | 60 | +120% |
| 816 | sodegaura | N0 |  | -0.52 (-0.88 to -0.23) | -0.00 (-0.01 to +0.00) | -2.91 (-4.20 to -1.76) | 15 of 4941 (0.3%) | 4 | -0% |
| 816 | sodegaura | N0 unseen | 8 / 9 / 9 | -0.32 (-0.56 to -0.14) | -0.02 (-0.05 to -0.00) | -1.77 (-2.62 to -0.96) | 35 of 4941 (0.7%) | 11 | -1% |
| 816 | tsukuba_2000 | N0 |  | -0.51 (-0.96 to -0.09) | +0.04 (-0.00 to +0.12) | -2.46 (-3.81 to -0.98) | 4 of 1294 (0.3%) | 2 | +0% |
| 816 | tsukuba_2000 | N0 unseen | 13 / 13 / 16 | -0.35 (-0.72 to -0.09) | +0.03 (-0.03 to +0.12) | -2.05 (-3.49 to -0.75) | 4 of 1294 (0.3%) | 2 | +0% |

**Share of N0's sliding gain kept with the circuit unseen** (the header's reading): 29%, 38% and 41% on seeds 814, 815 and 816 (-0.65 of -2.26, -0.78 of -2.08, -0.91 of -2.22).

Pooled over Sodegaura and Tsukuba only (6,508 turns, 20 dates; a reading made after seeing the table above): N0 unseen sliding -2.15 (-2.98 to -1.38) against N0's -2.82 on seed 814 (76% kept); -1.76 and -1.87 on 815 and 816 against -2.00 and -2.76 (88% and 68%). A0x unseen -4.28 (-5.63 to -2.99) against A0x's -7.39 (58%). Gripping within 0.02 of V1 in all of them. These are still weaker than the -2.3 of validation's clause 1, and so is N0 with every circuit seen (-2.26, -2.08, -2.22): the clause fires with or without Fuji, and what Fuji adds is the cost on gripping turns.

### T8. V1's ratio and front grip changed by 10%, rules unchanged

| V1's parameter | Arm | All | Gripping | Sliding | Sliding minus V1 | Sliding move against as fitted | Hold in gripping turns |
|---|---:|---:|---:|---:|---:|---:|---:|
| as fitted | V1 | 17.2 | 12.4 | 40.4 | +0.00 | +0.00 | 0.00% |
| as fitted | A0 | 16.1 | 12.4 | 35.9 | -4.53 | +0.00 | 1.07% |
| as fitted | A0x | 15.5 | 12.4 | 33.6 | -6.75 | +0.00 | 1.07% |
| as fitted | Bx | 14.1 | 12.4 | 26.3 | -14.13 | +0.00 | 1.06% |
| as fitted | N0 | 16.6 | 12.4 | 38.1 | -2.26 | +0.00 | 0.63% |
| as fitted | N0 unseen | 18.3 | 14.1 | 39.7 | -0.65 | +0.00 | 1.83% |
| ratio_0.9 | V1 | 17.9 | 13.3 | 40.7 | +0.00 | +0.31 | 0.00% |
| ratio_0.9 | A0 | 16.9 | 13.4 | 36.3 | -4.36 | +0.47 | 1.09% |
| ratio_0.9 | A0x | 16.3 | 13.4 | 34.2 | -6.54 | +0.52 | 1.09% |
| ratio_0.9 | Bx | 15.0 | 13.4 | 26.6 | -14.10 | +0.34 | 1.21% |
| ratio_0.9 | N0 | 17.4 | 13.4 | 38.3 | -2.43 | +0.14 | 0.65% |
| ratio_0.9 | N0 unseen | 19.4 | 15.6 | 40.2 | -0.54 | +0.42 | 1.77% |
| ratio_1.1 | V1 | 19.0 | 14.8 | 41.0 | +0.00 | +0.62 | 0.00% |
| ratio_1.1 | A0 | 18.1 | 14.8 | 36.8 | -4.22 | +0.93 | 0.95% |
| ratio_1.1 | A0x | 17.5 | 14.8 | 34.7 | -6.36 | +1.01 | 0.95% |
| ratio_1.1 | Bx | 16.3 | 14.8 | 27.8 | -13.24 | +1.50 | 1.04% |
| ratio_1.1 | N0 | 18.5 | 14.8 | 38.8 | -2.25 | +0.63 | 0.65% |
| ratio_1.1 | N0 unseen | 19.7 | 16.0 | 39.8 | -1.17 | +0.09 | 1.50% |
| front_grip_0.9 | V1 | 17.9 | 13.5 | 40.3 | +0.00 | -0.08 | 0.00% |
| front_grip_0.9 | A0 | 16.8 | 13.5 | 35.7 | -4.63 | -0.18 | 1.51% |
| front_grip_0.9 | A0x | 16.3 | 13.5 | 33.5 | -6.77 | -0.11 | 1.51% |
| front_grip_0.9 | Bx | 15.2 | 13.6 | 26.9 | -13.42 | +0.63 | 1.65% |
| front_grip_0.9 | N0 | 17.3 | 13.6 | 38.0 | -2.31 | -0.13 | 1.11% |
| front_grip_0.9 | N0 unseen | 18.5 | 14.7 | 39.3 | -1.04 | -0.47 | 2.20% |
| front_grip_1.1 | V1 | 17.6 | 12.7 | 41.0 | +0.00 | +0.66 | 0.00% |
| front_grip_1.1 | A0 | 16.9 | 12.8 | 37.8 | -3.26 | +1.93 | 0.54% |
| front_grip_1.1 | A0x | 16.3 | 12.8 | 35.7 | -5.32 | +2.09 | 0.54% |
| front_grip_1.1 | Bx | 14.6 | 12.8 | 27.1 | -13.97 | +0.82 | 0.82% |
| front_grip_1.1 | N0 | 17.3 | 12.8 | 39.8 | -1.27 | +1.66 | 0.29% |
| front_grip_1.1 | N0 unseen | 18.8 | 14.6 | 40.2 | -0.80 | +0.51 | 1.04% |

No simulated turn has |sideways speed| above forward speed, at the fit or under any of the four changes (gripping 0, sliding 0; equal to V1's saved table). No arm's sliding row moves by more than 3: no cliff.

### T9. Seeds

| Arm | Seed | All | Gentle | Medium | Near limit | Dir. change | Gripping | Sliding | Runs 0.3 s+ | All, minus V1 | Sliding, minus V1 | Gripping, minus V1 | Unflagged dir. change, minus V1 | Hold in gripping turns |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| V1 | 814 | 17.2 | 11.4 | 11.2 | 12.9 | 24.7 | 12.4 | 40.4 | 55.9 |  |  |  |  |  |
| V1 | 815 | 17.2 | 11.5 | 11.3 | 12.9 | 24.7 | 12.4 | 40.5 | 56.0 |  |  |  |  |  |
| V1 | 816 | 17.2 | 11.4 | 11.2 | 12.9 | 24.8 | 12.4 | 40.5 | 56.0 |  |  |  |  |  |
| A0 | 814 | 16.1 | 11.4 | 11.2 | 12.8 | 22.3 | 12.4 | 35.9 | 47.8 | -1.07 (-1.52 to -0.66) | -4.53 (-6.20 to -2.93) | +0.02 (-0.02 to +0.06) | +0.19 (+0.01 to +0.48) | 1.07% |
| A0 | 815 | 16.0 | 11.5 | 11.3 | 12.8 | 22.2 | 12.4 | 35.5 | 48.2 | -1.14 (-1.57 to -0.73) | -5.01 (-6.43 to -3.68) | +0.07 (-0.01 to +0.17) | +0.21 (-0.03 to +0.53) | 1.46% |
| A0 | 816 | 16.1 | 11.4 | 11.2 | 12.9 | 22.4 | 12.4 | 36.0 | 48.2 | -1.04 (-1.49 to -0.62) | -4.44 (-6.11 to -2.84) | +0.05 (-0.00 to +0.12) | +0.20 (+0.01 to +0.49) | 1.20% |
| A0b | 814 | 15.6 | 11.3 | 11.2 | 12.8 | 21.3 | 12.4 | 34.1 | 44.5 | -1.54 (-2.18 to -0.91) | -6.28 (-8.60 to -3.96) | +0.01 (-0.04 to +0.08) | +0.20 (-0.02 to +0.51) | 1.07% |
| A0b | 815 | 15.5 | 11.5 | 11.3 | 12.8 | 21.1 | 12.4 | 33.5 | 44.7 | -1.63 (-2.25 to -1.03) | -6.94 (-8.98 to -4.94) | +0.06 (-0.05 to +0.19) | +0.20 (-0.12 to +0.57) | 1.46% |
| A0b | 816 | 15.7 | 11.3 | 11.2 | 12.8 | 21.4 | 12.4 | 34.3 | 44.8 | -1.48 (-2.12 to -0.88) | -6.15 (-8.47 to -3.83) | +0.04 (-0.03 to +0.13) | +0.18 (-0.05 to +0.50) | 1.20% |
| A0x | 814 | 15.5 | 11.3 | 11.2 | 12.8 | 21.1 | 12.4 | 33.6 | 43.5 | -1.64 (-2.34 to -0.98) | -6.75 (-9.29 to -4.23) | +0.02 (-0.04 to +0.10) | +0.22 (-0.02 to +0.56) | 1.07% |
| A0x | 815 | 15.3 | 11.4 | 11.3 | 12.8 | 20.7 | 12.4 | 32.6 | 44.0 | -1.83 (-2.52 to -1.17) | -7.85 (-9.88 to -5.85) | -0.01 (-0.08 to +0.06) | +0.05 (-0.13 to +0.28) | 1.26% |
| A0x | 816 | 15.6 | 11.3 | 11.2 | 12.8 | 21.2 | 12.4 | 33.7 | 44.0 | -1.61 (-2.29 to -0.97) | -6.73 (-9.16 to -4.26) | +0.02 (-0.05 to +0.09) | +0.15 (-0.07 to +0.46) | 1.20% |
| N0 | 814 | 16.6 | 11.4 | 11.2 | 12.9 | 23.5 | 12.4 | 38.1 | 51.2 | -0.51 (-0.81 to -0.23) | -2.26 (-3.35 to -1.09) | +0.05 (+0.00 to +0.13) | +0.22 (+0.02 to +0.52) | 0.63% |
| N0 | 815 | 16.7 | 11.5 | 11.3 | 12.8 | 23.7 | 12.4 | 38.4 | 52.3 | -0.49 (-0.73 to -0.29) | -2.08 (-2.70 to -1.51) | +0.04 (-0.00 to +0.09) | +0.12 (+0.00 to +0.28) | 0.43% |
| N0 | 816 | 16.7 | 11.4 | 11.2 | 12.8 | 23.5 | 12.4 | 38.3 | 51.4 | -0.53 (-0.84 to -0.24) | -2.22 (-3.31 to -1.01) | +0.03 (-0.02 to +0.08) | +0.17 (-0.01 to +0.48) | 0.51% |
| N0 unseen | 814 | 18.3 | 11.4 | 11.2 | 12.9 | 26.0 | 14.1 | 39.7 | 53.0 | +1.13 (+0.16 to +2.30) | -0.65 (-2.33 to +1.63) | +1.78 (+0.64 to +3.05) | +3.18 (+1.23 to +5.43) | 1.83% |
| N0 unseen | 815 | 18.2 | 11.5 | 11.3 | 12.9 | 26.0 | 14.0 | 39.7 | 52.7 | +1.02 (+0.10 to +2.14) | -0.78 (-2.83 to +1.59) | +1.67 (+0.55 to +2.98) | +3.01 (+1.01 to +5.44) | 1.40% |
| N0 unseen | 816 | 18.0 | 11.4 | 11.2 | 12.9 | 25.6 | 13.8 | 39.6 | 53.1 | +0.78 (-0.02 to +1.76) | -0.91 (-2.70 to +1.24) | +1.46 (+0.45 to +2.60) | +2.63 (+0.90 to +4.78) | 1.37% |
| C | 814 | 14.5 | 11.3 | 11.1 | 12.8 | 18.4 | 12.4 | 26.8 | 36.3 | -2.63 (-3.53 to -1.73) | -13.57 (-16.18 to -11.08) | +0.00 (-0.00 to +0.00) | +0.00 (-0.00 to +0.00) |  |
| C | 815 | 14.5 | 11.4 | 11.2 | 12.8 | 18.4 | 12.4 | 26.9 | 36.3 | -2.64 (-3.55 to -1.73) | -13.62 (-16.21 to -11.20) | +0.00 (+0.00 to +0.00) | +0.00 (+0.00 to +0.00) |  |
| C | 816 | 14.5 | 11.3 | 11.1 | 12.8 | 18.4 | 12.4 | 26.8 | 36.3 | -2.64 (-3.55 to -1.74) | -13.65 (-16.22 to -11.20) | +0.00 (+0.00 to +0.00) | +0.00 (+0.00 to +0.00) |  |
| Cx | 814 | 14.1 | 11.2 | 11.1 | 12.7 | 17.3 | 12.4 | 24.0 | 33.1 | -3.08 (-4.13 to -2.05) | -16.43 (-19.53 to -13.43) | +0.00 (-0.00 to +0.00) | +0.00 (-0.00 to +0.00) |  |
| Cx | 815 | 14.1 | 11.3 | 11.2 | 12.7 | 17.3 | 12.4 | 24.0 | 33.1 | -3.09 (-4.14 to -2.05) | -16.46 (-19.54 to -13.53) | +0.00 (+0.00 to +0.00) | +0.00 (+0.00 to +0.00) |  |
| Cx | 816 | 14.1 | 11.2 | 11.1 | 12.7 | 17.3 | 12.4 | 24.0 | 33.2 | -3.09 (-4.14 to -2.05) | -16.49 (-19.54 to -13.52) | +0.00 (+0.00 to +0.00) | +0.00 (+0.00 to +0.00) |  |

| Pair | Row | 814 | 815 | 816 |
|---|---:|---:|---:|---:|
| A0x minus A0 | all | -0.57 (-0.84 to -0.30) | -0.70 (-0.97 to -0.43) | -0.57 (-0.83 to -0.33) |
| A0x minus A0 | sliding | -2.22 (-3.31 to -1.11) | -2.84 (-3.76 to -1.89) | -2.30 (-3.28 to -1.31) |
| A0x minus A0 | runs 0.3 s or more | -4.31 (-6.16 to -2.68) | -4.15 (-5.72 to -2.67) | -4.12 (-5.58 to -2.63) |
| A0x minus A0 | gripping | +0.00 (-0.03 to +0.06) | -0.08 (-0.19 to -0.00) | -0.03 (-0.08 to +0.01) |
| A0x minus A0 | direction change, unflagged | +0.03 (-0.05 to +0.13) | -0.16 (-0.37 to -0.01) | -0.05 (-0.14 to +0.03) |
| A0b minus A0 | all | -0.47 (-0.69 to -0.25) | -0.49 (-0.69 to -0.29) | -0.44 (-0.65 to -0.25) |
| A0b minus A0 | sliding | -1.76 (-2.59 to -0.89) | -1.93 (-2.70 to -1.13) | -1.71 (-2.51 to -0.85) |
| A0b minus A0 | runs 0.3 s or more | -3.38 (-4.61 to -2.27) | -3.46 (-4.63 to -2.30) | -3.34 (-4.40 to -2.31) |
| A0b minus A0 | gripping | -0.00 (-0.03 to +0.03) | -0.01 (-0.04 to +0.03) | -0.01 (-0.04 to +0.02) |
| A0b minus A0 | direction change, unflagged | +0.01 (-0.05 to +0.08) | -0.01 (-0.10 to +0.07) | -0.02 (-0.09 to +0.05) |
| A0x minus A0b | all | -0.10 (-0.19 to -0.02) | -0.20 (-0.33 to -0.11) | -0.13 (-0.19 to -0.07) |
| A0x minus A0b | sliding | -0.47 (-0.84 to -0.10) | -0.91 (-1.45 to -0.45) | -0.58 (-0.90 to -0.30) |
| A0x minus A0b | runs 0.3 s or more | -0.93 (-1.71 to -0.16) | -0.70 (-1.49 to +0.05) | -0.78 (-1.42 to -0.12) |
| A0x minus A0b | gripping | +0.01 (-0.01 to +0.03) | -0.07 (-0.19 to +0.01) | -0.02 (-0.05 to +0.00) |
| A0x minus A0b | direction change, unflagged | +0.02 (-0.01 to +0.07) | -0.14 (-0.42 to +0.05) | -0.03 (-0.07 to -0.00) |
| N0 minus A0 | all | +0.55 (+0.30 to +0.84) | +0.65 (+0.39 to +0.93) | +0.51 (+0.25 to +0.79) |
| N0 minus A0 | sliding | +2.26 (+1.04 to +3.73) | +2.94 (+1.91 to +4.10) | +2.22 (+1.08 to +3.54) |
| N0 minus A0 | runs 0.3 s or more | +3.33 (+1.22 to +5.86) | +4.14 (+2.46 to +6.01) | +3.26 (+1.40 to +5.44) |
| N0 minus A0 | gripping | +0.03 (-0.01 to +0.09) | -0.03 (-0.09 to +0.02) | -0.03 (-0.06 to +0.01) |
| N0 minus A0 | direction change, unflagged | +0.03 (-0.06 to +0.13) | -0.09 (-0.26 to +0.05) | -0.03 (-0.10 to +0.04) |
| N0 unseen minus N0 | all | +1.64 (+0.69 to +2.70) | +1.51 (+0.54 to +2.70) | +1.31 (+0.55 to +2.21) |
| N0 unseen minus N0 | sliding | +1.62 (+0.37 to +3.04) | +1.29 (-0.68 to +3.63) | +1.31 (+0.01 to +2.60) |
| N0 unseen minus N0 | runs 0.3 s or more | +1.86 (-0.01 to +3.85) | +0.37 (-1.25 to +1.82) | +1.63 (-0.06 to +3.37) |
| N0 unseen minus N0 | gripping | +1.73 (+0.62 to +2.96) | +1.64 (+0.53 to +2.90) | +1.43 (+0.45 to +2.56) |
| N0 unseen minus N0 | direction change, unflagged | +2.96 (+1.07 to +5.19) | +2.89 (+0.95 to +5.24) | +2.46 (+0.70 to +4.56) |

### T10. Truncation test (seed 814, frozen rules)

Output up to the cut fix from cut inputs against the full run. Form 1: V1's arrays as given. Form 2: V1 re-simulated on inputs cut two fixes after the cut, on the full turn's integration grid. Form 3 (not a criterion): the same with the grid the harness lays on the cut turn.

| Draw | Arm | Cuts | with a hold before the cut | Form 1 failures | largest difference | Form 2 failures | largest difference | Form 3: cuts where the output moves | median move, deg/s | largest, deg/s | latched state changed |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| header's draw: 300 random cuts | A0x | 300 | 9 | 0 | 0e+00 | 0 | 4e-15 | 175 | 0.0001 | 0.005 | 0 |
| header's draw: 300 random cuts | Bx | 300 | 11 | 0 | 0e+00 | 0 | 4e-15 | 175 | 0.0001 | 0.005 | 0 |
| header's draw: 300 random cuts | N0 | 300 | 5 | 0 | 0e+00 | 0 | 4e-15 | 175 | 0.0001 | 0.005 | 0 |
| added: cuts inside or after a hold | A0x | 290 | 290 | 0 | 0e+00 | 0 | 0e+00 | 178 | 0.0002 | 29.453 | 3 |
| added: cuts inside or after a hold | Bx | 300 | 300 | 0 | 0e+00 | 0 | 0e+00 | 194 | 0.0002 | 7.215 | 2 |
| added: cuts inside or after a hold | N0 | 267 | 267 | 0 | 0e+00 | 0 | 0e+00 | 167 | 0.0003 | 40.732 | 2 |

Forms 1 and 2 pass for A0x, Bx and N0. Form 3 shows a property of V1 as shipped: its integration step depends on the window's length, so V1's yaw before the cut moves (median 0.0001 to 0.0003 deg/s, up to 0.1 deg/s in V1's state), and in 7 of 857 cuts inside a hold that is enough to change a hold decision.

### Predictions and kills against results (seed 814 unless said)

| Author | Statement (as read in the header) | Result | Verdict | Clause applies to |
|---|---|---|---|---|
| Physics E1, kill 1 | A0x minus A0 on sliding not below -1.0 | -2.22 (-3.31 to -1.11); 815: -2.84; 816: -2.30 | not fired | a miss only |
| Physics E1, kill 2 | gripping worse than V1 by more than 0.1 | +0.02 (-0.04 to +0.10); -0.01; +0.02 | not fired | hit and miss alike |
| Physics E1, kill 3 | unflagged direction changes worse than V1 by more than 0.3 | +0.22 (-0.02 to +0.56); +0.05; +0.15 | not fired | hit and miss alike |
| Physics E1, A0x (hit on every row but near limit) | sliding -5.5 to -8.0 | -6.75 | hit | |
| | runs of 0.3 s or more -9.5 to -14 | -12.34 | hit | |
| | direction change -2.9 to -4.2 | -3.59 | hit | |
| | all -1.3 to -1.9 | -1.64 | hit | |
| | gripping within 0.1 | +0.02 | hit | |
| | gentle, medium, near limit within 0.1 | -0.095, +0.003, -0.102 | gentle and medium hit; near limit missed by 0.002 (a gain) | |
| Physics E1, Bx | sliding -11 to -13.5; all -2.3 to -3.0 | -14.13; -3.02 | missed, both better than the range | |
| Physics E1, Cx | known answer 24.0 and 14.08 | 23.96 and 14.080 | reproduced | |
| Physics E2, A0n | within 0.5 of A0 on the sliding row | +2.26 (+1.04 to +3.73) | missed | |
| Physics E2, kill | A0n loses more than 1.0 of A0's -4.5 | +2.26; 815: +2.94; 816: +2.22 | **fired** on all three seeds | a miss in that direction only |
| Validation E2, N0 | all -1.0 (-1.4 to -0.6) | -0.51 | missed | |
| | gripping 0.0 (-0.05 to +0.05) | +0.051 | missed by 0.001 | |
| | sliding -4.2 (-5.5 to -3.0) | -2.26 | missed | |
| | hold in gripping turns 1.0 to 1.5% | 0.63% | missed, lower | |
| Validation E2, N0 unseen | all -0.7 (-1.1 to -0.3) | +1.13 | missed | |
| | gripping 0.0 to +0.1 | +1.78 | missed | |
| | sliding -3.0 (-4.5 to -1.5) | -0.65 | missed | |
| | hold in gripping turns up to 3% | 1.83% | hit | |
| Validation E2, kill 1 | circuit unseen, sliding difference weaker than -2.3 | -0.65; 815: -0.78; 816: -0.91 (N0 seen: -2.26, -2.08, -2.22) | **fired** on all three seeds | a miss |
| Validation E2, kill 2 | hold in more than 2% of gripping turns pooled on any seed | 1.83%, 1.40%, 1.37% (N0 seen: 0.63%, 0.43%, 0.51%) | not fired | hit and miss alike |
| Mine, A0x | all -1.4 (-1.8 to -1.1); gripping 0.0 to +0.08; sliding -6.0 (-7.5 to -4.8); runs -10 (-13 to -8); unflagged direction changes +0.25 (+0.10 to +0.45); hold 0.9 to 1.6% | -1.64; +0.02; -6.75; -12.34; +0.22; 1.07% | hit | |
| Mine | A0x minus A0 on sliding -1.5 (-3.0 to -0.3) | -2.22 | hit | |
| Mine, A0b | sliding against A0 -0.8 (-1.6 to -0.2) | -1.76 | missed, larger gain | |
| Mine, Bx | all -2.5 (-2.9 to -2.2); sliding -11.5 (-13 to -10.3); runs -17.5 (-20 to -15.5) | -3.02; -14.13; -23.80 | missed, all better; gripping, unflagged direction changes and holds inside | |
| Mine, N0 | all -1.0 (-1.2 to -0.8); sliding -4.3 (-5.0 to -3.5); runs -7.8 (-9 to -6.5); hold 1.0 to 1.6% | -0.51; -2.26; -4.70; 0.63% | missed; unflagged direction changes (+0.22) inside | |
| Mine, N0 unseen | all -0.75; gripping 0.0 to +0.1; sliding -3.2 (-4.3 to -2.0) | +1.13; +1.78; -0.65 | missed | |
| Mine, A0x unseen | all -1.0; sliding -4.3 (-6.0 to -2.8) | +2.18; -0.35 | missed | |
| Mine | truncation: no failure in forms 1 and 2; form 3 moves V1 in most cuts | 0 failures; 175 of 300 cuts | hit | |
| Mine | no arm shows 14 | A0x 15.5 (14.0 to 16.9) | hit | |

I put physics's kill 1 at one chance in three and validation's kill 1 at one in five. The first did not fire and the second did; I agreed with physics that N0 would stay within 0.5 of A0; it moved by more than four times that.

**Ruling 7, all turns with 95% interval:** A0x 15.52 (14.05 to 16.95); Bx 14.13 (12.96 to 15.30); Cx 14.08 (12.93 to 15.24); N0 16.64 (14.82 to 18.44); N0 unseen 18.29 (16.17 to 20.27). 14, 12 and 10 are "not shown" by every arm (no point value is at or below 14).

## 4. Limits

- **A0x is a change of the exit.** The claim tested was a three-part shape; for A0 the fit dates chose, in 9 of 9 fits, no ramp, no persistence and the 0.32 s blend. The release moved too: the release threshold was raised to the entry threshold in 8 of 9 fits (all but seed 814, rotation 1), the return band is 10 deg/s in 2 of 9, and seed 815's rotation 2 also changed the entry threshold and count. So A0x minus A0b (-0.47) is a longer blend with an earlier release, not the blend alone. Two choices of mine may weigh on that: ramp fixes count as "hold applied" against the 1.25% cap, which charges the soft entry for every turn it touches; and only ramp widths 0.2 and 0.4 of score were offered. On arm B a ramp was chosen in 1 of the 3 fits and in 4 of the 9 circuit-unseen fits; the persistence of the latch was never chosen by any arm.
- **The blend length is at the edge of its grid** (0.32 s in 9 of 9 fits of A0x, 3 of 3 of Bx, and 16 of the 18 circuit-unseen fits of A0 and B). A longer blend was not offered, so the best length is not known.
- **A0x is still a replay arm.** It starts with the driver's opposite lock (first applied fix 0.76 s after the measured onset, median) and reads the recorded steering and speed. The shape changes the exit only.
- **N0 says bank and grade matter to the recogniser, not why.** They can mark a corner, and they can carry physics that V1's own equations (which keep bank and grade) do not use fully. Which of the two columns matters was not separated. N0's operating points are also more cautious (hold in 0.43 to 0.63% of gripping turns against A0's 1.07 to 1.46%).
- **Circuit unseen is three circuits.** Holding one out also removes 3 to 11 of the 16 to 20 fit dates (8 to 16 left). V1's own fit, and the trailing reference built from V1's yaw, have seen every circuit. The failure is one circuit, Fuji, on its 7 check dates; why Fuji's direction changes are taken for opposite lock was not investigated. Its candidate fixes are not far outside the other two circuits' inputs: in any one input at most 5% of them lie outside the central 99% of the other two (rotation 1's fit frame, seed 814).
- **A hold in a true direction change is expensive.** 73 turns add 148% to the squared error of 1,045. The pooled cap on holds in gripping turns does not see this: N0 unseen stays under 2% pooled while it is worse than V1.
- **A0 with the circuit seen already holds in 2.3 to 3.4% of Fuji's gripping turns**, at small cost (gripping +0.06 to +0.25 there).
- **Bx reads the steering 1 s ahead** and is evidence only, as the slate says.
- **One learner, one cap.** A different learner, a cap by circuit or a rule in closed form (W2) may travel differently; none was tried here.
- **Truncation form 3:** V1's own output depends a little on the window's length through the harness's integration grid. Forms 1 and 2 show the hold adds no look-ahead of its own beyond V1's.

## 5. Nonblockers (one line each, not investigated)

- `harness.prepare` lays the integration grid from the first to the last time of the window, so the step, and V1's yaw by up to 0.1 deg/s, change with the window's length.
- V1's state at a fix reads the recorded speed up to two fixes ahead (centred difference of speed, grid interpolated onto the fixes).
- Y3's saved debug rule (`r4/y3/rules/debug_A0.pkl`) carries an operating point other than the one a rebuild under the current cap gives (cause not investigated); its selection table is reproduced exactly and no scored number uses it.
- The fix spacing is 0.031 to 0.050 s on the debug turns probed, not a constant 0.04 s; the flag's run lengths count fixes at 0.04 s.
