# Candidate V1 (draft for the committee's decision; becomes `r3/candidate.md` at the freeze)

| Element | Definition |
|---|---|
| Model | `bicycle.py` with `r2/exp-z6.patch`: axle stiffness and axle grip = static value times (axle load / static axle load)^0.5, both axles (`stiffness_power = grip_power = 0.5`). Everything else as shipped: tanh, friction-circle sharing, brake bias 0.65, no drag, recorded-speed mode, Heun at 5 ms |
| Fixed | Rear grip 2.0. Rear stiffness 35 per radian |
| Fitted | Per car: steering ratio (3 to 30), delay (0 to 0.3 s). Per setup period A, B, C: front grip (0.6 to 2.0), front stiffness (3 to 45 per radian) |
| Training turns | `h.draw(train, 40, 814)`: up to 40 turns per setup and turn type, cycling through shuffled dates without replacement |
| Loss | Mean over the four turn types of the mean over dates of yaw-rate RMSE on those turns |
| Starts | 8: ratio 12 or 16, delay 0.05 or 0.10 s, front grip 1.15 or 1.40 (all setups); front stiffness 26.25. Up to 200 evaluations each |
| Selection | Lowest objective of the 8. No screen |
| Code | `data/candidate.py`: `c.fit(sample, c.A, loss="score", rear_grip=2.0, rear_stiffness=35.0)` |

Owner's decisions it needs: the load law (changes #814's "stiffness grows in proportion to load" and the grip rule); rear grip and
rear stiffness fixed instead of fitted; the loss; the number of training turns and evaluations; the start grid.
Not blind: a balanced loss had already been seen to clear gentle turns on held-out dates before the committee met (`held.csv`).
