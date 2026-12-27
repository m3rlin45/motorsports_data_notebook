# Y6: lateral g as a second residual (4 workers)

**Question.** Yaw rate alone does not place the rear axle (cycle 1: free rear stiffness 42 to 86). Does adding the path's turn rate
as a second residual place it?

**Source.** `r4/m4-numerics.md` H2 and "Instruments". Caution from `r4/m4-validation.md` section 1 ("GPS against gyro": the two
instruments disagree by 11% of turn rate on gripping turns) and from `r4/m4-physics.md` section 3 (the measured rear plateau).

**Do.** A new module under `r4/y6/` with a two-part loss: yaw rate (as V1) and path turn rate (model lateral acceleration / speed
against `lat_g` x g / speed, both in deg/s), each scaled by its non-repeating level (state the two scales in the header).
`lat_g` is a residual only, never an input. `lat_g` is speed times a centred difference of GPS course over 0.5 s (`frame.ground_series`, `geometry.SMOOTH_S`): pass the
model's path turn rate through the same centred 0.5 s difference before comparing, or the second part pulls the fit toward a slow rear. Rear grip and rear stiffness free (stiffness bound 150); otherwise V1's procedure.
Nine fits: three rotations by seeds 814 to 816. With the second part's weight at zero and the rear fixed the module must reproduce V1.

**Prediction to beat or miss (numerics):** rear stiffness within 15% and rear grip within 0.1 over the nine fits; gripping 12.4 to
11.9-12.1; direction change about 24. **Kill:** rear stiffness still ranges by more than 1.5 times over the nine fits, or any yaw
row worse than V1 by more than 0.2. Put your own prediction in the header.

**Deliver.** The nine fitted rears with bounds and start agreement; rows against V1 (yaw only: the figure is unchanged); extremes at
the fit and at +-10% split by gripping and sliding (a free rear grip spun at front grip +10% in cycle 1: say whether it still does);
the model's sideslip rate against the measured one (numerics: V1 explains 15%). Not a candidate arm this round: an enabler.

## Amendments after the authors' wording sign-off (these override the text above)

- If the rear is fitted per setup (A, B, C), "within 15%", "within 0.1" and "ranges by more than 1.5 times" are read within each setup
  across the nine fits, not across setups (numerics).
- The measured rear plateau, exact (physics): "during the opposite lock the rear carries 1.03 times its load sideways (quartiles 0.92
  to 1.11), from GPS lateral g and the gyro through a rigid-body balance with V1's geometry."

