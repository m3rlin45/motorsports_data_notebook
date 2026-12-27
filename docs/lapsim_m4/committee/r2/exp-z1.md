# Experiment Z1 (round 2): load law crossed with the loss

## 1. Header (written 2026-12-25T17:01:31Z, before any run; frozen)

Experimenter x2, worktree `m4-x2` at commit 81f33cfaea31, 8 worker processes. No model code is changed: every arm is a harness option.

**Mechanism under test.** The load law (exponents 0.5, "A") and a loss that mirrors the score correct different errors: A removes the
swing of balance with braking, the score-matched loss gives gentle turns weight in the fit. Their gains on gentle turns should add.

**From the slate (copied).**
> Rotations 1 to 3. Arms: shipped-pooled; shipped-score; A-pooled; A-score. All parameters free, 8 stable starts. Protocol tables.
> Predictions. Validation: A-score gentle margin pooled over 27 check dates at most +0.06 (at most +0.21 with two se); gentle lower
> than A-pooled in 3 of 3 rotations by at least 0.04; near-limit and direction-change margins rise by under 0.15 against A-pooled
> and stay below zero by more than two se. Numerics: the two gains add.
> Kill: A-score minus A-pooled on gentle above -0.02; or near-limit or direction-change margin plus two se above +0.25.
> Amendment: Also reproduce the standard control of round 1 on rotation 1 (loss 3.335) before anything else. Numerics's prediction
> "the two gains add" means: A-score minus A-pooled on gentle check RMSE is at least half of shipped-score minus shipped-pooled,
> in every rotation.

**Primary number.** A-score's gentle margin pooled over the 27 check dates (predicted at most +0.06 deg/s).

**Settings.** `h.dev()`; rotations 1, 2, 3 (check groups G1, G2, G3). Fit draw `h.draw(fit_df, 40, 814)` (480 turns), the same for all four arms
of a rotation. Fits through `c.fit(draw, opt, loss=..., starts=[one start], workers=1)`, 8 at a time: shipped bounds, tanh, `max_nfev` 200,
all ten parameters free, the 8 stable starts (asserted equal to `h.stable_starts`). "shipped" = `h.SHIPPED`, "A" = `c.A`; "pooled" = pooled
squared error, "score" = the score-matched loss of `c.score_labels`. Formula refitted per rotation with `h.formula_fit(fit_df)`.
**Control on this draw: shipped-pooled.** Gates: (1) round 1's standard control on rotation 1 (`h.draw(fit_df, 20, 814)`, `max_nfev` 100) must
give loss 3.335, rear grip 2.000, rear stiffness 45.000, run and checked before anything else; (2) A-score on rotation 1 must match
`candidate.py`'s reference (objective 2.5942, rear grip 1.476, 58 / 49 extremes at front grip +10% on the fit / check frame). If either fails I stop.
Order of work: A-score rotation 1 first (gate 2), then rotation by rotation, arms in the slate's order.

**Definitions fixed now.** Selected fit = the start with the lowest value of its own objective, whatever its bounds or extremes.
- *Fit draw*: the 480 fit turns. *Fit frame* / *check frame*: all development turns on the rotation's fit / check dates.
- *Check RMSE*: yaw RMSE per date and turn type on the check frame. *Margin*: per-date paired difference, model minus formula.
  *Pooled*: over the 27 check dates, each date in the rotation that checks it (fewer where a date lacks a type); se = sd / sqrt(dates).
- Validation, one verdict each: (a) A-score pooled gentle margin at most +0.06; (b) the same plus two se at most +0.21; (c) mean over check dates
  of gentle RMSE, A-score minus A-pooled, at most -0.04 in each of the three rotations (the pooled paired difference is reported beside it);
  (d) pooled paired difference A-score minus A-pooled below +0.15 for near limit and for direction change; (e) A-score pooled margin plus
  two se below 0 for near limit and for direction change.
- Numerics: gain = gentle check RMSE (mean over dates) under the pooled loss minus under the score loss, per rotation. Met when the gain under A
  is at least half the gain under the shipped law in all three rotations. A rotation whose shipped gain is zero or negative is "not testable"
  and is reported as such; the verdict then rests on the others and says so.
- Kill clause 1: pooled paired gentle difference A-score minus A-pooled above -0.02. Clause 2: A-score pooled margin plus two se above +0.25
  for near limit or direction change.
- The two objectives are not comparable, so every selected fit reports both its pooled RMSE and its score objective on the draw.
- Extremes (|sideways speed| above forward speed), bound hits (within 0.5%, `c.bounds_hit`) and agreement of starts (`c.reaching`, `c.spread`)
  are reported as the charter's "not a pass" facts; they are not kills of Z1. Nonfinite output is rejected and reported.
- Contrasts reported: each arm against the formula and against shipped-pooled; A-score against A-pooled; shipped-score against shipped-pooled.

---

## 2. Verdicts

Gates: (1) round 1's control on rotation 1 gave 3.335 on all 8 starts, rear grip 2.000, rear stiffness 45.000. (2) A-score on rotation 1 gave
objective 2.5942, rear grip 1.476, rear stiffness 35.8 to 38.8 over its starts, and 58 / 49 extremes at front grip +10% on the fit / check frame:
`candidate.py`'s reference exactly (objective and rear grip were checked while the other fits ran, the extremes at evaluation). All 96 starts ended on tolerance (most evaluations used: 165 of 200), none was rejected, no output was nonfinite.
The draws hold 476 / 476 / 468 turns, not 480 (some cells have fewer than 40 turns). Rotations are written r1 / r2 / r3; units deg/s.

| # | Prediction (by) | Verdict | Numbers |
|---|---|---|---|
| a | A-score gentle margin pooled over 27 check dates at most +0.06 (validation) | **met** | -0.053 (se 0.050); by rotation -0.199 / +0.038 / +0.060 |
| b | the same plus two se at most +0.21 (validation) | **met** | +0.048 |
| c | gentle lower than A-pooled by at least 0.04 in 3 of 3 rotations (validation) | **met** | -0.060 / -0.197 / -0.209 (se 0.038 / 0.037 / 0.033); pooled -0.144 (0.025) |
| d | near-limit and direction-change margins rise by under 0.15 against A-pooled (validation) | **met** on the pooled reading, as registered | near limit +0.015 (0.027), by rotation +0.085 / -0.065 / -0.003; direction change +0.101 (0.027), plus two se +0.155, by rotation +0.177 (0.038) / +0.057 / +0.033: r1 alone exceeds 0.15 |
| e | those two margins stay below zero by more than two se (validation) | **met** | near limit -0.447 (0.037), plus two se -0.372; direction change -0.840 (0.070), plus two se -0.700 |
| f | the two gains add: gentle gain of the score loss under A at least half of its gain under the shipped law, in every rotation (numerics) | **not met** (2 of 3) | gain under A 0.060 / 0.197 / 0.209; under shipped 0.136 / 0.287 / 0.243; ratio 0.44 / 0.69 / 0.86 (pooled 0.144 against 0.214, 0.67). The miss is r1: 0.060 (se 0.038) against a threshold of 0.068, half of 0.136 (se 0.052), on 11 dates. No rotation was "not testable" |

| Kill clause | Fired? | Numbers |
|---|---|---|
| 1. A-score minus A-pooled on gentle above -0.02 | **not fired** | -0.144 (se 0.025), negative in 3 of 3 rotations |
| 2. Near-limit or direction-change margin plus two se above +0.25 | **not fired** | -0.372 and -0.700 |

**No kill criterion fired.** Not a kill of Z1, but the charter's "not a pass": every arm has a fitted value on a bound or extreme turns at front
grip +10%, and A-score has the most extremes (657 on the fit frames, 376 on the check frames).

## 3. Results

**Selected fits**, r1 / r2 / r3. "Own objective" is what the arm minimized; the next two columns put all arms on both scales, on the fit draw.
No start stopped at the budget. Front grips and stiffnesses (none on a bound), every start and the full spread tables: `z1/tables.md`, `z1/summary_full.md`.

| arm | own objective | pooled RMSE on the draw | score objective on the draw | ratio | delay (s) | rear grip | rear stiffness | within 0.5% of a bound | starts within 1% of best | largest parameter range among starts within 1% |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| shipped-pooled | 3.693 / 3.979 / 3.834 | 3.693 / 3.979 / 3.834 | 2.793 / 2.902 / 2.771 | 14.07 / 14.06 / 14.32 | 0.107 / 0.117 / 0.119 | 2.000 / 2.000 / 2.000 | 45.00 / 45.00 / 45.00 | both / both / both | 8/8, 6/8, 8/8 | 0.1% (front grip C) / 0.1% (front stiffness C) / 12.2% (front grip C) |
| shipped-score | 2.732 / 2.836 / 2.735 | 3.744 / 4.032 / 3.865 | 2.732 / 2.836 / 2.735 | 15.25 / 14.98 / 15.14 | 0.080 / 0.089 / 0.099 | 2.000 / 2.000 / 2.000 | 45.00 / 45.00 / 45.00 | both / both / both | 8/8, 4/8, 8/8 | 0.1% (front stiffness C) / 0.0% (front grip B) / 9.7% (front grip C) |
| A-pooled | 3.615 / 3.882 / 3.756 | 3.615 / 3.882 / 3.756 | 2.638 / 2.702 / 2.628 | 15.10 / 14.97 / 14.91 | 0.083 / 0.104 / 0.090 | 1.494 / 1.482 / 1.447 | 30.16 / 45.00 / 29.68 | none / rear stiffness / none | 8/8, 8/8, 8/8 | 2.4% (rear stiffness) / 0.3% (rear grip) / 13.0% (rear grip) |
| A-score | 2.594 / 2.648 / 2.590 | 3.657 / 3.929 / 3.787 | 2.594 / 2.648 / 2.590 | 15.68 / 15.31 / 15.42 | 0.062 / 0.071 / 0.074 | 1.476 / 1.407 / 1.369 | 38.44 / 44.99 / 38.26 | none / rear stiffness / none | 8/8, 8/8, 8/8 | 8.0% (rear stiffness) / 0.6% (rear grip) / 6.9% (rear stiffness) |

- Rear grip: the shipped law keeps it on the bound 2.000 under both losses; under A it is free and lower with the score loss (1.37 to 1.48) than with the pooled loss (1.45 to 1.49).
- Rear stiffness under A is on its bound in r2 under both losses and ranges 8.0% (r1) and 6.9% (r3) among A-score's starts within 1% of the best.
- Ratio rises with each change: 14.1 to 14.3 (shipped-pooled), 15.0 to 15.3 (shipped-score), 14.9 to 15.1 (A-pooled), 15.3 to 15.7 (A-score).
- A-pooled r3: the selected fit (rear grip 1.447) comes from 1 of 8 starts; the other seven sit at rear grip 1.64 to 1.66 with an objective 0.20% higher.
  It is the reference for rows c, d and f in r3, and its 133 fit-frame extremes at front grip +10% belong to that one start.
- Shipped r2: 2 of 8 pooled starts and 4 of 8 score starts end more than 1% above the best. Shipped r3 has two solutions within 1% (front grip C differs by 10 to 12%).

**Extreme turns** (|sideways speed| above forward speed), total (r1 / r2 / r3). Fit frames 4,498 / 5,693 / 5,145 turns, check frames 3,170 / 1,975 / 2,523.
No arm has an extreme at the fit on any frame or draw. With ratio x0.9: one check-frame turn each for shipped-score and A-score (r3). Ratio x1.1 and front grip x0.9: none.

| arm | fit frame: at the fit | fit frame: front grip x1.1 | check frame: at the fit | check frame: front grip x1.1 | draw: at the fit, front grip x1.1 |
|---|---:|---:|---:|---:|---:|
| shipped-pooled | 0 (0 / 0 / 0) | 6 (3 / 2 / 1) | 0 (0 / 0 / 0) | 8 (0 / 0 / 8) | 0,1 / 0,2 / 0,0 |
| shipped-score | 0 (0 / 0 / 0) | 16 (7 / 5 / 4) | 0 (0 / 0 / 0) | 15 (5 / 0 / 10) | 0,2 / 0,4 / 0,0 |
| A-pooled | 0 (0 / 0 / 0) | 158 (25 / 0 / 133) | 0 (0 / 0 / 0) | 44 (14 / 0 / 30) | 0,3 / 0,0 / 0,11 |
| A-score | 0 (0 / 0 / 0) | 657 (58 / 145 / 454) | 0 (0 / 0 / 0) | 376 (49 / 70 / 257) | 0,12 / 0,26 / 0,63 |

Under A-score 160 of the 657 fit-frame extremes are in windows losing under 10 m/s of speed (shipped arms: none; A-pooled: 4). By speed-drop bin: `z1/tables.md`.

**Check RMSE**, mean over check dates, r1 / r2 / r3 (11 / 9 / 7 dates).

| arm | gentle | medium | near limit | direction change | all |
|---|---:|---:|---:|---:|---:|
| shipped-pooled | 1.368 / 1.556 / 1.383 | 2.106 / 2.076 / 2.253 | 3.022 / 2.852 / 2.801 | 5.530 / 5.895 / 4.857 | 3.472 / 3.623 / 3.549 |
| shipped-score | 1.232 / 1.270 / 1.140 | 2.041 / 1.848 / 2.118 | 3.158 / 2.851 / 2.820 | 5.728 / 5.943 / 5.012 | 3.572 / 3.586 / 3.632 |
| A-pooled | 1.215 / 1.333 / 1.225 | 1.912 / 1.968 / 2.015 | 2.815 / 2.658 / 2.585 | 5.485 / 5.832 / 4.654 | 3.337 / 3.498 / 3.318 |
| A-score | 1.156 / 1.136 / 1.015 | 1.876 / 1.780 / 1.869 | 2.900 / 2.593 / 2.583 | 5.662 / 5.889 / 4.687 | 3.426 / 3.469 / 3.311 |
| formula | 1.355 / 1.098 / 0.956 | 2.145 / 1.939 / 1.973 | 3.378 / 3.041 / 2.983 | 6.503 / 6.806 / 5.437 | 3.942 / 3.989 / 3.803 |

**Paired differences on check dates**, pooled over 27 dates (26 for near limit and direction change): mean (se), sign of the mean in r1, r2, r3, [mean plus two se].

| pair | gentle | medium | near limit | direction change | all |
|---|---:|---:|---:|---:|---:|
| shipped-pooled minus formula | +0.269 (0.092) +++ [+0.452] | +0.102 (0.084) -++ [+0.271] | -0.258 (0.074) --- [-0.110] | -0.848 (0.105) --- [-0.639] | -0.379 (0.053) --- [-0.273] |
| shipped-score minus formula | +0.055 (0.066) -++ [+0.187] | -0.036 (0.069) --+ [+0.102] | -0.195 (0.057) --- [-0.081] | -0.708 (0.104) --- [-0.499] | -0.329 (0.056) --- [-0.218] |
| A-pooled minus formula | +0.091 (0.071) -++ [+0.234] | -0.075 (0.069) -++ [+0.062] | -0.463 (0.056) --- [-0.351] | -0.941 (0.086) --- [-0.769] | -0.536 (0.042) --- [-0.451] |
| A-score minus formula | -0.053 (0.050) -++ [+0.048] | -0.190 (0.047) --- [-0.096] | -0.447 (0.037) --- [-0.372] | -0.840 (0.070) --- [-0.700] | -0.511 (0.031) --- [-0.450] |
| shipped-score minus shipped-pooled | -0.214 (0.032) --- [-0.150] | -0.138 (0.030) --- [-0.078] | +0.063 (0.030) +-+ [+0.122] | +0.140 (0.039) +++ [+0.218] | +0.050 (0.029) +-+ [+0.108] |
| A-pooled minus shipped-pooled | -0.178 (0.031) --- [-0.116] | -0.177 (0.030) --- [-0.117] | -0.205 (0.039) --- [-0.128] | -0.093 (0.041) --- [-0.010] | -0.156 (0.028) --- [-0.101] |
| A-score minus shipped-pooled | -0.322 (0.048) --- [-0.226] | -0.292 (0.045) --- [-0.202] | -0.190 (0.051) --- [-0.088] | +0.008 (0.057) +-- [+0.123] | -0.132 (0.037) --- [-0.058] |
| A-score minus A-pooled | -0.144 (0.025) --- [-0.094] | -0.115 (0.028) --- [-0.060] | +0.015 (0.027) +-- [+0.070] | +0.101 (0.027) +++ [+0.155] | +0.024 (0.021) +-- [+0.066] |

- By the protocol's rule (beyond two se, same sign in two rotations) the score loss lowers gentle and medium and raises direction change under both
  laws; near limit rises under the shipped law (+0.063) and not under A (+0.015).
- A-score against the control: gentle -0.322, medium -0.292, near limit -0.190, direction change +0.008 (0.057).
- Per rotation, A-score's margins are below zero in all types and rotations except gentle in r2 and r3 (+0.038 (0.087), +0.060 (0.102)).

**Steady bias on check dates, gentle turns** (predicted minus measured yaw on steady samples, mean over dates (se)); setups A / B / C have 9 / 13 / 5 dates. Near limit by setup: `z1/tables.md` T6; every type, setup and rotation: `z1/summary_full.md`.

| arm | gentle A | gentle B | gentle C | gentle, all setups | gentle, all setups, r1 / r2 / r3 |
|---|---:|---:|---:|---:|---:|
| shipped-pooled | +0.71 (0.27) | +0.96 (0.15) | +0.36 (0.16) | +0.77 (0.12) | +0.43 (0.19) / +1.05 (0.22) / +0.93 (0.16) |
| shipped-score | +0.30 (0.26) | +0.63 (0.12) | +0.17 (0.06) | +0.43 (0.11) | +0.10 (0.18) / +0.69 (0.17) / +0.62 (0.15) |
| A-pooled | +0.44 (0.27) | +0.71 (0.13) | +0.33 (0.05) | +0.55 (0.11) | +0.21 (0.17) / +0.81 (0.16) / +0.76 (0.16) |
| A-score | +0.17 (0.26) | +0.45 (0.12) | +0.13 (0.10) | +0.30 (0.11) | -0.01 (0.17) / +0.55 (0.15) / +0.46 (0.16) |
| formula | -0.11 (0.22) | +0.02 (0.14) | +0.16 (0.36) | +0.00 (0.11) | -0.19 (0.22) / +0.17 (0.17) / +0.09 (0.18) |

## 4. What this does and does not show

- On inner-validation dates the two changes together bring gentle turns level with the formula (-0.053, plus two se +0.048) while near limit and
  direction change stay well below it. All five of validation's clauses hold; the kill did not fire.
- The gains do not fully add on gentle turns: the score loss gains 0.144 under A against 0.214 under the shipped law, and in r1 less than half
  (0.44, a miss of 0.008 deg/s against standard errors of 0.04 to 0.05). The two separate gentle gains against the control sum to 0.392 (0.214 + 0.178); together they give 0.322.
- The score loss has a price in direction change under both laws (+0.10 under A, +0.14 shipped, same sign in 3 of 3); under A-score direction
  change is no better than the control (+0.008) though still 0.84 below the formula.
- With everything free, A-score is not a candidate: rear grip sits 1.37 to 1.48 with 58 / 145 / 454 fit-frame extremes at front grip +10%, more
  than A-pooled (25 / 0 / 133) and far more than the shipped arms (6 and 16 in total), and rear stiffness is on its bound in r2. Z2 and Z3 test the rear rules.
- Gentle steady bias under A-score is +0.30 over all setups (+0.55 and +0.46 in r2 and r3, +0.45 in setup B); the formula's is 0.00.
- Not shown: held-out or chronological dates; other draw seeds (814 only); whether the gentle result survives a fixed rear grip. The three rotations
  share fit dates, and per rotation the gentle margin rests on 7 to 11 dates (se 0.06 to 0.10).

## 5. Exploratory

- None beyond the tables.

## 6. Nonblockers

- `h.draw(fit_df, 40, 814)` returns 476 / 476 / 468 turns; the slate's "480" is nominal (X4 noted the same for rotation 1).

## 7. Wall time and what was not run

Header 17:01 UTC, report 17:33 UTC. Gate 85 s; 96 single-start fits 1,641 s on 8 processes (load average about 32 on the shared machine);
evaluation 136 s on 8 processes. Everything in Z1 and its amendment was run. No patch. Scripts and outputs in `r2/z1/`: `z1_fit.py`, `z1_eval.py`,
`z1_tables.py`, `fits/` (one JSON per start), `eval/` (per-turn tables, `per_date_check.csv`), `tables.md`, `summary_full.md`, logs.
