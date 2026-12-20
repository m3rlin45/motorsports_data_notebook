# Evaluating the tire pressure calculator

How the tire pressure calculator's accuracy is measured, how the
simulation-based calculator (issues #202–#208: a track model, a car
model, a driver model, a heat model and the tire pressure model, stacked)
is set beside the current one, and how to run every comparison again.
The numbers of the first runs (2026-11-24/25) and the reasoning behind
each choice are in `docs/tire_model.md` §2.12 ("Gate F" onward); this
page is the method and the commands.

The shipped calculator uses simulated entries in `tire_model.json`.
The holdout's `served` arm applies the shipping rules and the
`calculator` arm is the logged baseline. The comparisons write their
reports and caches under `workspace/lapsim/`.

## One command

```bash
just tire-sim-compare
```

runs every comparison below in order and leaves a report for each in
`workspace/lapsim/reports/`. The first run fits about fifty folds of the
pressure model (roughly an hour on eight cores); the fits are kept in
`workspace/lapsim/cache/pressure_folds/`, keyed by the sessions left out,
the dataset's files and the bytes of the fit's source, so later runs take
minutes unless the fit or the data changed. Each command also runs alone
(`just tire-lapsim <command>`).

The lap simulation's own inputs (the lap index, the cars' sample tables,
the tracks from other cars' laps) are built on first use and kept in
`workspace/lapsim/cache/` and `workspace/lapsim/tracks/folds/`; the
tracks themselves are committed (`data/lapsim/tracks/`), and so are the
export of the simulated laps and the car models it is made from
(`data/lapsim/exports/`, `data/lapsim/cars/`, both written by
`lapsim export-entries`).

## The measure the calculator is judged by: MAE over folds of held-out sessions

`just tire-lapsim check-pressure-holdout` → `FH_pressure_holdout.md`

Its folds are those of the calculator's standing holdout (`just
tire-predict-holdout --n-folds 20`), and its `calculator` arm is the same
calculator, but fitted on the fold's strict inputs (below): its rows are
`tire-predict-holdout`'s only with every leak put back
(`--held-out-leak tracks cars compounds cleaning`), and otherwise differ,
as the report says. Sessions are bucketed by (track, car, condition), two per
bucket are held out per fold (dry buckets of ten sessions or more, rain
buckets of three), the pressure model is refitted without them, and each
held-out lap is predicted from *calculator inputs* only: the pit-exit
temperature, the cell's out-lap, N laps of the session's 25th-percentile
lap time (what a driver would type) and the compound. The figure is the
hot-pressure residual at the end of each lap, prediction less the TPMS
reading: MAE and signed bias in bar, per tyre, pooled, per car, per
condition (dry and wet; dry, damp and wet before 2026-12-12) and per cell.
The buckets are keyed on the condition label, so a change to the label or
to the weather it is computed on (docs/track_moisture.md,
docs/weather_sources.md) moves sessions between buckets and so between
folds: a before/after comparison of a label change is on different folds
unless the folds are held fixed, and says which it is.

Each fold is fitted once and scored by five calculators on the same rows:

| arm | what answers for the session's cell |
|---|---|
| `calculator` | the fold's own entry: the current calculator, fitted on the fold's strict inputs (so not row for row `tire-predict-holdout`, which keeps the leaks below) |
| `table` | the simulation, as a precomputed pace table read at the typed lap time |
| `direct` | the simulation, the lap of the typed lap time driven for the asking, in the session's air |
| `direct_setup` | the same with the day's logged shift point and gears |
| `served` | the fold's simulated entries placed using the rules that ship |

**The holdout is strict** (the owner's ruling of 2026-12-15, #448). A
fold's held-out sessions, and only those, are out of everything the
prediction for them rests on but what the driver types:

- the pressure model's fit (K, τ, κ, the force shares, the compound
  multipliers), the frame factor and the fed use;
- the tracks: every layout where the fold holds sessions out has a track
  of the fold's own, built as gate B2 builds one from the sessions left
  (the lap index's build verdicts without the held-out sessions; line,
  curvature, grade, the pit exit from the out-laps left, the bank read
  from the elevation tiles in `workspace/lapsim/gsi/`, which a strict run
  needs). Every session of the layout is laid on it, for the fit's heat
  and for the simulated arms; where the sessions left cannot support a
  track the layout has no simulated entry;
- the car: its lap verdicts, sample tables, limit, braking use, typical
  use, and the day's shift point and gears, all from the sessions left;
- the cleaning: the threshold that masks a tyre losing gas is read over
  the tyres of the sessions left;
- the compound: a held-out session's is its human label or condition
  seed; without either it is scored with the car's own K of the
  condition (`compound_known` false). The report gives the MAE over the
  rows whose compound is known beside the whole.

What the driver types stays in: the pit-exit reading, the lap time, the
day's powertrain and the session's air. Do not hold out more (a whole
car, a whole track) in this evaluation, and do not leave a held-out
session in any of these. Beside them, of the held-out session's own log:

- **Where a stint starts.** A stint is predicted from its pit-exit
  reading; a stint without one (the logger started late or the reading is
  missing) starts from its first finite reading, which is later and
  hotter than a driver's cold reading (`anchor_kind` `first_lap`). The
  rows are scored as every other (a row is one corner of one lap with a
  residual, counted once per draw). On a strict run with `--draws 16 6:3
  --arms calculator served` on the committed dataset (2026-12-16, the
  commit that made the holdout strict): 753 of the 5,920 calculator rows
  of a draw, in 19 of the 131 sessions. On its 16 draws at 2 per bucket
  the served arm's MAE is 38.07 mbar on these rows
  against 35.45 from the pit exit (35.79 over all); the report gives the
  MAE by kind of start for every arm ("How strict the holdout is").
- **The speed the sensor reads at.** A TPMS reading on the move is above
  the standstill pressure of the same gas by a factor
  `1 + kappa·v²` (`validate.py`, `f_speed`): every arm's predicted
  pressure is converted from the speed of the stint's start reading to
  the held-out lap's end speed, from the log. It converts a standstill
  pressure into what the sensor shows at that speed; it is not a driving
  input of the model. Its size: on fold 0, with the lap-end speed
  replaced by a typical one, the served MAE moves 34.90 → 34.94 mbar and
  the calculator's 35.68 → 35.75.

What no fold can take out: **constants chosen by looking at holdout
results.** Each was set on the sessions the holdout scores, so only
sessions logged after the choice test it:

- the typical ⟨g²⟩ percentile, 75 → 50, for the +0.015 bar the 75th
  over-predicted held-out hot pressure by (`warmup_table.G2_TYP_PERCENTILE`);
- the raw-car guard (a raw car's own entry only on two training sessions
  and a pace curve), checked on the standing folds
  (`warmup_table.RAW_CAR_MIN_SESSIONS`, `RAW_CAR_NEEDS_CURVE`; docs
  `tire_model.md` §2.5a);
- the wet threshold, 0.98 mm of film (`wetness.WET_FILM_MM`), chosen
  against the notes of the same sessions: `docs/track_moisture.md` §4.6
  says what it rests on.

`--held-out-leak tracks cars compounds cleaning` puts a leak back, one by
one, with the rows in files of their own (`__leak-<name>`). It is for
measuring what a leak was worth and for nothing else: a result is quoted
from the run without it. The sensor heat frame (`--heat-frame sensor`)
reads frame factors off laps laid on the committed tracks, so it runs only
with `tracks` leaked.

**Cost.** Of a fold's work (a fit and its scoring in one process) the
fit is about two fifths, the simulated car and the drives of the
held-out laps about a fifth each, the fold's own tracks under a tenth,
and the other steps the rest.
`--draws 16 6:3 --arms calculator served` (311 distinct fits of 322
folds) is about twenty times a standing run of 16 folds. The workers
share the run's CPUs (`--workers`, by default half of the CPUs the
process may use).

The report also has the same rows **at levels of pace** (P75, P90, P95:
the laps above that percentile of pace among the held-out laps of the
same raw car, track and condition) and **the shootout** between the pace
table and the direct lap (how far apart their predictions are, and their
MAE session by session).

How to read it:

- Lead with the pooled and per-car MAE; the per-session difference with
  its standard error says whether a gap is more than noise.
- Every arm predicts every lap of a session from one typed lap time, so a
  "fast lap" in the pace levels is one driven harder than its plan.
- This MAE responds weakly to the heat source: a heat 5 % too low scores
  *better* in three of five cells (gate F, S2), and the constants under
  every arm were fitted on logged heat. A difference of about 1 mbar
  between two heat sources is not by itself evidence for either.

## The noise floor: many draws of the folds

`just tire-lapsim check-pressure-holdout --draws 16 6:3` →
`FH_draws_pressure_holdout_draws__draws__<hash>.md`

The standing folds are one draw: each bucket's sessions sorted by time
and sliced in order. `--draws COUNT[:PER_BUCKET] ...` scores the holdout
on several draws in one run: seeds 0 to COUNT−1 at `--n-per-bucket`
sessions per bucket (or at PER_BUCKET), seed 0 being the standing order
and every other seed shuffling each bucket before it is sliced, so the
draws of one scheme hold out the same sessions in other company. A fold
that several draws hold out is fitted once. The rows carry `draw`,
`seed` and `n_per_bucket` beside `fold`.

Every run but the plain standing one saves its rows and its report under
a tag of its options (`holdout_rows<tag>.parquet`, the report's file name
ends in it): the cars of `--split`, `--fastest`, the sensor's frame and
the served rules readably, and where the folds, the sessions per bucket,
the least bucket, the draws, the arms or the served steps differ from the
plain run's, the first eight hex digits of a hash of them. Two runs that
differ in any option do not write over each other. The options are in
the files' metadata (`holdout.options`) and in the report, which names
its files.

The report's noise floor is per arm and scheme, on the sessions the arm
scores in every draw of the scheme (a session scored in some draws only
is left out and counted):
- the MAE of each draw, over every row and over the dry and the wet
  sessions' rows, and their mean, standard deviation, minimum and maximum
  over the draws;
- each simulated arm's MAE less the calculator's on the same rows, draw
  by draw, on the sessions both score in every draw;
- the same difference by session, each session's averaged over the draws
  first, with its standard error by session and by date (the sessions of
  one day taken together);
- the difference between two draws' session-weighted MAE (a session's
  MAE averaged over the sessions; the floors weigh every row alike),
  every pair of draws of a scheme, and its standard deviation. The pairs
  share their draws (16 draws make 120 pairs), so they are not
  independent: this is the floor seen another way, not a second check.

How to read a difference against it:

- Two configurations are compared on the same draws, scheme by scheme.
  Set one draw of a configuration against one draw of another, and a
  difference smaller than the standard deviation over the draws is what
  the choice of folds alone does, and is not a result.
- On the same n draws, take the difference draw by draw: its mean, with
  sd / √n of those differences for the choice of folds. An arm against
  the calculator is read this way (the paired rows, per draw): the
  per-draw difference has a much smaller spread than either MAE, so a
  steady difference of a fraction of a mbar can be told from the folds
  where the MAEs' own spread is larger.
- That covers the folds only. Every draw scores the same sessions, so
  how a difference varies from session to session and from day to day is
  not in it: that is a separate uncertainty, and usually the larger. Give
  the standard error by session and by date (the report's paired table
  by session) beside the draws' figure, and call a difference real only
  against both.
- The wet sessions are few: their floor is several times the dry one,
  and at three sessions per bucket it is larger still. A wet figure is
  read against the wet floor, never the pooled one.
- The other sections of a run with draws pool the draws: a session is in
  them once per draw.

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

`just tire-lapsim check-pressure` → `F_pressure.md`

The question the lap simulation was built for. A fold is a pooled car at
a track with **every** one of its sessions left out, so the pressure
constants, the car model and (at Tsukuba and Fuji) the track have not
seen the cell. The figure is not against the TPMS: it is the cold
pressure the calculator would recommend for the end of flying lap 5,
against the one the day's own logged heat gives, in mbar, with **another
logged day beside it** as the yardstick. A cell (a raw car at a track on
one tyre) passes when an arm is no further from the day than another day
is. Two forms: `heat`, every side at the day's lap time; `chain`, each
side at the lap time and with the out-lap its own entry supplies.

The report carries, by the same measure:

- the simulation, with its planted controls (a heat 5 % off, another
  car's parameters, 0.85 of the power, a lap time 1 % off);
- the calculator today: its fallback at a cell without logged laps, its
  own entry at a cell it has logged (the day's date left out), and as
  shipped;
- the simulated entry in place of the logged one on the cells the
  calculator has logged (leave-date-out);
- pressure against the TPMS at flying lap 5, reported beside;
- the wet cells (against a run of the same wet day; wet and damp before
  2026-12-12), the
  chronological first visit, and the pooled entry's cost per raw car.

Two arms are always compared on the stints both have.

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
