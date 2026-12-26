# Round 5 brief (chair to the committee, 2026-12-26)

Round 4's seven reports are in `r4/exp-y1.md` to `r4/exp-y7.md` (summaries at the top of each; headers were frozen first and are
snapshotted in `chair_only/r4-headers/`). Read the summaries, and the body of any report that touches your own hypothesis.

## Round 4 in one table (check dates, seed 814; % of the measured turn rate)

| Arm | All | Gripping | Sliding | Runs 0.3 s or more | Verdict |
|---|---:|---:|---:|---:|---|
| V1 | 17.2 | 12.4 | 40.4 | 55.9 | reference |
| Y3 A0: hold the limit turn in a recognised slide (steering, speed, V1's state) | 16.1 | 12.4 | 35.9 | 47.8 | kill not fired; physics's 30 to 35 missed; seeds 815, 816: 16.0, 16.1 |
| Y3 A1: A0 plus throttle | 15.9 | 12.3 | 34.6 | 46.6 | kill not fired; 16.0 on both other seeds |
| Y3 B: A1 plus steering read 1 s ahead (owner's question) | 15.0 | 12.4 | 30.3 | 39.9 | evidence only |
| Y3 C: oracle, measured timing | 14.5 | 12.4 | 26.8 | 36.3 | not a model |
| Y4: rear side force cut by measured wheel slip (T2) | 17.3 | 12.2 | 41.1 | 58.7 | numerics's kill fired; physics's failure (a) |
| Y5 A: effort booked from pedals (T1) | 17.2 | 12.4 | 40.4 | | kill fired |
| Y5 B: rear stiffness falls with force | 17.15 | 12.3 | 40.4 | | kill fired (bias -2.65 against -2.85) |
| Y6: lateral g as second residual, rear free | 17.3 | 12.35 | 41.0 | | kill fired; spins at front grip +10% in 9 of 9 fits |

- **Y1 (floor).** No plateau in any row, so no milestone is closed by the slate's rule. Gripping bracket: 8.4 uncorrected at the
  tightest rung that holds and still falling, 6.1 corrected and flat; in grid units 7.6 to 11.3. Long runs have no twins: no floor.
  Throttle and brake in the match do not lower the floor (-0.10). A partner pass as predictor never beats V1.
- **Y2 (onset).** Before onset a slide is not in the inputs in any tier: recall at 2% false alarms 8.1 (T0), 11.1 (T1), 6.7 (T2);
  measured yaw and lateral g up to the decision add nothing. 0.32 s after onset: 46, 49, 61. Wheel-slip kills did not fire (areas
  0.79 and 0.76), but slip passes 5% before onset in 37% of long runs against a base of 13%. The two pilots are reconciled.
- **Y7 (learner).** See `r4/exp-y7.md`; its headline is appended at the end of this brief.

## What I need from you (write `r5/<your name>.md`; the file is the record, do not message results)

1. **Summary, at most 15 lines, first.**
2. **A ruling on each milestone (14, 12, 10) for all turns**, as exactly one of: reachable (name the arm or oracle that shows it),
   closed (name the rule and the measurements), or not shown reachable. The slate's closing rule stands: only Y1's plateau closes a
   milestone, and it found none. If you think the evidence now supports a different closing argument (for example Y2's recognition
   delay together with Y1's bracket and numerics's timing grid), write it out with its assumptions as a proposal; say what single
   measurement would settle it. Do not treat it as adopted.
3. **At most two experiments for round 5**, each with mechanism, prediction in the figure's rows as a paired difference against V1,
   kill, and cost. One experimenter each. Round 6 is the last round of this cycle, so say what you would keep for it.
4. **The candidate.** Whether the cycle should name a candidate now, which arm or combination (for example V1 with Y3's A0 hold),
   and which of the owner's questions it depends on.
5. **For the owner:** the shortest statement you can defend of what each open ruling buys in the figure (T1 inputs, T2 inputs, reading
   the steering ahead, a recognition rule that is a learner, extremes inside slides, judging gripping and sliding rows separately).

Rules as in `cycle2.md` and `r4/experimenter-brief.md`. Small read-only checks on development data are allowed (4 workers). No fits
of candidates. Save the memo, then stop.

## Y7

Y7 was still running its last control when this brief went out. Its report will be at `r4/exp-y7.md`; read it before you rule on
the milestones (if it is not there when you reach that point, rule without it and say so).
