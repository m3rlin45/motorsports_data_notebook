# Y4: rear side force reduced by measured driven-wheel slip (6 workers)

**Question.** If the rear tire's side force and stiffness fall with the measured slip of the driven wheels, does the model follow
the slides without spinning elsewhere?

**Source.** `r4/m4-numerics.md` H1 (mechanism, prediction, kill, step 2) and section 4. The rival view to test it against:
`r4/m4-physics.md` section 3 (a model that integrates through a saturated rear either never slides or spins).

**Do.** A new module under `r4/y4/` that wraps the harness (do not edit `data/harness.py`): rear side force and cornering
stiffness scaled by 1 / sqrt(1 + (slip / s0)^2), one new fitted value s0, V1's procedure otherwise, three rotations, seed 814.
- Slip = rpm / speed against the gear's ratio, minus 1. Two calibrations, both run and both reported: (i) ratios from each rotation's
  fit dates only; (ii) the ratio per session from that session's own light-throttle fixes (a calibration constant, like the steering
  zero; whether that is allowed is the owner's question). Physics measured a 3.1% spread of that constant across sessions, the size
  of the effect, so give a zero check per check session at light throttle for both. Causal: after a gear change hold the last valid
  slip for 0.3 s; nothing reads ahead.
- With s0 very large the module must reproduce V1 exactly (known answer) before any fit.
- This arm uses rpm and gear (tier T2). It is **evidence for the owner, not a candidate**, until the owner rules on those inputs.

**Prediction to beat or miss (numerics):** sliding 40.4 to 28-33, gripping 12.4 to 11.5-12.0, direction change 24.7 to 19-21,
all 17.2 to 13.8-15.2, gentle and medium within 0.2. **Kill:** sliding above 36 after the fit, or gripping fixes with slip over 2%
still at a model gain below 0.95. Physics predicts the opposite failure: false slides or spins on gripping turns. Put your own
prediction in the header.

**Deliver.** Rows against V1; s0 and its agreement over starts and rotations; the confusion table and extremes split by gripping
and sliding (this is where the two views differ); the long-run and short-run rows; a plain statement of which view the result supports.

## Amendments after the authors' wording sign-off (these override the text above)

- **Reading of the kill (numerics):** "gripping fixes with positive slip over 2%, check dates of the three rotations pooled; gain = sum
  of model yaw x gyro yaw over sum of gyro yaw squared. V1 is at about 0.94 on that cut (my table G5: 0.95, 0.90, 0.83 by band)."
  "The kill is judged on calibration (ii); calibration (i) is reported beside it."
- **Physics's rival prediction, replaced:** "Physics predicts one of two failures and nothing between them: the rear is cut too little to
  saturate and sliding stays at 38 to 40 (its H4), or it is cut enough and there are false slides or spins on gripping turns (its
  section 3)."
- **The 3.1% sentence, replaced:** "Physics measured a 3.1% scatter (5 to 95%) of rpm over speed inside one session and gear on its
  calibration fixes (median over 220 session-gear cells). It did not measure how the constant differs between sessions."

