# Cycle 2: charter addendum (chair, 2026-12-26)

The owner asked the committee to keep going with a new target. `charter.md` still applies except where this file says otherwise.
Round-3 record (`r3/`, hashed) is closed and is not edited.

## Requested outcome

1. **Target: yaw-rate error at or below 10% of the measured turn rate over all Inferno 86 turns**, slides included. The owner set it.
   Milestones on the way: 14%, 12%. Reference today: V1 17.2%, shipped-law control 17.9%, simple formula 19.7%.
2. A candidate (model change plus fit procedure) that reaches the furthest milestone it can under the rules below, or a documented
   finding that a milestone cannot be reached with the inputs available, with the experiment that shows it.
3. The chair records the outcome on #1137 at the end of the cycle.

## The figure (fixed before any run of this cycle)

`data/merit.py` (sha256 b18ac698...). M = 100 x (mean over dates of RMSE that date) / (mean over dates of the RMS of the measured
yaw rate that date), same fixes. Scored on the **development check dates** of the three rotations (fit on the other development
dates; `harness.rotation`). Report all seven rows every time: all turns, the four types, gripping, sliding.

"Sliding" is a flag made of measured signals only: the longest run with |steering| > 20 deg, |yaw| > 8 deg/s and opposite signs
lasts 0.12 s or more. It is a reporting split, not an exclusion: the target is on all turns. The 0.12 s value is frozen here.
It was first looked at on all 38 dates (`r3/note-2026-12-26-opposite-lock.md`), so the 11 reserved dates are not clean for it.

## Unchanged

- The repo's gate: each of the four turn types within +0.25 deg/s of the simple formula. A candidate must still meet it on
  development check dates. Do not minimise the all-turns figure directly if that breaks a type: the pooled loss did exactly that
  to gentle turns in cycle 1.
- "Not a pass" list of the charter, with one open point: a simulated |sideways speed| > forward speed in a turn where the real car
  measurably slid may be correct. Report extremes separately for gripping and sliding turns. Whether an extreme inside a measured
  slide still disqualifies is the owner's decision; do not assume either way.
- #814's physics checks. Whether engine rpm, gear, throttle and brake pressure may be model inputs under "no leak of measured motion
  after the first sample" is the owner's decision: propose it with evidence. The gyro, the accelerometers, lateral g, GPS course
  and anything derived from them are never inputs. They may be diagnostics, and lateral g may be a second fit residual.
- Validation firewall: development turns only. Nobody opens `chair_only/`. No held-out or chronological score of V1 or any variant
  exists, and none is computed in this cycle without the owner's go-ahead. V1's held-out read is still not authorised.
- Exclusions and approval boundaries of the charter (no commit, push, PR or issue comment by members or experimenters; `sl` only;
  `uv run` only; no machine settings in code or patches; nonblockers get one line, no investigation).

## New this cycle

- `data/dev_extra.pkl` (sha256 2d8b184a...), through `merit.extra()`: per development window, arrays on the turn's clock:
  lat_g and long_g (ground frame, from GPS), throttle (0 to 1), brake (bar), rpm, gear, lat_acc and long_acc (accelerometer),
  lat_tyre, x, y, course, lap, lat_g_doppler, lat_g_position, raw_yaw; plus session_start and the car's grip figure mu.
- `data/harness.py` (sha256 84236111...) and `data/candidate.py` (baccfe2a...) are frozen. New physics or fit code goes in a new
  module beside your report; import the harness, do not edit it.
- Experimenters work in their own worktree and write only under `r4/<id>/` (later `r5/`, `r6/`). Nobody enters `m4-impl`.

## Stop rule

At most three rounds (r4, r5, r6). Stop earlier when a candidate meets the target under the rules, or when the committee agrees,
with the experiment that shows it, that no remaining hypothesis could reach the next milestone. When your own assignment is done,
write the report and stop.


## Owner's rulings, 2026-12-26 (after round 5)

1. Stop fitting to slides; cut the dataset by a small set of defensible principles (`r6/principles.md`). No models in the filter.
2. Thresholds must be simple and defensible: rule S, steering beyond 30 deg against a rotation above 5 deg/s for 0.2 s (`r6/rule_frozen.md`).
3. **Slides are excluded for now**, from the fit data and from the scored turns. The figure and the 10% target are read on the
   remaining turns; the slide row and the all-turns figure stay printed beside it. "For now": the ruling is provisional and nothing
   in the repo (turn classification, gate, defaults) has been changed for it.

