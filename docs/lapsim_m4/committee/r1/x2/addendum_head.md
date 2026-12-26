
## Addendum from the chair (recorded 2026-12-25T16:08:19Z, after the runs of section 3, before the ridge point was run)

The chair appended an addendum to `slate.md` before any result; it reached me after sections 2 to 7 below were written. The header above is unchanged.
From the slate's addendum, for X2:
> X2: physics had withdrawn "rear grip below 1.9, rear stiffness below 40" (both are flat under A and may end on a bound). Its kill
> for A is instead: bias in the -0.8 to -0.5 g bin above 2.5 deg/s; or training loss not below control; or the +10% front-grip
> extremes not halved; or the point "rear stiffness 25, rear grip 1.5, each setup's front stiffness moved to hold
> 1/cf - 1/cr" costing more than 20% of A's fitted training loss. X2 adds that one ridge point (no refit) for control and A.

What changes, fixed before the ridge point is run:
- Predictions 1 and 2 of section 2 (A's rear stiffness below 40, rear grip below 1.9) are marked withdrawn; where the values land stays reported.
- The first three clauses of the new kill use the header's definitions and the numbers already in section 3, unchanged (fit frame,
  sample mean for the bias; fit draw for the loss; fit frame total for the extremes). Each is judged per rotation.
- *Ridge point*, for control and A in each rotation, nothing refitted: rear stiffness 25, rear grip 1.5, each setup's front stiffness set to
  `1 / (1/cf - 1/cr + 1/25)` with cf, cr the selected fit's values; ratio, delay and front grips as fitted; the arm's own load law.
  Reported: pooled yaw RMSE on the 240-turn fit draw (verdict: "more than 20%" = ridge loss above 1.20 times the same arm's fitted loss,
  per rotation) and on the whole fit frame, with extreme turns on both, at the point and with front grip +10%, against the fitted point.
- The slate's original kill clauses stay reported in section 2 as they were; the chair decides which list governs.

Results of the addendum are in section 8 at the end.

---
