# Final reading after round 5: m4-validation
Read: the summaries of `r5/exp-w1.md`, `exp-w2.md`, `exp-w3.md`; W1's 3.5 and 3.10; W3's T7 and T10; `r5/slate.md`. Nothing was run.
## 1. Milestones (all turns; ruling 7: shown only if the upper end of the interval is at or below the line)
- **14, 12 and 10: each "not shown reachable". None is closed** (ruling 8: on these dates the closing rule can close nothing).
- Best that stands: the hold with a blended exit, A0x, 15.5 (14.0 to 16.9); 15.3 and 15.6 on the other seeds. The learner with the
  place seen and flagged turns at V1's error: 15.3 (13.3 to 17.4). Oracle Cx, 14.1 (to 15.2), is not a model.
- On today's inputs no counted gain survives leaving the circuit out. Learner: gripping +3.4 (circuit unseen) and +4.0 (corner
  unseen), all turns 19.8 and 20.2 as counted. Hold: A0x +2.18 on all turns, gripping +3.19 (+1.13 to +5.37). Mostly at Fuji.
- What travelled, uncounted: the learner's sliding row with the place unseen (-9 to -10 as measured), N0's sliding gain at two
  circuits of three, and Y7's rpm-tier run with the circuit unseen (13.4 as measured, gripping -0.5; its rpm reference unrepaired).
- **My predictions.** W1: all eight differences missed on the worse side; the gripping gain is the corner itself, more strongly than
  I said (K0 +4.0 against my -0.8). W3: my kill fired; the recogniser does not travel. W2: R0 never fires; my -0.6 was wrong.

## 2. The decision W1 leaves: do V1's own outputs count in the truncation test?
- **For W1: yes, and the condition is not met.** The wording is my own E1 ("V1 re-simulated on the cut inputs") and ruling 6 ("no
  change up to the cut"), both written before the numbers. Reading A fails on the one-fix centred difference that my rule 5 keeps;
  reading B on one cut (0.024 against the header's 0.02), through the harness grid. Applied as written, W1 reads on gripping rows
  only. The cost is one reading: P0 at 12.2 (11.3 to 13.1), circuit seen, does not show 14.
- **The test does not separate the two forms.** Every column of the learner other than V1's outputs passes. The hold passes with
  V1 as given and with V1 re-simulated on the full turn's grid; on the grid of the cut window (W1's test) its output moves in 175
  of 300 cuts, and in 3 of 290 cuts inside a hold a decision flips (up to 29 deg/s). The learner's correction moves by over 0.1
  deg/s in 30 to 50 of 402 cuts. The cause in both is V1's integration grid, which depends on the window's end.
- **For round 6, written before its numbers:** one test for either form. V1 re-simulated on inputs cut two fixes after the fix, on
  the cut window's grid; the figure's rows from those predictions within a tolerance of the reported rows fixed in the header.

## 3. What I would freeze for round 6
- **Model with a hold: none within the rules as written.** My condition for naming it was E2, and E2's kill fired. **A0x only if
  the owner allows a recogniser that is a learner, that knows the place, and a figure for replay.** Then: all -1.64 (-2.34 to
  -0.98), gripping +0.02, gate met, no extremes, no cliff, kill not fired on three seeds; W2 shows no closed-form rule replaces it.
- **Model with a learned correction: none.** Its counted reading (15.3) is no better than the hold's; it failed its slide control;
  #814's physics checks were not run on it; and where it does gain, on gripping turns (-3.1), the gain is a correction per corner.
  If the owner chooses this form anyway: Y7's T0 as run, with its circuit-unseen row beside it.
- **A held-out read on the 11 reserved dates, if the owner authorises it (V1's is still not authorised, and a paired gain needs
  it), can show** whether the gain and the hold rate in gripping turns survive on dates no fit or threshold has seen, after about
  30 arms on these 27. One caveat: the sliding flag was first looked at on all 38 dates, and the recogniser is trained on it.
- **It cannot show** anything about a new circuit or corner (every corner in it is in the fit dates; development data already
  answer that), a milestone (15.5 against 14), or an open-loop simulator. A good number would look like more validation than it is.

## 4. The one sentence for the owner
No gain that our frozen readings count survives leaving the circuit out: on today's inputs the hold and the learner are then both worse than V1 on gripping turns (mostly at one circuit of three), and the reserved dates cannot test this because they are the same three circuits.
