# Round 4 brief (chair to the committee, 2026-12-26)

Read `cycle2.md` first: new target (all turns at or below 10% of the measured turn rate), the fixed figure, what is unchanged.
Then `r3/decision.md` and `r3/note-2026-12-26-opposite-lock.md` for where cycle 1 ended.

## What the chair measured since round 3 (development check dates, 27 dates, 7,668 turns; scripts `chair_target*.py`,
`chair_sideslip.py`, `chair_sizing.py`; per-turn tables `chair_target_dc.pkl`, `data/dev_windows.pkl`)

| | All | Gentle | Medium | Near limit | Direction change | Gripping | Sliding |
|---|---:|---:|---:|---:|---:|---:|---:|
| V1, % of turn rate | 17.2 | 11.4 | 11.2 | 12.9 | 24.7 | 12.4 | 40.4 |
| Shipped-law control | 17.9 | 14.0 | 13.1 | 13.7 | 24.7 | 13.6 | 39.7 |
| Simple formula | 19.7 | 11.5 | 12.4 | 14.9 | 28.4 | 14.4 | 46.3 |
| Measured yaw RMS, deg/s | 19.9 | 10.1 | 16.3 | 21.3 | 22.2 | | |

1. **Fitting is not the limit.** V1 on its own fit dates: 17.1 / 16.4 / 17.1; on check dates 17.2 / 17.9 / 16.1.
2. **A per-turn oracle is not enough.** Best time shift and best gain for every turn separately: all 14.7, direction change 21.7,
   gentle 6.6, medium 7.9, near limit 10.6. On gripping turns only: 10.3 (gain only 11.0; mean error removed 10.9).
3. **Where the squared error is.** Direction changes: 24% of fixes, 65% of squared error. Inside them, fixes within 0.5 s of a
   steering reversal: 14% of fixes, 63% of squared error, for the model and for the formula alike. Per-turn rank correlation of model
   and formula error: 0.64 / 0.80 / 0.87 / 0.97 by type.
4. **Sliding turns.** 388 turns (5.1%; 356 of them direction changes; 8.2% of fixes) hold 57% of V1's squared error. Direction changes
   without the flag score 13.3. Largest change of sideslip angle within 2 s (yaw minus lat_g x g / speed, integrated), median and
   share above 8 deg, by longest run of yaw opposing steering: none 2.1 deg, 0%; under 0.12 s 4.3 deg, 3%; 0.12 to 0.3 s 5.9 deg, 16%;
   0.3 to 0.6 s 8.7 deg, 67%; 0.6 s or more 13.2 deg, 85%. So the long runs are real slides; the 0.12 to 0.3 s group is mixed.
5. **Context of the 136 runs of 0.3 s or more (rough, to be redone properly).** In the second before the run: throttle median 0.40
   (88 part throttle, 39 above half, 6 braking, 3 coasting), longitudinal g median +0.08, lateral g median 1.08. Caveats: that second
   is after the slide began, not its onset; the rpm-against-speed statistic the chair tried is broken by gear shifts and has no
   base rate from ordinary corner exits. Treat the mechanism as open.
6. **Sizing the target (scaling V1's squared error by group).** All turns reach 10% with, for example, gripping 10 and sliding 10;
   gripping 9 and sliding 15 to 20 (9.8 to 10.6); gripping 8 and sliding 20 (9.9). With sliding untouched (40), gripping at 7 still
   gives 13.8. So the target needs both: sliding turns from 40 to about 20 or less, and gripping turns from 12.4 to about 9, which
   is below what the per-turn shift-and-gain oracle reaches (10.3).
7. A model-free number: gyro content faster than a 0.3 s running mean is 3.7% of turn rate.

V1 fixes rear grip at 2.0 so the simulated rear never lets go. That removed the simulated spins; it may also be what stops the
model following a real slide. Nobody has tested that.

## What I need from you (write `r4/<your name>.md`; do not message results, the file is the record)

- **Summary, at most 20 lines, at the top:** your reading of whether 14, 12 and 10 are reachable and what decides it.
- **Up to four hypotheses**, ranked. Each: mechanism; a numerical prediction in the figure's rows (which of gripping, sliding and
  the four types moves, from what to what); the result that kills it; the cheapest experiment that tests it (inputs from
  `dev_extra.pkl` it needs, rough compute, one experimenter). Rival mechanisms for the slides are wanted, not one story.
- **One ceiling test** you would trust: how low any model driven by the allowed inputs could go on check dates, and how to run it
  without fooling ourselves.
- **Anything the owner must decide** before a hypothesis can be a candidate (inputs under #814, extremes inside measured slides).
- You may run small read-only checks on development data yourself (4 workers at most). Do not fit candidates; that is for experimenters.

Save the memo, then stop. The chair merges the three memos into `r4/slate.md`.
