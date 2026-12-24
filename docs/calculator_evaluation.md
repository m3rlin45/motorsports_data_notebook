# Evaluating the tire pressure calculator

The shipped calculator reads the simulated entry of its exact track,
car and condition (schema 6). Cells without an entry have no prediction.
The standing holdout scores that same model using the shipping rules
(`lapsim/served.py`) and the calculator's lookup (`predict.cell_row`).
See [tire model](tire_model.md) §2.12, Gate F onward, for the experiments.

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
keyed by omitted sessions, data and fit source.

## Which measure answers which question

| question | measure | command |
|---|---|---|
| How accurate is the calculator in everyday use? | hot-pressure MAE over held-out folds | `check-pressure-holdout` |
| Does it hold up on the fastest laps? | the same at P75, P90, P95 | in the same report |
| Is a difference between two runs more than the choice of folds? | the spread of the MAE over draws of the folds | `check-pressure-holdout --draws 16 6:3` |
| Does it hold up at a pace it was not trained on? | the same, fastest sessions held out | `check-pressure-holdout --fastest F` |
| Would fitting a car apart help? | the same folds refitted, row for row | `--split`, then `compare-pressure-holdouts` |
| What does it do at a track the car has never run? | recommended cold pressure against paired real days | `check-pressure` |

## Standing holdout

`just tire-lapsim check-pressure-holdout` writes `FH_pressure_holdout.md`.
Use the session buckets of `just tire-predict-holdout --n-folds 20`.
Hold out two sessions per (track, car, condition) per fold, drawing
from dry buckets of at least ten and wet buckets of at least three.
Changing weather or labels can move sessions between buckets. Keep
baseline folds fixed for paired comparisons and disclose any redraw.

For M1's alternative split, run
`just tire-lapsim check-pressure-holdout --by-date`. It assigns all
sessions with laps to ten folds by `hash_fold(date, k=10, seed=0)`,
leaving every session of a date out together. The saved rows have the
`__date` tag. Compare both versions of the date split on the same rows
as the standing split as well as on its full set of scored rows.

To reproduce M1's date result on the standing population, run both
splits in the same checkout. Match by session, lap and tire
across splits. The fold numbers differ. Keep the date run's own fold
numbers when comparing versions.

~~~sh
uv run python - <<'PY'
from pathlib import Path
import pandas as pd

saved = Path("workspace/lapsim/cache/pressure_rows")
keys = ["session_id", "lap_num", "corner"]
standing = pd.read_parquet(saved / "holdout_rows.parquet", columns=keys)
dates = pd.read_parquet(saved / "holdout_rows__date.parquet")
same = standing.merge(dates, on=keys, how="left", validate="one_to_one")
assert same.resid_bar.notna().all()
print(len(same), 1000 * same.resid_bar.abs().mean(), "mbar")
same.to_parquet(saved / "holdout_rows__date_standing.parquet", index=False)
PY
~~~

Use the pit-exit temperature, entry out-lap, N flying laps at the
session's 25th-percentile flying time and known compound. The residual
is predicted hot gauge pressure less TPMS at lap end. Report MAE and
signed bias in bar, pooled and by tire, car, condition and cell.

Fit each fold once. Place the fold's simulated entries using its dry
and wet fed use and its condition-specific out-lap use (#377), at the
precision of the shipped export. Score with `shipped_lap_inputs`,
which reads the exact simulated cell. Saved rows retain `arm = served`
for comparisons with older runs. The coverage report lists the held-out
sessions that have no prediction and their reasons. Those sessions have
no scored rows.

### Strict inputs

Under the owner's #448 ruling (2026-12-15), exclude the held-out
sessions and only those sessions from every fitted input.

- Refit K, τ, κ, shares, compound multipliers and
  typical use. Retain driver inputs, powertrain, air and the surveyed
  circuits.
- The survey is a fixed input by the owner's decision (#789). A fold gives
  the same circuit whichever sessions it holds out. Logged laps are in
  it: the edges at Tsukuba, Sodegaura, Suzuka and Motegi were searched for
  along a line from logged laps, and Suzuka also uses logged elevations.
- Rebuild affected driven lines using remaining build verdicts, lines,
  curvature and out-lap joins. Where no line can be built, there is no
  simulated entry.
- Rebuild sample tables, car limits, braking use and setup from sessions
  left. A day with no remaining session has no observed setup.
- Estimate the gas-loss threshold on training tires. Score with human
  or seeded compounds only. With neither use the car's condition K,
  set `compound_known` false and report known-compound MAE alongside.

`--held-out-leak tracks cars compounds cleaning` restores selected old
inputs to measure leakage. Keep `__leak-<name>` runs separate and quote
the strict run. The legacy
`tire-predict-holdout --inputs calculator` scores the fold's logged
entries and `--inputs oracle` tests the thermal model with measured
driving inputs. These are research diagnostics.

### Reading the residuals

A row is a corner and lap, once per draw. Score late starts from their
first valid reading (`anchor_kind = first_lap`) and report separately.
These can be hotter than the pit exit. In the 2026-12-16 strict run,
the MAE of the served arm was 38.07 mbar on these rows versus 35.45
from pit exit.

Convert pressure from the anchor speed to the sensor's lap-end speed
with `f_speed = (1 + κ v_anchor²)/(1 + κ v_end²)`. Logged end speed
adjusts the observation only. It does not set driving pace.

Report P75, P90 and P95 of pace among the same raw car, track and
condition. Each session has one typed time, so its fastest laps can
outpace the plan. The constants were fitted on logged heat.
Even 5% too little heat improved three of five Gate F
S2 cells. A 1 mbar gap alone cannot establish better heat physics.

Folds cannot undo choices made after seeing these sessions. Only new
sessions independently test the typical heat percentile (75 → 50),
raw-car guard (two training sessions plus a curve, §2.5a) and wet
threshold ([0.98 mm](track_moisture.md), §4.6).

## The noise floor: many draws of the folds

~~~sh
just tire-lapsim check-pressure-holdout --draws 16 6:3
~~~

`--draws COUNT[:PER_BUCKET] ...` runs seeds 0 through COUNT−1 at each
scheme's size (default `--n-per-bucket`). Seed 0 slices sorted sessions.
Others shuffle within buckets. Here 16 draws at two and six at three
reuse identical folds. This took about twenty standing runs.
`--workers` defaults to half the available CPUs.

Read `FH_draws_pressure_holdout_draws__draws__<hash>.md`. Each row has
`draw`, `seed`, `n_per_bucket` and `fold`. Other sections pool draws.
Run options are stored in the report and the saved rows' metadata
(`holdout.options`). The row and report tags include the split, pace
and leaks, plus a hash of changed fold and draw options.

1. Compare configurations within the same scheme on the same draws.
   Count and omit sessions missing from any draw. Report
   row-weighted MAE per draw, mean, SD and range for all, dry and wet.
   Compare wet results to the wet floor, which is much wider.
2. For two configurations use the same rows of the same draws. A
   single-draw difference inside the SD across draws is unresolved.
   For n paired draws report the mean difference and its SD/√n for
   fold uncertainty.
3. Report the mean session's change with SE by session and clustered
   by date (`compare-pressure-holdouts`). Require evidence against
   both fold and session/date uncertainty. The same sessions recur
   across draws. Pairwise differences of session-weighted draw means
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
`just tire-lapsim compare-pressure-holdouts --b __split-KK-F+KK-F-V2` → `FHC_pressure_holdout_compare.md`

`--split` fits the raw cars named as a pooled car of their own (named
after the first) on the same folds; it changes the pooling for that
process only and writes nothing. `compare-pressure-holdouts` then sets
two saved runs against each other by fold, session, lap, tire and draw.
The scorecard reports each run's MAE and bias in mbar on finite paired
rows, overall, by raw car, circuit, condition, tire and combinations of
those. The row-weighted MAE change has a date-clustered SE. The paired
session comparison also gives the mean change in MAE, its SE by session
and date, and the number of sessions nearer the TPMS in the second run.
Added, lost and failed row IDs are listed. A lost or newly failed row,
or a rise in MAE of more than 0.5 mbar in any group, fails the command.
Earlier runs' `served` rows can be compared with the current holdout.
The saved rows are
`workspace/lapsim/cache/pressure_rows/holdout_rows<tag>.parquet` (tags:
none for the plain run, `__split-<cars>`, `__fast<percent>`, and the
others above); any two of the same kind can be compared, a run of
several draws only with another run of draws. New saves include the code
revision and declare the scored target and prediction inputs. The
scorecard rejects any declared input that is itself the target.

The same scorecard compares laps scored at their logged lap times.
`just tire-lapsim check-car-holdout` saves
`workspace/lapsim/cache/lap_rows/holdout_rows.parquet`, including each
fold's speed RMSE and the per-tire heat log ratios in the tire frame
from Gate E. Preserve the baseline as `holdout_rows__before.parquet` in
that directory, then run
`just tire-lapsim compare-pressure-holdouts --lap --a __before --b=`.
The limits for a rise in mean absolute error are 0.4 m/s for lap speed
RMSE (the C3 speed margin) and 0.02 for heat log ratio (the B3 threshold).
Day and circuit folds are reported separately. The lap time is supplied
to this diagnostic, so it is scored on speed and heat.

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
time off by 1%. Compare the fallback of the logged entries, logged and
simulated entries leaving the date out, and the shipped artifact. This
research gate still uses the logged entries made by the fold fit. The
artifact has only simulated entries. Gate F reads its pooled rows,
so that in-sample reference excludes the FJ raw-car tables. Report
TPMS pressure at lap 5
separately, same-day wet comparisons, chronological first visits and
the cost per raw car of pooling.

## Changing something and measuring again

- A change to the pressure model's fit, or to the dataset, refits every
  fold by itself (the cache is of the fit's source and the data's files;
  add a module to `pressure_gate._FIT_SOURCES` when the fit starts to
  depend on it). A change to the lap simulation or to the scoring does
  not refit.
- When changing a track or car model, run the lap simulation's gates
  (`check-driven-line` for tracks, `check-car-fit` and
  `check-car-holdout` for cars), then `just tire-sim-compare`.
  Run `check-track-holdout` before `check-car-holdout` to save the
  tracks built from other cars' laps for the E2 heat comparison (#590).
- After a tire dataset refresh or a change to a car model or track,
  run `just tire-lapsim export-entries` before
  `just tire-build-warmup-table`. The warmup build places the existing
  export in `tire_model.json`. An ordinary data refresh at existing
  layouts uses the committed tracks. When updating the tracks, review
  the B2 output under `data/lapsim/driven_lines/` before exporting.
- Write the numbers that matter into `docs/tire_model.md` §2.12: the
  reports live in `workspace/`, which is not committed.
- Compare on the same folds and common rows. Save the baseline under
  a separate tag before re-running with the same options. For example,
  copy `workspace/lapsim/cache/pressure_rows/holdout_rows.parquet` to
  `holdout_rows__before.parquet` beside it. After scoring the change,
  run `just tire-lapsim compare-pressure-holdouts --a __before --b=`.
  Quote the every-car change per session, SE by session and date, and
  the number of sessions nearer the TPMS in the second run.
- Before calling a change in the MAE real, set it beside the noise floor
  of the same scheme (`--draws`): a change inside the spread over the
  draws is the folds, not the change; and give the standard error by
  session and by date beside it, which the draws do not hold.

## Where the code is

| piece | file |
|---|---|
| the standing holdout, split into fit / prepare / score | `tire_model/validate.py` (`_fit_fold`, `_prepare_fold_laps`, `_score_fold_laps`, `shipped_lap_inputs`) |
| the exact simulated-cell lookup | `tire_model/predict.py` (`cell_row`, `has_prediction`) |
| the shipping rules | `tire_model/lapsim/served.py` |
| an entry, placing it in a fold's model, the recommended cold pressure | `tire_model/lapsim/pressure.py` |
| the folds, every report above | `tire_model/lapsim/pressure_gate.py` |
| a fold's own driven lines | `tire_model/lapsim/fold_tracks.py` |
| the surveyed circuit, and a session's fixes on it | `tire_model/lapsim/circuit.py`, `tyres_frame.py` |
| the cleaning threshold of the sessions left | `tire_model/cleaning.py` (`holding_out`) |
| a pace table as the laps the heat chain reads | `tire_model/lapsim/export.py`, `pace.py` |
| the fed use (the lap an entry stands for) | `tire_model/lapsim/car_gate.py` (`fed_use`) |
| the commands | `tire_model/lapsim/cli.py`, `justfile` |

