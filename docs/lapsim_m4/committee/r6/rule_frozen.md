# The slide rule's thresholds, chosen before scoring (chair, 2026-12-26)

Owner: no models in the filter, and the thresholds must be simple and defensible. Chosen from `r6/chair_rule_measured.txt`, which
reads recorded steering, gyro yaw and (for the confirmation column) the sideslip swing; no model output, no error column.

**Rule S: a turn is a slide if for 0.2 s or more the steering is beyond 30 deg one way while the gyro shows the car rotating faster
than 5 deg/s the other way.**

| Number | Where it comes from |
|---|---|
| 30 deg of steering | The repo's own number: `turns.windows` calls a turn a direction change when the steering passes 30 deg both ways. A slide is the case where it passed 30 deg against the rotation. |
| 5 deg/s of yaw | Above the gyro's noise: sample scatter 0.31 deg/s, 99.9% of samples within 2.2. The count barely depends on it (230 / 221 / 200 / 186 turns at 3 / 5 / 8 / 10 deg/s). |
| 0.2 s | Five samples in a row at 0.04 s: a held correction, not a twitch or a noisy sample (steering scatter reaches 5.7 deg). The one judgement call: 324 turns at 0.12 s, 221 at 0.2 s, 111 at 0.32 s. |

Measured-only facts for rule S: 221 of 7,668 turns (2.9%); 219 come from "direction change", which keeps 705; an independent check
(sideslip swing over 5 deg, from gyro, GPS course and speed) agrees in 95% against 9% of all turns.
The earlier flag (20 deg, 8 deg/s, 0.12 s; 388 turns, 81% agreement) had numbers picked by eye; it is kept as a comparison row only.
The figure for rule S is scored after this file is hashed. The rule is not revised after the score.
