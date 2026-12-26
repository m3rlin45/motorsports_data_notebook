# Y5: gripping turns under power and braking (6 workers)

**Question.** V1 turns less than the car under power and under hard braking at high lateral g. Does booking the longitudinal force
to the right axle, or letting the rear's cornering stiffness fall with it, remove that?

**Sources.** `r4/m4-numerics.md` H3 and "Where the gripping error is"; `r4/m4-physics.md` H3 and section 4.

**Arms (new module under `r4/y5/` wrapping the harness; V1's procedure plus the one new value each; three rotations, seed 814).**
- **A, effort booking (tier T1 inputs: throttle, brake, gear).** Brake force only while brake pressure is above zero, split front to
  rear by one fitted bias; engine braking to the rear when off throttle in gear; drag to the body.
- **B, rear stiffness falls with longitudinal force (no new input).** Rear cornering stiffness scaled down with the rear's
  longitudinal force, one fitted parameter; the grip cap left where it is.
- With the new value at its neutral setting each module must reproduce V1 exactly before any fit.
- B is the round's only unconditional **candidate arm**. A is a candidate arm only if the owner allows T1 inputs; run it as evidence.
- A third arm with both only if both survive their kills, and only on seed 814.

**Predictions to beat or miss.** A (numerics): near limit 12.9 to 12.3, gripping 12.4 to 11.7-12.0, sliding unchanged; kill: model
gain under brake over 5 bar above 0.8 lateral g stays below 0.95, or gripping improves by under 0.3. B (physics): gripping 12.4 to
11.9-12.2, near limit 12.9 to 12.4-12.7, all 17.2 to 16.8-17.1, the bias above 0.25 g of acceleration at 0.9 to 1.1 lateral g from
2.9 to under 1.5 deg/s; kill: that bias does not halve, or gentle or medium worsen by 0.2, or any extreme at front grip +10%.
Put your own predictions in the header.

**Deliver.** Rows against V1 for each arm; the two bias tables (by throttle, brake and wheel-slip cut as in numerics's table; by
lateral and longitudinal g as in physics's); the gate; extremes; the fitted new values and their agreement over starts and rotations.

## Amendments after the authors' wording sign-off (these override the text above)

- **Arm A, gain (numerics):** defined as in Y4 (sum of model yaw x gyro yaw over sum of gyro yaw squared) on gripping fixes; V1 is at
  0.94 (0.8 to 1.1 lateral g) and 0.92 (above 1.1). Numerics's third prediction ("The rear-grip wall under braking moves below 1.3")
  is not tested this round.
- **Arm B (physics):** add "sliding unchanged" to the prediction. "The bias is the mean of (model yaw minus gyro yaw) times the sign of
  `lat_g`, over fixes of gripping turns with |`lat_g`| above 0.9 and up to 1.1 and `long_g` above 0.25, check dates of the three
  rotations together (`r4/m4-physics/d03_grip.py`, table A). V1 is at -2.85 deg/s; 'does not halve' means it stays beyond -1.43."
  "Gentle and medium are the figure's rows against V1's 11.4 and 11.2. An extreme is the harness's count at the fitted values with
  front grip times 1.1, on any rotation."

