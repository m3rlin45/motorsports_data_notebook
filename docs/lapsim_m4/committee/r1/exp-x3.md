# Experiment X3: steady-state law and the steering ratio (experimenter x3)

## 1. Header (written 2026-12-25T15:28:49Z, before any run; frozen)

**Experiment.** X3 of `r1/slate.md`, parts (a) to (d), from numerics H3, validation H2, physics H3. Worktree `m4-x3` at 81f33cfaea31, no code change.
**Mechanism under test.** The pooled fit gets the steady steering law wrong at low lateral g (ratio too low, low-g understeer too small, front grip inside the used range), which is what makes gentle turns over-respond.

**Predictions on record (copied from the slate).**
- Numerics: from ratio 14 to 15.5 pooled training loss rises at most 2.5%, gentle check RMSE falls at least 15%, gentle steady bias below +0.5 deg/s.
- Physics: steer-space ratio 16.3 to 17.3; holding the ratio there costs more than 5% of medium plus near-limit RMSE under the shipped law and under 2% with p = q = 0.5.
- Validation: (a) yaw-space fit has front grip at or above 1.30 / 1.41 / 1.41 (A / B / C) with gentle steady bias inside 0.3 and near-limit inside 0.5 deg/s on check dates; (c) gives front grip above 1.09 / 1.21 / 1.21 and at least halves the gentle steady bias in A and B.

**Kill criteria (copied from the slate).** Numerics: pooled loss more than 4% above its minimum at ratio 15.5, or gentle falls under 8%. Validation: (a) cannot bring gentle inside 0.3 and near-limit inside 0.5 together; (c) keeps front grip below 1.09 / 1.21 / 1.21 with the bias down under 20%.

**Groups, seeds, control.** Development turns `h.dev()`. Rotations 1, 2, 3 of the protocol (check groups {0,1,6}, {2,3}, {4,8}; fit on the other two). Fit sample S = `h.draw(fit_df, 20, 814)` (240 turns); the only seed is 814. Control = the slate's standard fit `h.fit(S, h.SHIPPED)`: 8 stable starts, tanh, pooled squared error, shipped bounds, `max_nfev` 100. Rotation 1's control must give loss 3.335, rear grip 2.000, rear stiffness 45.000. Every variant uses the same rotation, the same check frame and (except (c), whose pool differs by design) the same S. Reference fit "A0": the standard fit with p = q = 0.5 on S, needed as the free-ratio reference of the p = q = 0.5 profile.

**Operational definitions, fixed now.**
- *Steady samples*: `h.steady_mask` (over 0.5 s from both ends, steering rate under 20 deg/s). *Steady bias*: predicted minus measured yaw rate aligned to turn direction on steady samples, averaged within a date, then over dates, with its standard error; for (a) the prediction is the law's (no replay), for fits it is the replay's. *Training loss*: pooled yaw RMSE on S, deg/s. *Check RMSE*: `h.daily` on the check frame (per-date RMSE, dates averaged).
- (a) *Primary law* is the flat, no-braking law written in both memos: steer = ratio * 57.3 * [L*r/u + (muf/cf)*atanh(g/muf) - (mur/cr)*atanh(g/mur)], inverted for yaw at the measured steering (no delay) and speed. Least squares on the pooled squared yaw error of all steady samples of all fit-frame turns (all four types). Free: one ratio, front grip and front stiffness per setup; rear held at 2.0 and 45; shipped bounds (ratio 3 to 30, front grip 0.6 to 2.0, front stiffness 3 to 45); 4 starts (ratio 13 or 16, front 1.283 / 30 or 1.6 / 20). Variant: one ratio per setup. The validation prediction and kill for (a) are judged on this law's steady bias on check dates. A *second form* (physics' quasi-steady helper `steady_law_yaw`, with the model's braking, load transfer and bank, shipped load law, started from the primary solution) is reported as exploratory and decides nothing.
- Steer-space regression (comparison only): steer = 57.3*ratio*L*r/u + K_setup * lateral g, no intercept, one ratio, on steady fit-frame samples with |inferred longitudinal g| under 0.1 and |lateral g| under 0.6.
- (b) Ratio fixed at each grid value, other nine parameters refitted on S with shipped bounds and `max_nfev` 100, under h.SHIPPED and under p = q = 0.5. Two starts per point: "W" = the same law's free fit (control or A0) with the ratio replaced; "G" = the stable-grid start with rear grip 1.9 and rear stiffness 40. "Medium plus near-limit RMSE" = pooled RMSE over the medium and near-limit turns of S. The cost of holding the ratio is relative to the same law's free fit and is judged at the grid points inside the predicted interval, 16.5 and 17.0 (both must satisfy the threshold); a linear interpolation at the measured steer-space ratio is exploratory.
- Numerics' clauses are read under the shipped law: loss(15.5) / loss(14) - 1 at most +2.5%; gentle check RMSE(15.5) / RMSE(14) - 1 at most -15%; gentle steady bias of the replay at ratio 15.5 on check dates (all setups) below +0.5 deg/s. Kill: loss(15.5) more than 4% above the lowest of the eight grid points and the control, or the gentle fall under 8%.
- (c) Pool = fit frame without windows whose `h.speed_drop` exceeds 15 m/s; S' = `h.draw(pool, 20, 814)`; standard fit; same check frame as the control. "Halves": |gentle steady bias| of (c) at most half the control's, per setup. Kill condition per setup: front grip below its threshold and |bias| reduced by under 20%; the kill fires if that holds for both A and B.
- (d) Ratio and each setup's understeer K = 57.3*ratio*(1/cf - 1/cr) from (a)'s primary shared-ratio fit are held. Fitted by simulation on S: delay, rear grip, rear stiffness, three front grips (shipped bounds); front stiffness tied, 1/cf = K/(57.3*ratio) + 1/cr. 8 starts: rear grip 1.6 or 1.9, rear stiffness 25 or 40, front grips all 1.283 or (a)'s values; delay 0.075. Under h.SHIPPED and p = q = 0.5. No prediction on record; reported against the control.
- *Rule over rotations.* A threshold statement "holds" when it holds for the mean over the three rotations and in at least two of the three; a statement about every setup must hold for each setup. A prediction is "met" when it holds; a kill "fires" when its condition holds. Per-rotation numbers are always shown.
- Protocol reporting (all starts, bound hits within 0.5%, extremes at the fit and with ratio and front grip changed by 10% on fit-frame and check turns by speed-drop bin, nonfinite values, steady bias by type and setup, per-date paired differences) is computed for every selected fit; the report keeps summaries and the full tables are in `r1/x3/`.
- Budget: 6 single-threaded processes. Order (a), (b), (c), (d); stop at about 60 minutes of wall time and list what was not run.

*(End of frozen header.)*

## Addendum from the chair (added 16:11 UTC, after the results below were written; no new run)

The chair appended an addendum to `r1/slate.md` at 15:27:59 UTC, before this header and before any run. I had read the slate before that, and received the addendum only after this report was complete. For X3 it says: "physics's ratio range is 16.0 to 17.5 and is judged on the yaw-space fit only; its cost prediction is a direction, not a size." The chair's message gives the direction: holding the ratio costs more under the shipped law than under p = q = 0.5. This replaces the physics prediction copied in the header; nothing else changes. The two physics rows of the verdict table are re-read from numbers already produced: the ratio is (a)'s primary one-ratio fit, and the direction is judged on medium plus near-limit RMSE over the free fit at the grid points inside the new range (16, 16.5 and 17), with the same rule over rotations. The readings under the superseded wording are kept in one line below the table.

## 2. Verdicts

Numbers are rotation 1 / 2 / 3, then the mean. "Check" = the rotation's check dates (11, 9 and 7 dates). Rule over rotations as frozen above.

| Prediction | By | Verdict | Numbers |
|---|---|---|---|
| Loss rises at most 2.5% from ratio 14 to 15.5 (shipped law, fit sample S) | numerics | **met** | +1.28 / +1.13 / +0.17%; mean +0.86% |
| Gentle check RMSE falls at least 15% from ratio 14 to 15.5 | numerics | **not met** | -6.8 / -9.6 / -14.6%; mean -10.3% (1.387 to 1.293, 1.528 to 1.381, 1.436 to 1.227 deg/s) |
| Gentle steady bias below +0.5 deg/s at ratio 15.5 (replay, check) | numerics | **not met** | +0.18 +/- 0.19 / +0.76 +/- 0.17 / +0.61 +/- 0.14; mean +0.52 (holds in 1 of 3) |
| Yaw-space ratio of (a) in 16.0 to 17.5 (addendum) | physics | **not met** | 15.87 / 15.74 / 15.66; mean 15.75, which is 0.13 to 0.34 below the range |
| Holding the ratio costs more under the shipped law than under p = q = 0.5 (addendum; a direction) | physics | **met** | shipped against p = q = 0.5, at 16: +3.2 / +3.2 / +1.7% against +0.6 / +1.6 / +1.0%; at 16.5: +5.2 / +5.2 / +3.4% against +1.7 / +3.4 / +2.7%; at 17: +7.6 / +8.0 / +5.7% against +3.5 / +5.9 / +4.8% |
| (a) front grip at or above 1.30 / 1.41 / 1.41 | validation | **not met** | A 1.22 / 1.14 / 1.15; B 1.23 / 1.22 / 1.23; C 1.26 / 1.27 / 1.30 |
| (a) gentle steady bias inside 0.3 and near-limit inside 0.5 deg/s in every setup (law, check) | validation | **not met** | gentle A -0.00 / +0.74 / +0.63, B +0.48 / +0.83 / +0.91, C +0.94 / +0.41 / +0.18; near limit A -1.32 / +0.44 / -0.61, B -0.34 / -0.39 / -0.27, C +0.12 / -0.13 / -0.49 |
| (c) front grip above 1.09 / 1.21 / 1.21 | validation | **not met** (B) | A 1.27 / 1.18 / 1.21 (control 1.27 / 1.14 / 1.17); B 1.14 / 1.20 / 1.19 (control 1.18 / 1.13 / 1.21); C 1.26 / 1.31 / 1.32 (control 1.35 / 1.31 / 1.31) |
| (c) at least halves the gentle steady bias in A and B (replay, check) | validation | **not met** | A 0.22 to 0.05, 1.40 to 1.14, 0.88 to 0.79 (-76 / -19 / -10%); B 0.78 to 0.88, 1.07 to 0.94, 0.91 to 1.06 (+13 / -13 / +17%) |

| Kill criterion | Fired? | Numbers |
|---|---|---|
| Numerics: loss at ratio 15.5 more than 4% above its minimum | **no** | +1.28 / +1.14 / +0.34% above the lowest point (the control in every rotation) |
| Numerics: gentle falls under 8% | **no** by the rule; the condition holds in rotation 1 only | falls of 6.8 / 9.6 / 14.6% |
| Validation: (a) cannot bring gentle inside 0.3 and near-limit inside 0.5 together | **fired** | every setup fails in at least 2 of 3 rotations; B's gentle bias is outside 0.3 in all three (mean +0.74), A's mean is +0.46, C's +0.51 |
| Validation: (c) keeps front grip below 1.09 / 1.21 / 1.21 with the bias down under 20% | **no** as worded | B meets the condition in 3 of 3 (front grip below 1.21, bias 4% larger on the mean). A does not: its front grip is above 1.09, as it already was in the control; its bias fell 21% on the mean and under 20% in 2 of 3 |

Superseded physics wording (header): the steer-space ratio against 16.3 to 17.3 was 15.34 / 15.32 / 14.87; the cost against "more than 5%" under the shipped law was +4.6% at 16.5 and +7.1% at 17 on the mean; against "under 2%" with p = q = 0.5 it was +2.6% and +4.7%.

Standard errors over dates of the per-setup biases in (a) are 0.08 to 0.55 deg/s, and two cells rest on one date (C in rotation 1, A in rotation 3), so single cells are not resolved against a 0.3 threshold; the pattern over rotations is.

## 3. Results

**Control and the other selected fits** (S = 240 turns; loss = pooled RMSE on S, deg/s; "rg, rs" = rear grip, rear stiffness within 0.5% of a bound). Rotation 1's control reproduces 3.335 / 2.000 / 45.000 on all 8 starts.

| Fit | Rot. | Loss | Ratio | Delay s | Rear grip | Rear stiff. | Front grip A / B / C | At bounds | Starts |
|---|---|---|---|---|---|---|---|---|---|
| control | 1 | 3.335 | 14.01 | 0.107 | 2.000 | 45.000 | 1.266 / 1.183 / 1.346 | rg, rs | 8 of 8 agree |
| control | 2 | 3.522 | 14.12 | 0.113 | 2.000 | 45.000 | 1.140 / 1.128 / 1.309 | rg, rs | 6 agree; 2 end at 5.96 (ratio 9.4, rear grip 1.25) |
| control | 3 | 3.939 | 14.62 | 0.125 | 2.000 | 45.000 | 1.174 / 1.213 / 1.311 | rg, rs | 2 at 3.939; 6 at 3.958 (rear grip 1.95, front grip C 1.45) |
| A0 (p = q = 0.5) | 1 / 2 / 3 | 3.245 / 3.415 / 3.883 | 15.07 / 14.95 / 15.12 | 0.088 / 0.099 / 0.102 | 1.54 / 1.53 / 1.80 | 35.0 / 45.000 / 26.9 | 1.29 1.25 1.34 / 1.15 1.21 1.31 / 1.27 1.28 1.37 | none / rs / none | 8 of 8 agree in each |
| (c) | 1 / 2 / 3 | 4.344 / 3.407 / 3.534 on S' | 14.72 / 14.71 / 14.68 | 0.118 / 0.109 / 0.119 | 2.000 in all | 45.000 in all | 1.27 1.14 1.26 / 1.18 1.20 1.31 / 1.21 1.19 1.32 | rg, rs in all | rot. 1: 6 agree, 2 at 4.452 (ratio 16.1, rear grip 1.58); 8 of 8 in 2 and 3 |
| (d) shipped | 1 / 2 / 3 | 3.413 / 3.583 / 3.958 | 15.87 / 15.74 / 15.66 held | 0.107 / 0.113 / 0.125 | 2.000 in all | 45.000 in all | 1.22 1.17 1.23 / 1.16 1.13 1.23 / 1.16 1.21 1.30 | rg, rs in all | 4 at best, 4 at 3.528 / 6 at best, 2 at 6.55 stopped at the budget / 2 at best, 6 at 3.998 |
| (d) p = q = 0.5 | 1 / 2 / 3 | 3.266 / 3.433 / 3.886 | same, held | 0.089 / 0.101 / 0.092 | 1.74 / 1.68 / 1.52 | 33.3 / 45.000 / 27.1 | 1.27 1.26 1.34 / 1.18 1.21 1.30 / 1.22 1.26 1.31 | none / rs / none | 8 agree / 8 agree / 1 at best, 7 at 3.891 (rear grip 1.72) |

(c) removed 551 / 661 / 586 windows with a speed drop over 15 m/s from the pool (S itself holds 37 / 31 / 25 such turns); its loss is on a different sample and is not comparable with the control's. (d)'s loss is +2.3 / +1.7 / +0.5% above the control under the shipped law and +0.7 / +0.5 / +0.1% above A0 under p = q = 0.5. The best three starts are within 1% in every 8-start fit, and the two starts of all 48 profile points agree within 1%.

**(a) Steady law fitted in yaw space** (no simulation; 419k / 510k / 488k steady fit-frame samples; all 4 starts agree to four digits; no parameter at a bound). K = understeer at the steering wheel, deg/g.

| Rot. | Ratio | Front grip A / B / C | K A / B / C | Law RMSE fit / check | Variant: ratio A / B / C | Steer-space ratio (K A / B / C) |
|---|---|---|---|---|---|---|
| 1 | 15.87 | 1.217 / 1.227 / 1.257 | 5.4 / 3.2 / 9.8 | 2.530 / 2.561 | 15.79 / 16.09 / 14.86 | 15.34 (10.7 / 11.4 / 16.9) |
| 2 | 15.74 | 1.139 / 1.224 / 1.271 | 3.1 / 3.5 / 10.8 | 2.519 / 2.576 | 15.44 / 16.05 / 15.17 | 15.32 (9.4 / 10.9 / 17.6) |
| 3 | 15.66 | 1.146 / 1.233 / 1.298 | 4.0 / 4.0 / 10.8 | 2.538 / 2.527 | 15.48 / 15.92 / 15.11 | 14.87 (11.4 / 11.3 / 17.5) |

The variant with one ratio per setup lowers the law's RMSE by at most 0.15% on fit and check samples, leaves front grips within 0.01, and gives the same verdicts (gentle bias A +0.01 / +0.83 / +0.68, B +0.44 / +0.78 / +0.86, C +0.72 / +0.42 / +0.36). For scale, the control's replay has gentle steady bias A +0.22 / +1.40 / +0.88, B +0.78 / +1.07 / +0.91, C -0.26 / +0.19 / +0.57 on the same check dates; over all setups the law fit gives +0.30 / +0.71 / +0.66 against the control's +0.43 / +0.99 / +0.81.

**(b) Ratio profile**, means over the three rotations. "Loss" and "M+N" (medium plus near-limit RMSE on S) are % above the same law's free fit; RMSE and bias in deg/s on check dates.

| Ratio | Shipped: loss | M+N | Gentle RMSE | Near-limit RMSE | Gentle bias | K A / B / C | p = q = 0.5: loss | M+N | Gentle RMSE | Near-limit RMSE | Gentle bias | K A / B / C |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| free | 0 (14.25) | 0 | 1.407 | 2.907 | +0.74 | 8.0 / 6.4 / 14.9 | 0 (15.05) | 0 | 1.281 | 2.700 | +0.61 | 6.3 / 5.1 / 12.9 |
| 13 | +0.8 | +2.7 | 1.656 | 2.902 | +1.02 | 11.3 / 9.2 / 17.0 | +2.1 | +6.0 | 1.604 | 2.757 | +1.03 | 11.4 / 9.7 / 16.8 |
| 14 | +0.1 | +0.3 | 1.450 | 2.897 | +0.80 | 8.7 / 7.0 / 15.3 | +0.6 | +1.7 | 1.402 | 2.701 | +0.82 | 8.9 / 7.4 / 14.9 |
| 15 | +0.4 | +0.3 | 1.327 | 2.943 | +0.60 | 6.2 / 4.7 / 13.5 | +0.0 | +0.0 | 1.284 | 2.699 | +0.62 | 6.4 / 5.3 / 13.0 |
| 15.5 | +0.9 | +1.3 | 1.301 | 2.983 | +0.52 | 5.0 / 3.6 / 12.4 | +0.1 | +0.2 | 1.260 | 2.717 | +0.53 | 5.2 / 4.2 / 12.0 |
| 16 | +1.7 | +2.7 | 1.299 | 3.033 | +0.44 | 3.7 / 2.5 / 11.1 | +0.5 | +1.1 | 1.258 | 2.746 | +0.45 | 3.9 / 3.1 / 11.1 |
| 16.5 | +2.7 | +4.6 | 1.321 | 3.091 | +0.37 | 2.5 / 1.3 / 9.7 | +1.1 | +2.6 | 1.281 | 2.786 | +0.37 | 2.6 / 2.0 / 10.1 |
| 17 | +3.9 | +7.1 | 1.345 | 3.145 | +0.28 | 1.6 / 0.3 / 8.3 | +2.0 | +4.7 | 1.321 | 2.833 | +0.30 | 1.4 / 0.8 / 9.2 |
| 18 | +7.3 | +13.9 | 1.403 | 3.491 | -0.03 | 0.3 / -0.5 / 6.5 | +4.4 | +10.7 | 1.459 | 2.955 | +0.18 | -1.3 / -1.6 / 7.1 |

Under the shipped law rear grip is 2.000 and rear stiffness 45.000 at every point up to 17 (42.7 and 44.7 at 18 in rotations 2 and 3). At ratio 17 and above the fitted understeer of A and B reaches zero or turns negative; under the shipped law a front stiffness sits on its 45 bound from 16.5 in rotation 2, from 17 in rotation 1 and at 18 in rotation 3. Ratio and K trade along a ridge: about 2 to 2.5 deg/g of K per unit of ratio. Gentle check RMSE is lowest at 15.5 to 16 under both laws; gentle steady bias crosses zero only near ratio 18.

**Check-date results of the selected fits**, means over rotations; paired differences pooled over the 27 check dates (26 for near limit), mean +/- standard error, deg/s. "X fg+10%" = extreme turns with front grip raised 10%, summed over rotations, fit frames / check frames.

| Fit | Check RMSE gentle / medium / near limit / direction change | Gentle steady bias A / B / C | Gentle, fit minus control | Gentle, fit minus formula (+2 se) | Medium, fit minus formula (+2 se) | X fg+10% |
|---|---|---|---|---|---|---|
| formula | 1.136 / 2.019 / 3.134 / 6.249 | | | | | |
| control | 1.407 / 2.157 / 2.907 / 5.459 | +0.83 / +0.92 / +0.17 | | +0.245 (0.419) | +0.112 (0.285) | 18 / 14 |
| (c) | 1.384 / 2.115 / 2.893 / 5.464 | +0.66 / +0.96 / +0.41 | -0.022 +/- 0.022 | +0.223 (0.386) | +0.072 (0.241) | 26 / 16 |
| (b) shipped, ratio 15.5 | 1.301 / 2.092 / 2.983 / 5.536 | +0.52 / +0.72 / +0.15 | -0.106 +/- 0.028 | +0.139 (0.279) | +0.044 (0.207) | 27 / 19 |
| (d) shipped | 1.266 / 2.058 / 2.981 / 5.520 | +0.49 / +0.58 / +0.41 | -0.141 +/- 0.042 | +0.104 (0.227) | +0.005 (0.176) | 14 / 14 |
| A0 | 1.281 / 1.972 / 2.700 / 5.329 | +0.61 / +0.78 / +0.35 | -0.138 +/- 0.034 | +0.107 (0.253) | -0.071 (0.067) | 0 / 3 |
| (b) p = q = 0.5, ratio 15.5 | 1.260 / 1.957 / 2.717 / 5.339 | +0.50 / +0.70 / +0.35 | -0.019 +/- 0.011 against A0 | +0.088 (0.220) | -0.086 (0.045) | 0 / 3 |
| (d) p = q = 0.5 | 1.247 / 1.945 / 2.696 / 5.329 | +0.50 / +0.68 / +0.56 | -0.161 +/- 0.050; -0.023 +/- 0.030 against A0 | +0.084 (0.207) | -0.099 (0.037) | 14 / 8 |

- (d) shipped against the control, by type: gentle -0.141 +/- 0.042 and medium -0.107 +/- 0.029 (both lower in 3 of 3 rotations), near limit +0.073 +/- 0.033 and direction change +0.059 +/- 0.024 (both higher in 3 of 3), all types +0.023 +/- 0.023. Ratio 15.5 alone gives the same pattern (-0.106, -0.069, +0.078, +0.075). (c) differs from the control only in medium (-0.040 +/- 0.008). (d) under p = q = 0.5 does not differ from A0 in any type.
- Near limit and direction change are below the formula for every fit (control -0.245 and -0.823; A0 -0.452 and -0.937).
- Extremes: none at the fitted values for any of the 63 selected fits on fit-frame or check turns, except the shipped profile point at ratio 18 in rotation 3 (11 check turns). For the fits in the table: with front grip +10% every extreme is a braking window with a speed drop over 15 m/s (control: 15 of 18 and 13 of 14 over 20 m/s); with front grip -10% none; with the ratio 10% lower, one turn each for the control (rotation 1) and the shipped ratio-15.5 point (rotation 3); with the ratio 10% higher none. (d) under p = q = 0.5 has 14 fit-frame extremes at front grip +10%, all in rotation 3 where its rear grip is 1.52.
- Nonfinite output: none in any fit or in the 126 evaluation tables. Stops at the evaluation budget: only the two losing starts of (d) shipped in rotation 2.
- Every start, parameter spread, bound hit, extreme count by speed-drop bin, steady bias by type and setup with standard errors, and per-date paired table of all 63 fits is in `r1/x3/out_analysis.txt`.

## 4. What this does and does not show

- Fitted to steady samples alone, the model's flat steady law puts the ratio at 15.7 to 15.9 in every rotation and from every start; the replay fit puts it at 14.0 to 14.6. The steer-space regression gives 14.9 to 15.3. The yaw-space value is just below physics' corrected range of 16.0 to 17.5; with one ratio per setup only B reaches it (15.9 to 16.1).
- The pooled loss barely locates the ratio: from 14 to 15.5 it rises 0.2 to 1.3% while understeer falls by 3 to 4 deg/g. Raising the ratio does improve gentle turns on check dates, but by 7 to 15% of RMSE, not the predicted 15% or more, and it costs near-limit and direction-change accuracy under the shipped law.
- A higher ratio is cheaper under p = q = 0.5 (about 60% of the shipped cost at 16.5 and 17, in every rotation). The free ratio there is 15.0 to 15.1 against 14.0 to 14.6, so the held ratio is also closer to the free one.
- The steady-law fit does not remove the gentle over-response: +0.3 to +0.7 deg/s remains on check dates and front grips stay at 1.14 to 1.30, below the lateral g the car reaches. No simulation or spin is involved in that fit, so low front grip is not only a side effect of avoiding spins in the replay.
- Leaving heavy-braking windows out of the fit pool changes neither the front grips nor the gentle bias.
- The two-stage fit moves gentle and medium check RMSE down and near limit and direction change up under the shipped law, keeps both rear parameters on their bounds, still depends on the start and still spins at front grip +10%. Under p = q = 0.5 it is indistinguishable from the free fit.
- Not shown: that the model family *cannot* meet validation's two bounds. Part (a) is a pooled least-squares fit in which gentle turns are 7 to 12% of steady samples; a fit weighted by turn type, or aimed at the two biases, was not in the slate and was not run. The kill fired as written for the fit that was specified.
- Not shown: anything about held-out dates. All numbers are development turns; the fit-minus-formula columns are inner-validation margins on 27 dates, not the gate.
- (c) draws a different 240 turns from the control by design, so its training loss is not comparable.

## 5. Exploratory

- In-sample, the same law fit has gentle steady bias +0.61 / +0.57 / +0.53 and near-limit -0.25 / -0.52 / -0.45 (all setups): the gentle over-response is a trade inside the pooled fit, not a failure to generalize to check dates.
- Second form of (a), the quasi-steady law with the model's braking, load transfer and bank under the shipped load law: ratio 15.04 / 15.00 / 14.99, front grips 1.08 to 1.23, K 5.0 to 7.3 (A), 4.2 (B), 11.3 to 12.0 (C), gentle bias on check dates +0.42 / +0.86 / +0.90. Its RMSE on the fit samples is 2.84 to 2.87 against the flat law's 2.52 to 2.54: adding the model's own braking, load-transfer and bank terms makes the steady fit 12 to 14% worse.
- Interpolated at the measured steer-space ratio (15.34 / 15.32 / 14.87), holding the ratio costs at most 1.3% of medium plus near-limit RMSE under the shipped law and at most 0.3% under p = q = 0.5.

## 6. Nonblockers

- The "best three within 1%" check passes for the control in rotations 2 and 3 although two of eight starts end 69% worse (rotation 2) and the two best minima differ in front grip C by 0.14 (rotation 3).
- Per-setup check cells can rest on one date (C in rotation 1, A in rotation 3), so per-setup thresholds on check dates have no standard error there.
- `uv run` prints a deprecation warning for the `if-necessary-or-explicit` pre-release mode on every call.

## 7. Wall time and what was not run

- Header written 15:28 UTC; all runs finished 16:05 UTC (36 minutes): part (a) 246 s, the 216 fit starts and 126 evaluations 1,761 s, on 6 single-threaded processes.
- Everything in the slate's X3 was run. The chair's addendum changed two verdict rows and needed no run. No tracked file was changed, so there is no patch. `harness.py` was not edited or copied; `steady_law_yaw` was copied from `r1/m4-physics/common.py` into `x3lib.py` (vectorized, steering not delayed) for the exploratory second form.
- Scripts and raw outputs in `r1/x3/`: `x3lib.py`, `a_steady.py` (`out_a.txt`, `out/a.pkl`), `fits.py` (`out_fits.txt`, `out/fits.pkl`, `out/tables/`), `analyze.py` (`out_analysis.txt`, `out/summary.pkl`), `report_tables.py`, `profile_means.py`, `extremes_by_drop.py` with their `out_*.txt`.
