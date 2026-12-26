# F3: direction change defined by the car, not the wheel (chair, 2026-12-26; owner: "try that")

**Rule D.** A turn is a direction change if the gyro's yaw rate is beyond 5 deg/s in both directions, each for 0.2 s or more in a row
(the slide rule's numbers). Slides (rule S) are excluded first, as ruled. Every other turn takes its grip-level class as the repo
computes it (95th percentile of |lateral g| over the car's fixed grip constant: under 0.5 gentle, 0.8 or more near limit, else medium).
- **D1 (primary, the rule as stated):** rule D replaces the steering test. Old direction changes whose yaw does not reverse go to
  their grip-level class; turns of the other classes whose yaw reverses become direction changes.
- **D2 (comparison):** a direction change needs both the steering past 30 deg both ways and rule D. Nothing moves into the class.
**Runs.** (a) Reclassification only: F2's saved predictions and formula, rows under D1 and D2; the all-turns-without-slides figure
cannot change. (b) D1 refitted: V1's recipe with the draw's cells taken from D1's classes, seeds 814 to 816, slides out of fit and check.
**Known answer first.** The grip-level class recomputed from the saved lateral g must reproduce the repo's class on every turn that
is not a direction change today.
**Predictions.** Total without slides after the refit: within +-0.15 of 13.3. D2: direction change 14 to 15.5; the turns moved out
score 28 to 33 and raise near limit by 0.2 to 0.6. D1: direction change 13 to 15.
**Reading.** This moves error between rows; it is a gain only if the refit lowers the total. The gate is reported per class.
No reserved or chronological date is read; no repo file changes; no threshold is searched.
