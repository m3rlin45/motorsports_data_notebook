# Y2: is the onset of a slide in the inputs? (4 workers)

**Question.** Can a slide, and its timing, be told from the allowed inputs before it starts, and from which tier of inputs?
No bicycle model is involved.

**Sources.** `r4/m4-validation.md` H2 (the test to run and its predictions), `r4/m4-numerics.md` H1 step 1 and "Wheel slip around
the slides", `r4/m4-physics.md` section 2 and H4 (onset definition, same-place base rates). Pilots: `r4/m4-validation/onset.py`,
`r4/m4-physics/d06_onset.py`, `r4/m4-numerics/checks7.py`.

**Do.**
1. Define onset from measured sideslip rate (yaw minus lat_g x g / speed), a label only. State the definition in the header
   (physics used: where 15% of the rise of over-rotation up to its peak is reached).
2. Positives: lead-ins of the 136 turns with runs of 0.3 s or more, ending 0.3 s before onset. Negatives, fixed in the header:
   every pass of the same places with no flagged run within 1 s. Secondary: the 252 shorter runs.
3. A classifier held out by check group, in the slate's three tiers: T0 steering, speed, bank, grade; T1 plus throttle, brake, gear;
   T2 plus rpm. Report recall at a 2% false-alarm rate and the area under the curve, per tier, with intervals over dates.
   Also one arm held out by circuit.
4. Reconcile the two wheel-slip numbers on one definition: driven-wheel slip (rpm over speed against the gear's ratio estimated on
   fit dates; fixes just after a gear change left out) in the half second before onset, at thresholds 5, 8 and 10%, for long runs,
   short runs, and gripping passes of the same places. Numerics found 87% against 10% (5%, second before the run, unmatched base);
   physics 23% against 5% (8%, before onset, same place).
5. Order: does slip rise before onset or after it? Median slip in 0.1 s steps from 1 s before onset to 0.5 s after. Read it against
   the label's resolution: `lat_g` is speed times a centred difference of GPS course over 0.5 s (`frame.ground_series`,
   `geometry.SMOOTH_S`), and `lat_acc` is over 0.5 s too, so an onset is not located better than about a quarter second.
6. Slip calibration, both ways, stated in the header: (i) gear ratios from each rotation's fit dates only; (ii) the ratio per session
   from that session's own light-throttle fixes (a calibration constant, like the steering zero). Physics measured a 3.1% spread of
   that constant across sessions, the size of the 5% threshold. Give a zero check per check session at light throttle for both.

**Header must state** your predicted recall per tier. Validation predicts 15 to 30% (T0) and 30 to 50% (T1) at 2% false alarms.
**Kill for "onset is not in the inputs" (validation):** recall of 70% or more at 2% false alarms in T1.
**Kills for wheel slip as the trigger, as their authors wrote them:** numerics: "with onset redefined, slip in the half second before
onset does not separate sliding laps from gripping laps of the same corner on the same day (area under the curve below 0.75)".
Physics: "on fit dates the same-place comparison shows less than twice the base rate, or slip before onset does not rank slides
above gripping passes better than speed does". Report each as fired or not, on the definitions in items 4 and 6.

**Deliver.** Per tier: recall, AUC; which of throttle, brake, gear, rpm carries the gain; the reconciled slip table; a plain statement
for the owner of what T1 and T2 each buy. No candidate arm.

## Amendments after the authors' wording sign-off (these override the text above)

- **Onset, exact form (physics):** "The swing is signed by the yaw during the flagged run. Its peak is searched from 0.5 s before the
  run to 0.2 s after it; the rise is counted from the lowest value in the 2 s before the peak; onset is the last fix before the peak
  at which under 15% of the rise is reached (`d06_onset.py`)."
- **Validation's kill, relabelled:** "Kill for 'whether and when the car slides is only partly in the inputs' (validation): recall of
  70% or more at 2% false alarms in T1. Then onset is in the inputs and 12 is open."
- **Numerics's kill, exact reading:** "Numerics's kill is read on the largest slip in the half second before onset, turns with runs
  of 0.3 s or more against gripping passes of the same places on the same day, area under the curve below 0.75 fires it." Its second
  half, to be tested here as item 7 (it needs V1's residual per fix, no new model): "or, date-blocked, slip explains nothing of V1's
  residual within throttle and lateral-g bands."
- **Physics's kill, exact reading:** "Physics's kill is read on the largest slip in the half second before onset, turns with runs of
  0.3 s or more against unflagged passes of the same places on any date, gear ratios from each rotation's fit dates and passes from
  its check dates. It fires if the share above 8% slip is less than twice the base's share, or if the area under the curve for that
  slip is no higher than the area under the curve for speed at the same place."
- **Physics's base and ratio, for the reconciliation:** "Physics's base is up to eight passes of the same corner with no opposite-lock
  run at all, on any date, read at the place where the slide began, and its ratio is the median of rpm over speed per session and
  gear on fixes with the gear steady for 0.5 s either side, |lat_g| under 0.7, |long_g| under 0.15 and speed above 10 m/s (not a
  light-throttle cut)."
- **Item 6, the 3.1% sentence replaced:** "Physics measured a 3.1% scatter (5 to 95%) of rpm over speed inside one session and gear on
  its calibration fixes (median over 220 session-gear cells). It did not measure how the constant differs between sessions."
  Measure that difference between sessions yourself and report it.
- **Deliver also (validation's reading by rival):** "a gain from T0 to T1 that comes from throttle favours power, from brake entry; low
  recall in every tier favours grip state; a gain only in T2 means wheelspin can be measured but is not commanded."

