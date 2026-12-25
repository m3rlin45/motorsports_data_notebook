# AGENTS.md

**Bar for inclusion:** a line goes in only if leaving it out would cause a wrong action, it can't be found in the code, checks or docs, and it fits in one line. The file stays under 5 KB: to add, cut. No history (results, experiments, dates, build status): that goes in `docs/tire_model.md`, `infra/README.md`, the issue or the PR. What concerns one folder goes in that folder's `AGENTS.md`, which keeps this bar and stays under 3 KB.

Before editing files in `desktop_app_cs/`, `tire_pressure_calculator/` or `workspace_template/`, read that folder's `AGENTS.md`.

## Ports

- The Python kernels in `src/` are ported to C# in `desktop_app_cs/`: a change to what one computes regenerates its parity fixture (`just cs-kernel-fixture MODULE`) and changes the C# kernel, in the same commit. A libxrk or libibt version change in `uv.lock` rebuilds the parser libraries (`just cs-native`).
- `tire_model/predict.py` is the reference for `tire_pressure_calculator/web/js/model.js`: mirror prediction changes in JavaScript, regenerate the fixture (`uv run scripts/regen_tire_predict_fixture.py`, also after a retrain), and run `just tire-web-test`.

## Cloud (cloud/, infra/)

- Target two minutes of active CI time for cloud tests. Use the cheapest test that proves the behavior and start PostgreSQL only when the behavior depends on it.
- `infra/README.md` is the description: read its section before changing that part, and write what a change does there. Read #433 before designing anything.
- Nobody deploys by hand, and nothing in the database is changed by hand.
- The repository is public: no key, token, password, account id or person's address in it, and no part of a build's log in an Actions log or an issue.
- When the statement, catalog or reference check fails, satisfy it; do not add an exception.
- A new customer route ships with its command, or its mark says why it has none (`cloud/Tests/CustomerRoutesTests.cs`). A new browser-only route needs a ruling in #433.

## Tire dataset and model (tire_etl, tire_model)

- Read sample files only through `Telemetry`. Only `telemetry` and `tire_etl` open them directly.

- Read `data/tire_dataset/README.md` before changing the dataset or the extractor, and the section of `docs/tire_model.md` (§2.12 for the lap simulation) before changing that part of the model.
- A fix goes in the latest stage that can hold it: training-time cleaning, then the query-time loaders; the extractor last, since a change there is a version bump and a full re-extract (20+ min).
- Do not tune a term, add a measure or move a pairing to make a gate pass. Turning on a default, porting the solver or deleting the logged entries is the owner's call.
- A change to a track, a car model, the heat chain or the pressure fit is judged and landed by the recipe in `docs/calculator_evaluation.md`.
- Read `data/lapsim/survey/README.md` before changing the circuit surveys (Fuji's `survey.py`, Okayama's `survey_okayama.py`), their readers (`track_outline.py`, `track3d.py`) or `data/track_outlines/`.

## Conventions

- Add a test only if it catches a meaningful regression in our code that existing tests would miss. Skip checks of upstream behavior alone.
- Shell commands use absolute paths, or `cd` and the command in one invocation.
- Prefer PyArrow tables and `pyarrow.compute` over pandas.
- A new key in `DEFAULT_CHANNEL_NAMES` (`profiles.py`) is also added to every profile in `src/motorsports_data_notebook/data/builtin_profiles.yaml`.
- Resolve a vehicle profile with `profiles.get_profile_for_log(log)`, never by logger ID alone: three cars share one logger.

## PR Screenshots

A PR that adds a major user-visible feature shows a screenshot. Images live on the orphan branch `pr-screenshots` (never merge, delete or force-push it), not in the diff.

1. Capture at the feature's commit, not the stack tip; keep the image outside the repo.
2. Publish: `uv run python scripts/pr_screenshots.py --prefix desktop_app_cs "Caption=/path/file.png"` (each argument `FILE` or `CAPTION=FILE`; one prefix per app or area). It commits to `pr-screenshots` through the GitHub API, leaves the working copy alone, and prints a Markdown image line per file, pinned to that commit.
3. Paste the lines into the commit message under a `Screenshot:` line, above the trailers: `sl pr submit` rebuilds the PR body from the commit message.
4. On a linked GitHub stack the body update is rejected: `gh pr edit <num> -R OWNER/REPO --body-file <file>`.
