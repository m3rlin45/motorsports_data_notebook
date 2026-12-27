# Y7: what a learner on causal inputs removes (4 workers)

**Question.** How much of V1's error on check dates can any predictor driven by causal inputs remove, by tier of inputs? This sizes
the owner's input decision and shows what is reachable. It can show a milestone reachable, never unreachable (chair's ruling 1).

**Source.** `r4/m4-numerics.md` section 3 "Achievable" (design and controls). Rules and leak list: `r4/m4-validation.md` section 4.
A small pilot of validation's found nothing in turn summaries (`r4/m4-validation/gain_structure.py`); yours works on time windows.

**Do.** A black-box map from causal windows of the inputs (the last 2 s, feature list written in the header first) to V1's residual
at each fix. Fit on each rotation's fit dates; capacity fixed on an inner split of those fit dates; scored once on check dates with
`merit`, all rows. `uv run --no-sync --with scikit-learn` (or lightgbm the same way) is allowed; no tracked file changes.
- Tiers as in the slate: T0 steering, speed, bank, grade; T1 plus throttle, brake, gear; T2 plus rpm.
- Controls: (1) known change: target = V1 simulated with another rear stiffness minus V1; the learner must recover at least 90% of
  that difference. (2) placebo: another lap's inputs must gain nothing. (3) one arm held out by circuit, because input histories
  identify the corner.
- Never features: anything on the leak list. No centred windows.

**Header must state** your predicted rows per tier. Numerics's readings (for reference; they do not close a milestone): T2 sliding
above 26 or 18, T0 sliding above 34, T2 gripping above 10.

**Deliver.** Rows per tier against V1 with paired differences; the three controls; the gain from T0 to T1 and from T1 to T2, on
gripping and on sliding rows and on runs of 0.3 s or more; where in the turn the removed error sits. Not a candidate.

## Amendments after the authors' wording sign-off (these override the text above)

- **Readings, replaced (numerics):** "a learner at or below 14, 12 or 10 for all turns on check dates, or at a row pair of the grid
  (for example gripping 11 with sliding 19 for 12), shows that line reachable with that tier. A learner that misses shows only that
  this learner missed." The thresholds quoted above (26, 18, 34, 10) are withdrawn.
- **Fourth control (numerics), required:** "Control, slides: target = V1 simulated at rear grip 1.35 (it slides on 44% of the sliding
  turns). If the box cannot follow a slide that the inputs do determine, its sliding row is void."
- The gap from T1 to T2 reads as rpm alone (gear is in T1).

