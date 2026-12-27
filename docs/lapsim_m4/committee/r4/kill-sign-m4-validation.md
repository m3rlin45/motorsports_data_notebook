# Wording sign-off: m4-validation (round 4)

Wording only. Each item is CONFIRMED, REPLACE (the text misstates mine; exact sentence given) or ADD (a sentence of mine that is
left out; exact sentence given, for the chair to carry or not). One clarification is marked as such: it is not in my memo and is
the chair's to adopt. The arithmetic behind it is in `r4/m4-validation/zero_slide.py` and `.txt` (the saved V1 table; nothing
fitted or simulated).

## r4/slate.md

1. **"Agreed, and settled without a slot"** (V3 at 40.3) and **"what starts a slide"** ("Validation: open; test whether onset is in
   the inputs"): CONFIRMED.
2. **Floor pilots**, "7.3 to 8.5 extrapolated (validation)": REPLACE. That is half of my bracket. Use:
   "7.3 to 8.5 extrapolated, 10.6 to 11.8 at the closest match (validation)".
3. **Ruling 1**: REPLACE. The sentence is my "Direction of bias" line, but my steps 3 and 5 qualify "reachable" and the ruling
   drops that. Use:
   "A learner or an uncorrected loose-twin estimate sits above the true floor and can never show a milestone unreachable (validation
   3). Reachable within the rules is shown only by an actual predictor on allowed inputs at or below the milestone on check dates;
   the partner's yaw as a predictor counts as 'reachable by a corner-aware predictor', and only with partners from the rotation's
   fit dates."
4. **Rulings 2 and 3**: CONFIRMED. Y3 arm B (reading the steering ahead) is outside my rule 5; it stands as the chair's labelled
   exception, not under my rules.
5. **Ruling 4**, "(validation H1; answered above)": CONFIRMED. Numerics' sweep counts simulated slides on gripping against sliding
   turns (67 against 48 at 1.45, 869 against 171 at 1.35), which is the second limb of my kill, and no value tried lowers the
   sliding row. Both sweeps are without a refit; V3's rows are the refit.
6. **"What the results decide", first bullet**: REPLACE. It differs from my memo in two places.
   - My H3 kill reads a gripping plateau over 11 as "gripping cannot help, and 12 needs sliding at about 16 to 19". It does not
     close 12.
   - My step 5 closes a milestone when "those plateaus put in the grid give all turns above the milestone". The thresholds 10 and
     11.5 put numerics' timed-slide columns (a model perfect inside the slide, exact or 0.08 s late) in the grid for the flagged
     turns. Those are not plateaus.

   Step 5 says "within a type"; my H3 kill and brief Y1 item 3 apply the same rung rule to the gripping row, and that is the
   reading I intend. Step 5 does not say what a row with no plateau takes. **Clarification, for the chair to adopt or reject:** it
   enters at zero error, the only value that cannot overstate a floor. This follows from my step 6 ("no floor available") and from
   the slate's own "Y1 gives no floor for long slides, so nothing else closes one". The bullet then reads:
   "A milestone is closed only by Y1's plateau rule: the plateaus are put in the grid and every row without a plateau enters at
   zero error. 10% closes if the gripping plateau is at or above 10.7 (all turns are then 10.07 with every flagged turn at zero
   error). 12% is not closed by the gripping plateau alone (that would take 12.8, above V1's 12.4); it closes only if the flagged
   rows have plateaus of their own. Y1 gives no floor for long slides, so nothing else closes one."
   If the clarification is rejected, the smallest change that stops misstating H3 is to replace "12% closes if it is at or above
   11.5." with: "At or above 11.5, 12% needs slides timed to better than 0.08 s; that is not a closure."
7. **"Round 5 goes to..."** (three bullets): the thresholds are the chair's. CONFIRMED that none is attributed to me. My own
   reading of a T1 recall between 50 and 70% is "open": neither my prediction nor my kill.
8. **"How the cycle can end"**: CONFIRMED, reading "under the rules" in "Target met" as including my rule 8 (named arm, seeds 814
   to 816, the number of arms run in the cycle beside it), and "Y1's plateau closes it" as item 6 above.
9. **Input tiers**: my H2 had throttle and brake as the second tier and rpm with gear as the third. I accept the slate's tiers
   (gear in T1) for my prediction and my kill: CONFIRMED.
10. **A prediction of mine that no brief records**: ADD under "Disputed: how a model can follow one":
    "Validation (a prediction, not a bound): with inputs up to throttle and brake, no candidate takes the sliding row under 30 or
    the row for runs of 0.3 s or more under 40."

## r4/experimenter-brief.md

1. Scoring rows, direction changes with and without flagged turns, paired differences with a bootstrap over dates, the confusion
   table, extremes split by gripping and sliding, the named candidate arm and its seeds, and the "never inputs" list: CONFIRMED.
2. **"Causal inputs only"**: REPLACE. As written ("uses inputs up to t") it rules out V1's own procedure, which my rule 5 keeps.
   After "The prediction at time t uses inputs up to t." insert:
   "As shipped, the effort is a centred difference of speed over one fix and inputs are interpolated between fixes; that stays."
3. **Same paragraph**: ADD after "session or circuit identity." (my rule 6):
   "Track position is used only through the bank and grade the harness already supplies. Parameters per setup period stay."
4. **"Against V1"**: ADD (my rule 2): "A level is quoted with its interval."
5. **"Model arms also report"**: ADD (my rule 4):
   "A sliding row that moves by more than 3 under ratio or front grip +-10% is a fit on a cliff: report it."

## r4/brief-y1.md

1. Items 1, 2, 5 and 6: CONFIRMED. The third matching tier (gear and rpm) and the repeat of the correction with the formula and
   with no corrector are the chair's additions; they do not change my protocol.
2. **Item 3**: ADD my step 3's last sentence:
   "The partner predictor knows the corner, which the rules forbid: it counts as 'reachable by a corner-aware predictor', and only
   with partners from the rotation's fit dates."
3. **Item 4**: ADD my step 4's last sentence:
   "The corrected value has no guaranteed sign of error, because V1's sensitivity to mismatch is not the car's."
4. **"Header must state"**: REPLACE. The parenthesis gives half of the reading rule, and the half left out is the part that decides
   a milestone. Use my step 5 whole:
   "Unreachable: only if, within a type, the floor changes by under 0.3 over the two tightest rungs that still hold 200 pairs on 15
   dates, corrected and uncorrected alike, and those plateaus put in the grid give all turns above the milestone. Reachable within
   the rules: only by an actual predictor on allowed inputs at or below it on check dates. Otherwise open."
   If the chair adopts the clarification of slate item 6, add after it: "The gripping row is read by the same rung rule. A row
   with no plateau enters the grid at zero error (`r4/m4-validation/zero_slide.txt`)."
5. **My H3 prediction and kill** are not quoted (the header asks for the experimenter's own). ADD:
   "Validation predicts (other-date pairs, on the same fixes as the model): gentle 9 to 11, medium 8.5 to 10, near limit 7.5 to
   9.5, unflagged direction changes 8 to 10, gripping 8 to 10. Validation's kill: a gripping plateau under 7 (then 9 is not
   excluded and 10 stays open), or over 11 (then gripping cannot help, and 12 needs sliding at about 16 to 19)."

## r4/brief-y2.md

1. Items 1 to 3 (onset from sideslip rate as a label only; positives and negatives; a classifier held out by check group in three
   tiers; recall at a 2% false-alarm rate; one arm held out by circuit) and my predicted recall (15 to 30% in T0, 30 to 50% in
   T1): CONFIRMED, with gear in T1 as accepted above.
2. **The kill's label**: REPLACE. My hypothesis is not "onset is not in the inputs". Use:
   "Kill for 'whether and when the car slides is only partly in the inputs' (validation): recall of 70% or more at 2% false alarms
   in T1. Then onset is in the inputs and 12 is open."
3. **Reading by rival**: ADD to "Deliver" (my H2, restated in the slate's tiers):
   "Validation's reading: a gain from T0 to T1 that comes from throttle favours power, from brake entry; low recall in every tier
   favours grip state; a gain only in T2 means wheelspin can be measured but is not commanded."
4. Items 4 to 6 and the two wheel-slip kills are not mine: no comment.

## Nonblockers

- Slate, first decision bullet: "slides timed to 0.08 s give 10.2 or more" at a gripping plateau of 10. Numerics' grid has 10.2 in
  its exact-timing column and 10.7 at 0.08 s.
