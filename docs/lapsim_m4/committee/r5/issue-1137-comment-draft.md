### M4 research committee, cycle 2: a figure of merit, and why 10% was not reached

**No held-out or chronological score exists.** Everything below is on the 27 development dates (7,668 turns), scored on
dates the fit did not see. No default, threshold or shipped model changed.

**The figure.** Yaw-rate error as a percentage of the measured turn rate: RMSE per date over the RMS of the gyro's yaw rate on the
same fixes, dates averaged. 0% is a perfect match; 100% is no better than predicting the car never rotates. The owner set a target
of 10% over all turns. The gate (each turn type within 0.25°/s of the formula) is unchanged.

| | Circuits already driven | A circuit never seen |
|---|---:|---:|
| Simple formula | 19.7% | |
| V1 (cycle 1's variant) | 17.2% | not run |
| V1 plus a hold through recognised slides | 15.5% (15.3, 15.6 on two more draws) | 19.3% |
| V1 plus a learned correction, as measured | 10.8% (9.5% with engine rpm) | 17.9% |

**Outcome: 10% is not reached and is not shown reachable; neither are 12% and 14%.** The only arms near the target get there by
memorising corners and by reading the driver's own correction in the recorded steering.

**What was established**
- **Slides carry the error.** In 388 turns (5%) the measured yaw opposes the steering for 0.12 s or more; they hold 57% of V1's squared
  error. The long ones are real slides. Direction changes without them score 13.3%, like other corners: a counter-steer past 30°
  is what puts a corner in that bin.
- **A slide is not in the inputs before it starts** (recall 7 to 11% at 2% false alarms, with or without pedals, gear and rpm). It can
  be recognised once the driver starts to unwind the wheel.
- **The two-wheel model itself did not improve.** Rear side force cut by measured wheel slip, longitudinal force booked from the
  pedals, a rear stiffness that falls with force, lateral g as a second fit residual: all failed their pre-registered tests.
- **Holding the limit turn rate through a recognised slide** takes all turns from 17.2% to 15.5% in replay. The recogniser has to be a
  learner (three closed-form rules kept a tenth of the gain or never fired) and on an unseen circuit it is worse than V1.
- **A learned correction** reaches 10.8% where the corners have been seen. With the circuit never seen it is no better than V1 over
  all turns (+0.8, interval -1.6 to +3.4) and worse by 3.4 points on gripping turns (4.0 with only the corner unseen); it keeps
  about half its gain on sliding turns. Most of the loss, for the hold too, is at one circuit of three (Fuji).
- **Fitting is not the limit:** V1 scores the same on its own fit dates as on unseen dates.

**Owner's decisions:** what the figure is for (replay on driven circuits, or the simulator M5 builds on); whether corrections of the
track model by corner are allowed; inputs under #814 (pedals and gear buy 0 to 0.35 points, rpm 0.3 to 0.9 for a learner and nothing
as a model term). V1's held-out read and the chronological check are still unrun.

The record (memos, pre-registered reports, scripts) is kept locally with cycle 1's and is not yet versioned.
