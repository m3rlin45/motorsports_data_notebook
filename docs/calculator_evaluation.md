# Evaluating the tire pressure calculator

The shipped calculator reads simulated entries alongside logged ones.
`served` applies the shipping rules and `calculator` uses logged entries.
See [tire model](tire_model.md) §2.12, Gate F onward, for the first
experiments and [the detailed protocol](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/calculator_evaluation.md#L1-L351) for earlier examples.

## One command

~~~sh
just tire-sim-compare
~~~

This runs Gate F, the standing holdout, the KK split and its comparison,
pace margins and fastest fractions 0.25, 0.5, 0.8 and 0.9. Run repeated
draws separately to estimate uncertainty. Reports go under
`workspace/lapsim/reports/`. Use `just tire-lapsim <command>` for one
comparison. The first set of about fifty folds took roughly an hour
on eight cores. `workspace/lapsim/cache/pressure_folds/` stores fits
keyed by omitted sessions, data and fit source. Strict folds need GSI
tiles under `workspace/lapsim/gsi/`.

## Which measure answers which question

| question | measure | command |
|---|---|---|
| Is a calculator more accurate in everyday use? | hot-pressure MAE over held-out folds | `check-pressure-holdout` |
| Does it hold up on the fastest laps? | the same at P75, P90, P95 | in the same report |
| Is a difference between two runs more than the choice of folds? | the spread of the MAE over draws of the folds | `check-pressure-holdout --draws 16 6:3` |
| Does it hold up at a pace it was not trained on? | the same, fastest sessions held out | `check-pressure-holdout --fastest F` |
| Would fitting a car apart help? | the same folds refitted, row for row | `--split`, then `compare-pressure-holdouts` |
| Pace table or direct simulation? | the two side by side on the same rows | in every holdout report |
| What does it do at a track the car has never run? | recommended cold pressure against paired real days | `check-pressure` |

## Standing holdout

`just tire-lapsim check-pressure-holdout` writes `FH_pressure_holdout.md`.
Use the session buckets of `just tire-predict-holdout --n-folds 20`.
Hold out two sessions per (track, car, condition) per fold, drawing
from dry buckets of at least ten and wet buckets of at least three.
Changing weather or labels can move sessions between buckets. Keep
baseline folds fixed for paired comparisons and disclose any redraw.

Use the pit-exit temperature, entry out-lap, N flying laps at the
session's 25th-percentile flying time and known compound. The residual
is predicted hot gauge pressure less TPMS at lap end. Report MAE and
signed bias in bar, pooled and by tire, car, condition and cell.
Fit each fold once and compare arms on common rows.

| arm | what answers for the session's cell |
|---|---|
| `calculator` | the fold's own entry: the current calculator, fitted on the fold's strict inputs (so not row for row `tire-predict-holdout`, which keeps the leaks below) |
| `table` | the simulation, as a precomputed pace table read at the typed lap time |
| `direct` | the simulation, the lap of the typed lap time driven for the asking, in the session's air |
| `direct_setup` | the same with the day's logged shift point and gears |
| `served` | the fold's simulated entries placed using the rules that ship |

### Strict inputs

Under the owner's #448 ruling (2026-12-15), exclude the held-out
sessions and only those sessions from every fitted input.

- Refit K, τ, κ, shares, compound multipliers, frame factor and
  typical use. Retain driver inputs, powertrain and air.
- Rebuild affected layouts using remaining build verdicts, lines,
  curvature, grade, out-lap joins and GSI bank. Lay both training and
  held-out sessions on these tracks. Where no track can be built, use
  ground-frame heat without a simulated entry.
- Rebuild sample tables, car limits, braking use and setup from sessions
  left. A day with no remaining session has no observed setup.
- Estimate the gas-loss threshold on training tires. Score with human
  or seeded compounds only. With neither use the car's condition K,
  set `compound_known` false and report known-compound MAE alongside.

`--held-out-leak tracks cars compounds cleaning` restores selected old
inputs to measure leakage. Keep `__leak-<name>` runs separate and quote
the strict run. The sensor frame requires `tracks` leakage. The legacy
`tire-predict-holdout` differs even in the logged arm.

### Reading the residuals

A row is a corner and lap, once per draw. Score late starts from their
first valid reading (`anchor_kind = first_lap`) and report separately.
These can be hotter than the pit exit. On 2026-12-16 the shipped MAE
was 38.07 mbar on these rows versus 35.45 from pit exit.

Convert pressure from the anchor speed to the sensor's lap-end speed
with `f_speed = (1 + κ v_anchor²)/(1 + κ v_end²)`. Logged end speed
adjusts the observation only. It does not set driving pace.

Report P75, P90 and P95 of pace among the same raw car, track and
condition. Each session has one typed time, so its fastest laps can
outpace the plan. Compare table and direct predictions row by row and
MAE session by session. The constants in every arm were fitted on
logged heat. Even 5% too little heat improved three of five Gate F
S2 cells. A 1 mbar gap alone cannot establish better heat physics.

Folds cannot undo choices made after seeing these sessions. Only new
sessions independently test the typical heat percentile (75 → 50),
raw-car guard (two training sessions plus a curve, §2.5a) and wet
threshold ([0.98 mm](track_moisture.md), §4.6).

## The noise floor: many draws of the folds

~~~sh
just tire-lapsim check-pressure-holdout --draws 16 6:3
just tire-lapsim check-pressure-holdout --draws 16 6:3 --arms calculator served
~~~

`--draws COUNT[:PER_BUCKET] ...` runs seeds 0 through COUNT−1 at each
scheme's size (default `--n-per-bucket`). Seed 0 slices sorted sessions.
Others shuffle within buckets. Here 16 draws at two and six at three
reuse identical folds. This took about twenty standing runs.
`--workers` defaults to half the available CPUs.

Read `FH_draws_pressure_holdout_draws__draws__<hash>.md`. Each row has
`draw`, `seed`, `n_per_bucket` and `fold`. Other sections pool draws.

1. Compare configurations within the same scheme on the same draws.
   Count and omit sessions missing from any draw of an arm. Report
   row-weighted MAE per draw, mean, SD and range for all, dry and wet.
   Compare wet results to the wet floor, which is much wider.
2. Compare simulated minus logged on rows both have. A single-draw
   difference inside the SD across draws is unresolved. For n paired
   draws report the mean difference and its SD/√n for fold uncertainty.
3. Average each session's difference across draws, then report SE by
   session and clustered by date. Require evidence against both fold
   and session/date uncertainty. The same sessions recur in other
   combinations. Pairwise differences of session-weighted draw means
   share draws and supply no independent confirmation.

## A lap time under anything trained on

`just tire-lapsim pressure-pace-margins` → `FHM_pressure_pace_margins.md`
`just tire-lapsim check-pressure-holdout --fastest 0.8` → `FHP_pressure_holdout_pace__fast80.md`

The same evaluation with the folds replaced by a holdout by pace: per raw
car and track with ten dry sessions, the fastest fraction of them (by
typed lap time) is held out of every model, one fold a cell. The first
command makes no fit and shows what each fraction asks for; at a quarter
the held-out sessions are only half a per cent under their training pace,
at 80 to 90 % they are 2 to 6 % under and most are under every single lap
left in training. The report adds the breakdown by how far under the
training pace a session is (under every lap left; more than 2 % and 3 %
under), over every cell and per cell.

Know what it is: a pace not seen *at that track* (the car's sessions at
its other tracks stay in training), and at 80 to 90 % a cell's training
is a handful of its slowest dry sessions.

## A change to the pooling of the cars

`just tire-lapsim check-pressure-holdout --split KK-F KK-F-V2` → `FHS_pressure_holdout_split__split-KK-F+KK-F-V2.md`
`just tire-lapsim compare-pressure-holdouts --a "" --b __split-KK-F+KK-F-V2` → `FHC_pressure_holdout_compare.md`

`--split` fits the raw cars named as a pooled car of their own (named
after the first) on the same folds; it changes the pooling for that
process only and writes nothing. `compare-pressure-holdouts` then sets
two saved runs against each other row for row: each arm's MAE and bias in
both, per raw car, per raw car and condition, and the change session by
session. The saved rows are
`workspace/lapsim/cache/pressure_rows/holdout_rows<tag>.parquet` (tags:
none for the plain run, `__split-<cars>`, `__fast<percent>`, and the
others above); any two of the same kind can be compared, a run of
several draws only with another run of draws.

## A track the car has not run: gate F

`just tire-lapsim check-pressure` writes `F_pressure.md`. Use
`--yardstick` to inspect logged repeatability. Hold out all sessions
of a pooled car at one track from pressure and car fits. At Tsukuba
and Fuji use tracks built from other cars. Compare the cold pressure
recommended for flying lap 5 against the day's own heat in mbar.
Count a raw car × track × tire as passing when the simulation is as
close to the day as another logged day. Use only shared stints.
In `heat` supply the day's lap time everywhere. In `chain` let each
entry supply time and out-lap.

Keep controls for heat off by 5%, another car, power ×0.85 and lap
time off by 1%. Compare the fallback, logged and simulated entries
leaving the date out, and shipped rules. Report TPMS pressure at lap 5
separately, same-day wet comparisons, chronological first visits and
the cost per raw car of pooling.

## Changing something and measuring again

- A change to the pressure model's fit, or to the dataset, refits every
  fold by itself (the cache is of the fit's source and the data's files;
  add a module to `pressure_gate._FIT_SOURCES` when the fit starts to
  depend on it). A change to the lap simulation or to the scoring does
  not refit.
- When changing a track or car model, run the lap simulation's gates
  (`check-track-truth` for tracks, `check-car-fit` and
  `check-car-holdout` for cars), then `just tire-sim-compare`.
  Run `check-track-holdout` before `check-car-holdout` to save the
  tracks built from other cars' laps for the E2 heat comparison (#590).
- After a tire dataset refresh or a change to a car model or track,
  run `just tire-lapsim export-entries` before
  `just tire-build-warmup-table`. The warmup build places the existing
  export in `tire_model.json`. An ordinary data refresh at existing
  layouts uses the committed tracks. When updating the tracks, review
  the B2 output under `data/lapsim/tracks/` before exporting.
- Write the numbers that matter into `docs/tire_model.md` §2.12: the
  reports live in `workspace/`, which is not committed.
- Compare like with like: the same folds, the same rows (every table
  here is on the rows all its arms have), and the per-session difference
  with its standard error before calling a gap real.
- Before calling a change in the MAE real, set it beside the noise floor
  of the same scheme (`--draws`): a change inside the spread over the
  draws is the folds, not the change; and give the standard error by
  session and by date beside it, which the draws do not hold.

## Where the code is

| piece | file |
|---|---|
| the standing holdout, split into fit / prepare / score | `tire_model/validate.py` (`_fit_fold`, `_prepare_fold_laps`, `_score_fold_laps`) |
| an entry, placing it in a fold's model, the recommended cold pressure | `tire_model/lapsim/pressure.py` |
| the folds, the arms, every report above | `tire_model/lapsim/pressure_gate.py` |
| a fold's own tracks, and laying a session on them | `tire_model/lapsim/fold_tracks.py`, `session_lay.py` |
| the cleaning threshold of the sessions left | `tire_model/cleaning.py` (`holding_out`) |
| a pace table as the laps the heat chain reads | `tire_model/lapsim/export.py`, `pace.py` |
| the fed use (the lap an entry stands for) | `tire_model/lapsim/car_gate.py` (`fed_use`) |
| the commands | `tire_model/lapsim/cli.py`, `justfile` |

