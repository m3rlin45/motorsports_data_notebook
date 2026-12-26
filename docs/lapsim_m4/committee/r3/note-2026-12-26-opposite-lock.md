# Note after the decision: opposite-lock turns (chair, 2026-12-26)

Not part of the hashed round-3 record. Written while answering the owner's question "can all turns reach 12% of turn rate".

**What was run.** `chair_merit.py`, `chair_target.py`, `chair_target_dc.py`, `chair_target_traces.py`, `chair_target_split.py` (committee
directory). Saved tables plus one re-simulation of V1's saved fits on development check dates. No fit. No held-out or chronological
score of V1 or any committee variant.

**Exposure of the reserved dates.** `chair_merit.py` and `chair_target_split.py` opened `chair_only/held_fold*.pkl` for the measured
steering and yaw arrays of all 38 dates, joined to `held.csv` (the handoff's already-scored equal arm and formula). The flag
"measured yaw opposing the steering" (|steering| > 20 deg, |yaw| > 8 deg/s, opposite signs, longest run at least 0.12 s or 0.3 s)
and both thresholds were therefore seen on the 11 reserved dates. No model was scored there, but those dates are no longer clean for
any rule about such turns. Any threshold for a later rule is to be chosen on development dates only.

**Finding (development check dates, V1, 27 dates).** All turns 17.2% of turn rate; fit dates 16.4 to 17.1%, check dates 16.1 to 17.9%.
Best retiming and rescaling of every turn separately: 14.7%. Flagged turns at 0.12 s: 388 of 7,668 (8.2% of fixes) hold 57% of
squared error; without them 12.4%. At 0.3 s: 136 turns (3.2% of fixes) hold 40%; without them 14.1%. Direction changes without a
flagged run: 13.3%. The split is flattering by construction: a steering-driven model has the wrong sign where the flag fires.
Whether the flagged turns are slides is not confirmed; measured sideslip rate (lateral g / speed - yaw) would test it.
