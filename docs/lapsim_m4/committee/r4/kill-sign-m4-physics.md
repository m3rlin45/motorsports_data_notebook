# Wording sign-off: m4-physics (round 4)

Wording only. Quotes are checked against the final `r4/m4-physics.md` (sha256 289b3e3f..., saved 21:33; its section 9 lists what
changed after the slate was merged from the first version). Each item is CONFIRMED, REPLACE (exact sentence given) or ADD (a
sentence of mine left out, for the chair to carry or not). No prediction or kill of mine changed between the two versions.

## r4/brief-y3.md (H1)

1. **Prediction and kill:** CONFIRMED, word for word. Judging them on arm A0 with A1 reported beside it: CONFIRMED.
2. **Reading of the kill, made exact:** "Sliding and gripping are the figure's rows on the check dates of the three rotations
   together. 'Unflagged turns' are the 7,280 gripping turns; the rule 'fires' in a turn if the hold is applied at any fix of it."
3. **Between prediction and kill:** ADD "Sliding between 35 and 37 misses the prediction and does not fire the kill."
4. **Source line**, "sliding 26.8 to 29.5, direction change 18.4 to 19.7, all 14.5 to 15.1": CONFIRMED. For step 1 (known answer)
   ADD: "26.8, 18.4 and 14.5 are the hold from measured onset to the end of the opposite lock; 29.5, 19.7 and 15.1 are the hold
   from onset to the peak of the swing only."
5. **Step 2**, "the output yaw is V1's yaw at onset times onset speed over speed": CONFIRMED.
6. My memo records, beside the quoted prediction and before any result, that I now think its range optimistic (31 to 37). That
   note does not replace the quoted prediction: no change to the brief.

## r4/brief-y5.md arm B (H3)

1. **Arm, prediction and kill:** CONFIRMED as quoted.
2. **Not carried:** ADD "sliding unchanged" to the prediction (my memo has it).
3. **Reading of the bias, made exact:** "The bias is the mean of (model yaw minus gyro yaw) times the sign of `lat_g`, over fixes
   of gripping turns with |`lat_g`| above 0.9 and up to 1.1 and `long_g` above 0.25, check dates of the three rotations together
   (`r4/m4-physics/d03_grip.py`, table A). V1 is at -2.85 deg/s; 'does not halve' means it stays beyond -1.43."
4. **Reading of the kill's other clauses:** "Gentle and medium are the figure's rows against V1's 11.4 and 11.2. An extreme is the
   harness's count at the fitted values with front grip times 1.1, on any rotation."

## r4/brief-y2.md (H4's kill and my onset and slip figures)

1. **Physics's kill:** CONFIRMED, word for word. Reading, made exact, because every development date is a check date in one
   rotation and "on fit dates" cannot mean dates outside my pilot:
   "Physics's kill is read on the largest slip in the half second before onset, turns with runs of 0.3 s or more against unflagged
   passes of the same places on any date, gear ratios from each rotation's fit dates and passes from its check dates. It fires if
   the share above 8% slip is less than twice the base's share, or if the area under the curve for that slip is no higher than the
   area under the curve for speed at the same place."
2. **Item 1**, the onset definition: CONFIRMED. Exact form: "The swing is signed by the yaw during the flagged run. Its peak is
   searched from 0.5 s before the run to 0.2 s after it; the rise is counted from the lowest value in the 2 s before the peak;
   onset is the last fix before the peak at which under 15% of the rise is reached (`d06_onset.py`)."
3. **Item 4**, "physics 23% against 5% (8%, before onset, same place)": CONFIRMED. For the reconciliation ADD: "Physics's base is up
   to eight passes of the same corner with no opposite-lock run at all, on any date, read at the place where the slide began, and its ratio is the median
   of rpm over speed per session and gear on fixes with the gear steady for 0.5 s either side, |lat_g| under 0.7, |long_g| under
   0.15 and speed above 10 m/s (not a light-throttle cut)."
4. **Item 6:** REPLACE "Physics measured a 3.1% spread of that constant across sessions, the size of the 5% threshold." with:
   "Physics measured a 3.1% scatter (5 to 95%) of rpm over speed inside one session and gear on its calibration fixes (median over
   220 session-gear cells). It did not measure how the constant differs between sessions."
   The same sentence stands in `brief-y4.md`, and `kill-sign-m4-numerics.md` (Y2, point 2) builds on it; the replacement applies
   to both.

## r4/brief-y1.md (matched passes)

1. **Sources** (my section 6, pilot `d05_matched.py`): CONFIRMED. The pilot's later parts are in `d07_bounds.py` and
   `d12_followup.py` part B.
2. **Item 1**, pairs on position and inputs only, never on yaw: CONFIRMED, and it governs. My figure for flagged turns paired with
   flagged turns (22.3, 17.4 for the closest third) selects on the gyro's flag; it is conditional on the flag and is not a floor.
3. **Item 4**, the three correctors and the 0.5 rule: CONFIRMED. My wording ends "the test has failed for that row".
4. **Item 5**: CONFIRMED. My stricter clause (no figure for a row with under 80% of its windows) is not carried and I do not ask
   for it; validation's rung rule decides which rungs count.
5. **Items 2 and 6**: CONFIRMED. My extrapolation (a line in squared distance to zero) is not carried and I do not ask for it.

## r4/brief-y4.md and r4/brief-y6.md (they cite my section 3)

1. **Y4, source line**, "a model that integrates through a saturated rear either never slides or spins": CONFIRMED.
2. **Y4**, "Physics predicts the opposite failure: false slides or spins on gripping turns.": REPLACE. That is half of it. Use:
   "Physics predicts one of two failures and nothing between them: the rear is cut too little to saturate and sliding stays at 38
   to 40 (its H4), or it is cut enough and there are false slides or spins on gripping turns (its section 3)."
3. **Y4**, the 3.1% sentence: REPLACE as in Y2 item 4, ending "the size of the effect" removed.
4. **Y6**, "the measured rear plateau": CONFIRMED. Exact: "during the opposite lock the rear carries 1.03 times its load sideways
   (quartiles 0.92 to 1.11), from GPS lateral g and the gyro through a rigid-body balance with V1's geometry."

## r4/slate.md

1. **"No fixed rear grip follows the slides."**: REPLACE. Mine is scoped. Use:
   "No rear grip value tried follows the slides (physics: 1.6, 1.4, 1.25, 1.15, 1.05 with V1's other values, front not refitted)."
   The rest of that bullet (1.6 changes nothing, 1.4 spins, V3 at 40.3): CONFIRMED.
2. **"Disputed: what starts a slide"**, the physics sentence: CONFIRMED. "Most are the limit exceeded at part throttle with 4% more
   speed" is my weighting from the same-place comparison and "held by the driver" is my reading; both are marked as such in the memo.
3. **"Disputed: how a model can follow one"**, the physics sentence with "sliding 30 to 35": CONFIRMED (the quoted prediction).
4. **Floor pilots**, "8.3 to 10.4 (physics, upper estimates)": REPLACE with
   "10.0 to 11.1 across dates, 8.3 to 9.5 on the same day (physics, upper estimates)".
5. **"All three members expect it is out of reach; none has shown it"**: CONFIRMED.
6. **Ruling 4**, the place map (my H2) not run this round: CONFIRMED.
7. **"What the results decide"**: CONFIRMED that no threshold there is attributed to me. For reference, my sizing through
   `merit.py` (`d07_bounds.py`): 10 needs sliding at or below 7.3 with gripping at 10.3, and 16.4 with gripping at 9.0; 12 needs
   22.1 with 10.3 and 15.1 with 11.6.
8. **"For the owner"**: CONFIRMED.

## Nonblocker

- My section 6 says "if the gripping intercept across dates stays near 10 or above, 10 is beyond any model of this kind". By my own
  sizing that holds only with sliding above 7.3 at gripping 10.3. The slate's closing rule, not that sentence, is the one to read.
