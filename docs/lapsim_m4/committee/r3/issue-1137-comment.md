### M4 research committee: outcome — no candidate frozen

Work resumed from the handoff at `81f33cfaea31` with a committee of three reviewers (numerical methods, vehicle physics, validation design) and separate experimenters, over two rounds of pre-registered experiments and a final decision round. **The committee did not freeze a candidate.** One variant passed every measured item of the freeze rule except a pre-registered kill, which fired; the rule was signed before any result was read, so the variant was not frozen. **No held-out and no chronological score of any new variant was computed**: the single confirmatory read and the chronological blocks are still unused. No default, threshold or shipped model changed.

**Recovery check (the handoff's first action).** `scripts/resume_m4.py` replays cleanly: 11,226 windows per arm, 38 dates, 2,260,393 fixes, no nonfinite value, formula column equal to `review.csv`. Sample arm: gentle misses by 0.347°/s. Equal arm: inside all four margins (1.235 / 1.964 / 3.022 / 5.821 against 1.141 / 2.036 / 3.192 / 6.427), but rear grip 2.000 and rear stiffness 45.000 are on their bounds in every fold, with 1 nominal extreme and 33 at front grip +10%. Neither was a candidate.

**How it was run.** Experimenters saw training turns only. Development set: 27 dates in three inner rotations. Outer folds 5 and 9 (11 dates) were never fitted or scored by the experimenters; they are cleaner, not untouched, because the reviewers' first-round memos worked on a training set that contains them and the 0.5 exponent was first proposed there. Every hypothesis carried a mechanism, a numerical prediction and a kill criterion written before its run. Margins below are model minus formula yaw-rate RMSE per date on inner-validation dates, mean ± standard error over the 27 dates: development numbers, not the published score.

**What was established (development turns)**

*Simulated spins, start dependence, rear grip on its bound*
- A simulated spin needs a braking window with a large speed drop and a rear grip below a wall. The wall is set by the load law, not by the 65/35 brake split, drag or noise in the inferred effort: lowest rear grip without extremes is 1.92 as shipped; splitting brake force by axle load moves it to 1.86 (removes 6% of extremes); stiffness and grip ∝ load^0.5 moves it to 1.38.
- The starts that end elsewhere are the ones that begin at rear grip 1.6, below that wall. The 36-evaluation budget changed no selected fit.
- Under the shipped law the loss keeps falling as rear grip rises to 8 and as rear stiffness rises to 130–250: both bounds are where the fit is stopped, not estimates.
- Both exponents matter: grip^0.5 alone moves the wall (1.45) but keeps the error trend against braking effort (−2.5 to −2.7°/s per g, against −0.6 to −1.0 with both) and is 0.08°/s worse on three turn types. So #814's "stiffness grows in proportion to load" would have to change for this family.

*Gentle turns over-respond*
- It is a steady-state error and is in-sample. The pooled loss barely locates the ratio (+0.2 to +1.3% from 14 to 15.5; steady samples alone give 15.7–15.9), and gentle turns carry 4–7% of pooled squared error.
- Two changes help and partly add: the load^0.5 law (gentle margin +0.269 → +0.091) and a loss in the score's own form, mean over turn types of the mean over dates of RMSE (+0.269 → +0.055). Together −0.053 ± 0.050, with near limit −0.447 and direction change −0.840 still well below the formula.
- Ruled out as causes: the brake split, heavy-braking windows in the fit pool, per-installation delays (worth 0.03°/s), the evaluation budget, the draw at 240 turns or more.
- Not fixed: the gentle steady bias is still +0.55 to +0.64°/s in two of three rotations (setup B positive everywhere). Type-balanced weights, the fourth-power curve and a freed rear grip each remove part of it in the steady law; none removes it.

*The rear axle is not placed by yaw rate*
- With the new law and loss, a fitted rear grip ends 0.04–0.09 above its own wall and spins at front grip +10% in every fit (58 / 145 / 454 training-frame turns by rotation). Any fixed rear grip from 1.8 to 2.5 gives no extreme at the fit or at ±10% ratio or front grip, and no margin moves by 0.03 across that range.
- With rear grip 2.0 the objective is within 0.85% for rear stiffness 30 to 130; free fits land at 42–86 per radian depending on rotation and draw. The objective does not pull the rear rigid (130 against 35: +0.26 / −0.50 / +0.33%).

**The variant that came closest ("V1")**

Load^0.5 for axle stiffness and grip; rear grip fixed 2.0 and rear stiffness fixed 35/rad; ratio and delay per car, front grip and stiffness per setup; up to 40 training turns per setup and turn type (seed 814); the score-form loss; 8 starts; 200 evaluations.

| | Gentle | Medium | Near limit | Direction change |
|---|---:|---:|---:|---:|
| Shipped law, pooled loss, stable starts, 20 turns per setup and type (control) | +0.245 ± 0.087 | +0.112 ± 0.086 | −0.245 ± 0.074 | −0.823 ± 0.112 |
| V1 | −0.014 ± 0.056 | −0.198 ± 0.046 | −0.422 ± 0.042 | −0.824 ± 0.066 |

Over 15 fits (three rotations, five draw seeds): nothing on a bound; no extreme at the fit or at ±10% ratio or front grip on training or validation turns; 8 of 8 starts agree (ratio within 0.06%, other values within 0.9%); gentle margin + 2 se at most +0.119; gentle by rotation −0.19 / +0.10 / +0.12. The load law exists as an opt-in working-copy patch to `bicycle.py` (two powers, default 1.0): defaults bit-identical, every #814 check passes at (1, 1) and (0.5, 0.5).

**Why it was not frozen.** The pre-registered "rigid rear" kill read: with rear stiffness freed under a raised bound, a fit above 100/rad or above twice a front stiffness in two or more rotations means no candidate. Three of nine free fits were at 2.16, 2.27 and 2.008 times the lowest front stiffness, one in each rotation (none above 100). All three reviewers independently ruled it fired, including its author. Provenance, since the first decision below turns on it: the author's original design had one fit per rotation (seed 814), on which the clause is exceeded in rotation 2 only and the kill would not have fired; the three-seed reading entered through the chair's slate and the experimenter's frozen header, both written before any run, and is the only reading on record from before the results. All three also record that this clause is a poor test of a rigid rear — along the profile the front stiffnesses follow the rear, so "twice a front stiffness" is roughly "rear stiffness above 65–74" — and that this is a reason to write a better test, not to reread the kill after its result.

**Disclosures.** All 38 dates were used to diagnose the failure, so any later read is exploratory. The score-form loss was not chosen blind: a balanced loss had already been seen to clear gentle turns on held-out dates (the equal arm above). Rear grip 2.0 with a load^0.5 grip law is an effective coefficient, not a tire value. On five draw seeds V1's ratio range is 0.34 / 0.17 / 0.31 against a 0.3 limit that the rule applied to three seeds.

**Owner's decisions**
1. Whether "no candidate" stands; or V1 gets its single held-out read with the kill's firing on record (reviewers' predictions on file: gentle +0.02 to +0.04, medium −0.17 to −0.23, near limit −0.38 to −0.42, direction change −0.75 to −0.82); or a new cycle registered in advance.
2. If V1 is ever shipped: both load exponents (#814's stiffness sentence; the four-wheel gap of 0.17 against 0.01°/s must be measured again before M5); rear grip and rear stiffness fixed instead of fitted; the loss; training-turn count, evaluation budget and start grid.

**Hypotheses for a later cycle (not run)**
- Yaw rate fixes only the difference of the axle compliances plus one lag shared with the delay; measured lateral g as a second residual would place the rear stiffness.
- The rear's braking demand is overstated under recorded speed (hard friction circle, fixed split, engine braking); pedal mode with recorded brake pressure on the same windows would test it.
- The remaining gentle excess is a low-g steering effect (on-centre gain, or a per-session zero or yaw-scale leftover from #813), not tire-curve shape.

The committee's memos, pre-registered experiment reports, the patch and the unrun scripts for the held-out read and the chronological check (blocks built; turn table matches the handoff's hash, 2,983 turns / 619,212 fixes) are kept locally and are not yet versioned. Non-blocking findings from the review are in #1168. Keep this open before M5.
