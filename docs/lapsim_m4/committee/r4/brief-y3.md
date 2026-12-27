# Y3: held-limit rule for slides (4 workers)

**Question.** If the model stops following the wheel in a recognised slide and carries the limit turn rate instead, how far do the
sliding turns improve, and what does it cost on gripping turns?

**Source.** `r4/m4-physics.md` H1 and sections 2 and 3; its oracle `r4/m4-physics/d10_hold.py` (timing from measured signals:
sliding 26.8 to 29.5, direction change 18.4 to 19.7, all 14.5 to 15.1). Rules: `r4/m4-validation.md` section 4.

**Do.** No new fit of the bicycle model: start from V1's saved fits (`r2/z3/eval/V1_r{k}_814.pkl`, `["xs"]`) and its simulation.
1. Reproduce the oracle first (known answer).
2. Build a recognition rule on each rotation's fit dates from causal inputs and V1's own simulated state only (steering, speed,
   throttle, V1's simulated yaw, sideslip and axle forces). While it fires, the output yaw is V1's yaw at onset times onset speed
   over speed; state the release condition and how the output returns to the simulation.
3. Arms, all reading only past inputs unless said: **A0** steering, speed and V1's simulated state (tier T0). **A1** A0 plus throttle
   (tier T1). **B** may read the recorded steering up to 1 s ahead. **C** the oracle. None is an unconditional candidate: whether a
   held-limit rule is still the model is the owner's question, as are T1 inputs (A1) and reading ahead (B). A0 is the arm the
   prediction and kill below apply to; report A1 beside it with the same kill.
4. Score the check dates; confusion table of the rule's firing against the measured flag (hits within 0.5 s, misses, false alarms
   on gripping turns, onset time error).

**Prediction to beat or miss (physics):** arm A0 (physics wrote it for a rule on steering, speed, throttle and V1's state, so read A1 against it too) sliding 40.4 to 30-35, direction change 24.7 to 20-22.5, all 17.2 to 15.1-16.1,
gentle, medium, near limit within 0.1, gripping not above 12.6. **Kill:** sliding stays above 37, or gripping above 12.6, or the rule
fires in more than 2% of unflagged turns. Put your own prediction in the header beside it.

**Deliver.** Rows for A0, A1, B, C against V1 with paired differences; the gate for A0 and A1; what limits them (missed onsets, late
onsets, false alarms) in numbers; the gap from A0 to A1 (throttle) and from A1 to B (reading ahead) as evidence for the owner.

## Amendments after the authors' wording sign-off (these override the text above)

- **Reading of the kill (physics):** "Sliding and gripping are the figure's rows on the check dates of the three rotations together.
  'Unflagged turns' are the 7,280 gripping turns; the rule 'fires' in a turn if the hold is applied at any fix of it."
  "Sliding between 35 and 37 misses the prediction and does not fire the kill."
- **Known answer (step 1):** "26.8, 18.4 and 14.5 are the hold from measured onset to the end of the opposite lock; 29.5, 19.7 and
  15.1 are the hold from onset to the peak of the swing only."
- Validation's prediction for the same arms (not a bound): "with inputs up to throttle and brake, no candidate takes the sliding row
  under 30 or the row for runs of 0.3 s or more under 40."

