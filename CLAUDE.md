# CLAUDE.md

This file is a how-to: what the project is, how to work in it, and the rules that hold. It carries no history. Run results, gate scores, experiments that were tried, the dates of decisions and what is or is not built yet go in `docs/tire_model.md` (§2.12 for the lap simulation), `infra/README.md`, the issue or the pull request; a rule is written here in the present tense, with one clause of why.

## Project Overview

**motorsports-data-notebook** is a Python toolkit for analyzing AIM motorsports telemetry data (XRK/XRZ files). It provides interactive Jupyter notebooks that run entirely in the browser via JupyterLite/Pyodide (Python compiled to WebAssembly). No server-side computation — all analysis happens locally.

Live site: https://analysis-preview.inferno.racing/

## Tech Stack

- **Python 3.12+** with **uv** for dependency management
- **just** as task runner
- **PyArrow** for efficient columnar data filtering (prefer over pandas where possible)
- **Plotly** for interactive visualizations (primary charting library)
- **libxrk** for parsing AIM telemetry files (XRK/XRZ)
- **JupyterLite + Pyodide** for browser-based deployment

## Repository Structure

```
src/motorsports_data_notebook/   # Main package
  channels.py      # Lap selection (get_best_lap, get_top_laps, get_best_lap_channels)
  corners.py       # Corner detection from GPS via curvature analysis
  zones.py         # Braking/acceleration zone detection, track segments
  visualization.py # Plotly-based interactive visualizations (largest module)
  driver_analysis.py # Driver performance metrics (throttle acceptance)
  widgets.py       # Jupyter file upload widget, session loading
tests/             # Unit tests (pytest), one file per module
workspace_template/ # Example notebooks + sample .xrz data file
scripts/           # Build utilities (lite wheel builder, notebook executor)
tire_pressure_calculator/ # C# Avalonia cold tire pressure calculator (.NET 11)
```

## Common Commands

```bash
# Install dependencies
uv sync --extra app                        # app environment (jupyterlab, etc.)
uv sync --extra app --group dev            # + dev tools (black, mypy, pytest)
uv sync --extra app --extra jupyterlite    # + JupyterLite build tools

# Run all checks (lint + typecheck + tests)
just check

# Individual checks
just lint                  # black --check src/
just typecheck             # mypy src/
just test                  # pytest with coverage
just lint-notebooks        # black --check on notebooks
just typecheck-notebooks   # mypy on notebooks

# Format code
just format               # black src/
just format-notebooks      # black on notebooks

# Run locally
just run-clean             # Reset workspace + start JupyterLab

# Build JupyterLite site
just build-lite-full       # Rebuild project wheel + build site
just build-and-serve-lite  # build-lite-full + serve locally
```

Note: libxrk/libibt wasm wheels come from PyPI (resolved by micropip in the
browser) — there is no local cross-compilation step.

## Bash Command Conventions

When running shell commands:
- **Always use absolute paths** or combine `cd` with the command in the same invocation
- Bad: `./build_wine.sh` (assumes correct working directory)
- Good: `cd /home/m3rlin45/code/motorsports_data_notebook/desktop_app && ./build_wine.sh`
- Good: `/home/m3rlin45/code/motorsports_data_notebook/desktop_app/build_wine.sh`

## Desktop App (Inferno Analyzer)

The `desktop_app/` directory contains a standalone CustomTkinter GUI application that combines suspension velocity histogram analysis and driver consistency analysis (throttle acceptance & braking points) into a single tabbed interface.

```
desktop_app/
  src/inferno_analyzer/
    app.py                      # InfernoAnalyzerApp (shared sessions + CTkTabview)
    tabs/
      base_tab.py               # BaseAnalysisTab (debounce, threading, stats window)
      suspension_tab.py          # SuspensionTab
      driver_tab.py              # DriverTab
    suspension/                  # Suspension velocity histogram analysis
      analysis/multi_lap.py
      widgets/{chart_view,config_panel,stats_panel}.py
      visualization/comparison.py
    driver/                      # Driver consistency analysis
      analysis/driver_consistency.py
      widgets/{chart_view,config_panel,corner_selector,stats_panel}.py
      visualization/{corner_detail,corner_summary,track_map}.py
```

### Running locally

```bash
cd /home/m3rlin45/code/motorsports_data_notebook/desktop_app && uv sync && python -m inferno_analyzer
```

### Building Windows exe (via Wine)

```bash
cd /home/m3rlin45/code/motorsports_data_notebook/desktop_app && ./build_wine.sh
```

Run on Windows from WSL:
```bash
powershell.exe -Command "Start-Process '$(wslpath -w /home/m3rlin45/code/motorsports_data_notebook/desktop_app/dist/InfernoAnalyzer.exe)'"
```

### Copying exe to Windows Desktop

Use PowerShell's `GetFolderPath` macro to resolve the desktop (handles OneDrive redirection):
```bash
DESKTOP=$(powershell.exe -Command '[Environment]::GetFolderPath("Desktop")' 2>/dev/null | tr -d '\r') && cp /path/to/App.exe "$(wslpath "$DESKTOP")/"
```

### Building Linux Native Binary

Requires `python3-tk` system package:
```bash
sudo apt install python3-tk  # Ubuntu/Debian
```

Build:
```bash
cd /home/m3rlin45/code/motorsports_data_notebook/desktop_app && uv sync --extra build && uv run pyinstaller --clean --noconfirm inferno_analyzer.spec
```

Run (displays via WSLg on WSL2):
```bash
/home/m3rlin45/code/motorsports_data_notebook/desktop_app/dist/InfernoAnalyzer
```

## C# Desktop Analyzer (desktop_app_cs/)

The `desktop_app_cs/` directory is the .NET 11 / Avalonia 12 rebuild of the desktop analyzer (plan and status in `desktop_app_cs/PLAN.md` — read it first). It reads XRK/XRZ/IBT files through C-ABI builds of the Rust parsers (`libxrk-ffi`, `libibt-ffi`, Arrow C Data Interface) and ports the Python kernels with per-module parity fixtures.

```
desktop_app_cs/
  Core/              # InfernoAnalyzer.Core — Io (FFI readers, LogFile), Profiles, Tracks, Analysis kernels; no UI deps
  Charting/          # ChartSpec records, ChartTheme + ChartColors tokens, IChartSurface, CursorLinkGroup; no chart-lib deps
  Charting.ScottPlot/ # the ScottPlot 5 backend: ScottPlotSurface<TSpec> bases, PlotStyle/MapStyle, one surface per spec kind
  App/               # Avalonia MVVM app: ViewModels (one per tab), Views, Controls (ChartHost, custom-drawn split table + track editor), Styles/AppStyles.axaml, Settings
  Tests/             # xunit v3 (AOT flavour) + Avalonia.Headless; Fixtures/*.json dumped by tools/extract_*_fixture.py
  tools/             # fixture extractors (uv run), build_native.py (builds the parser FFI libs at the libxrk/libibt versions `uv.lock` pins), make_icon.py
  native/runtimes/   # built FFI libraries (git-ignored), copied into Core's output
  native/static/     # the same as static libraries (host builds only), linked into a NativeAOT publish
```

```bash
just cs-native                 # build libxrk-ffi/libibt-ffi for the host (needs cargo); add --rids win-x64 for the cross-build
just cs-build / cs-test / cs-format
just cs-run FILE               # run the app, optionally opening a session file
just cs-kernel-fixture MODULE  # regenerate a parity fixture from the Python library
just cs-test-aot               # the tests as a NativeAOT executable (the shipping mode; CI runs this on Windows and Linux)
just cs-publish-linux          # NativeAOT binary;  just cs-publish-win = trimmed single-file exe for a quick look
```

The app ships as one NativeAOT executable: the parsers are linked in statically (`Directory.Build.targets`), and with `-p:InfernoSelfExtract=true` the graphics libraries that exist as shared libraries only (SkiaSharp, HarfBuzzSharp, ANGLE on Windows) are embedded and unpacked at start-up to a per-user cache folder (`App/NativeBundle.cs`; `%LOCALAPPDATA%\InfernoAnalyzer\native\<hash>`). The Windows one can only be built on Windows, so CI builds it (`build-analyzer-cs.yml`: AOT-compiled tests, publish, `tools/check_publish.py`, a start-up check). On a published GitHub release the same workflow attaches the two executables as `InfernoAnalyzer-CS.exe` and `InfernoAnalyzer-CS-Linux` (the release's `InfernoAnalyzer.exe` and `InfernoAnalyzer-Linux` are the Python desktop app's, from `build-desktop.yml`). The test project is itself NativeAOT-publishable, which rules out reflection-based test extensions: UI tests are plain `[Fact]`s whose body runs through `Ui.Run(...)` (the headless Avalonia app's UI thread, a fresh application per test), not `[AvaloniaFact]`. Tests that drive view models go through `Ui.Run` too, so their continuations run on one thread as in the app. Save captured frames with `RenderSmokeTests.SaveRender`.

Threads: on Windows Avalonia composes frames on its own thread, and ScottPlot's stock control (`AvaPlot`) runs ScottPlot's whole render there. Charts use `Charting.ScottPlot/UiThreadPlot` instead, never `AvaPlot` directly: ScottPlot renders on the UI thread into a recorded picture and the compositor only replays it, so plots are touched by one thread and ScottPlot's render events (`RenderManager.AxisLimitsChanged` and the like) arrive on the UI thread. A handler of such an event still runs inside a draw, so it posts its work (`ScottPlotStripChart.QueueLimitsChanged`) rather than changing plots or invalidating controls there. The headless tests draw everything on the UI thread and cannot see a threading mistake by themselves; `StripChartInteractionTests` covers it by counting ScottPlot renders across a composed frame and by rendering a plot from another thread.

No swallowed exceptions: Avalonia reports failures inside it (an exception while a frame is drawn, for one) only to its logger and carries on. `App/AvaloniaLog.cs` is that logger's sink: an error that carries an exception is thrown again from where Avalonia caught it (`AvaloniaCaughtException`), which on the UI thread reaches the dispatcher's handler and anywhere else ends the process with the exception in `analyzer_crash.log` and a message box; other errors and warnings are written to the log. The one exception is rendering-backend selection (the `OpenGL`, `Vulkan` and `*Platform` log areas): Avalonia tries GLX/EGL/ANGLE/swap-chain kinds in turn and catches the unavailable ones, so those go to `analyzer_platform.log` (rewritten at each start) and are not thrown, or the app could not start on a machine without a usable GPU (WSLg, for one). `Ui.Run` fails a test on any error logged while it runs. Do not add catch-and-continue code of our own; `CrashLog` is the one place that decides what an unhandled exception does. `App/HangWatch.cs` logs the UI thread's native stack when it stops responding (Windows; decode with the `InfernoAnalyzer-Windows-symbols` CI artifact and `llvm-symbolizer --relative-address`).

Conventions:

- **Kernels** match numpy operation order before tolerances are loosened (pairwise sums, `x * (π/180)`, numpy `_lerp`, float32 round-trips). Multi-lap kernels take an optional `CancellationToken` checked between laps.
- **Charting** code never leaks ScottPlot types above `Charting.ScottPlot`. Specs name colours by `ChartColors` token, never a hex literal, so they draw in light, dark and high-contrast themes; a backend derives from `ScottPlotSurface<TSpec>` (or `ScottPlotGridSurface<TSpec>`) and styles plots through `PlotStyle` / `MapStyle` only. Re-run the dataviz palette validator after touching the lap hues in `ChartColors`.
- **Tabs** derive from `AnalysisTabViewModel<TParameters, TResult>`: `GetParameters` snapshots everything (labels included) on the UI thread or returns `Hint("why not")`, `Analyze` computes from the snapshot alone on a worker, `Display` shows it; `ClearDisplay` drops the specs so the chart area shows the reason instead of a stale chart. Numbers typed by the user are `NumericFieldViewModel`s: an invalid one is a `Hint`, never a silent default. Read laps with `session.SelectedIn(Scope)`. The track regions ticked in the sidebar (`RegionsViewModel`, one choice for every tab, hosted by `RegionPanelView` under the lap lists) reach a tab through its base class: it overrides `RegionUse` (`Filter`: the tab shows only what lies inside the ticked regions — the statistical tabs cut the laps, the Driver tab lists their corners; `Focus`: Time/Distance keeps whole laps, shades the regions and brings them into view; `None`: the selector is dimmed on that tab), puts `RegionSnapshot()` in its parameters and `selection.Windows(log, laps, slot)` into the kernel's `windowsByLap`, sets `RegionLabel` in `Display` (cleared in `ClearDisplay`) and shows `RegionTagView` beside its title; the chart's `ChartHost.Caption` is bound to `ImageCaption` so a copied image says what it covers. A kernel cuts to the windows after any smoothing or differentiation over the whole lap. Corners are detected once for the region list and the Driver tab (`DriverConsistencyCache`).
- **Views** use the classes and tokens in `App/Styles/AppStyles.axaml` (no inline font sizes, paddings or colours) and host charts in `ChartHost`. A new tab adds a case to `TabViewLocator` (and `ConfigViewLocator`, `ChartSurfaces.CreateFor`) and lays its toolbar out in the common order: title, parameters, view switch, Channels…, Statistics.
- `builtin_profiles.yaml` is embedded from `src/` so profile changes need no C# edits.
- PR screenshots of a view are the headless render tests' PNGs (`Tests/bin/Debug/net11.0/renders/`), taken at the commit that adds the view and published as described under PR Screenshots.

## Cloud (cloud/, infra/)

The cloud data system (the first deploy is #449 and identity is #434; the programme and its rulings are #433: read them before designing anything). `cloud/` is the services' own project: ASP.NET Core (.NET 11) services in one image, each a program in a folder of its own (`Server/`, the web server; `SignIn/`, the sign-in service; `Service/`, what both share: `GET /health` and `GET /version`, the route checks, strict JSON, the compiled table of addresses; `Data/`, how any program of the image reaches the main database; `Schema/`, the run's two steps on the database, `guard` and `migrate`; `Check/`, the reference check, which the image's build runs and the image does not hold), their tests, their `Dockerfile`, and the pages Firebase Hosting serves in front of each (`web/`, `signin_web/`; `firebase.json` passes every other path of a site to its service). `infra/` is OpenTofu for everything inside a project (`modules/platform`, `envs/staging`, `envs/production`) and `infra/bootstrap/`, what is made or set by hand under the owner's Google login.

**`infra/README.md` is the description**: the whole path of a release, the by-hand steps, every table and who may do what, each route and transaction, and what was measured. Read its section before changing that part, and write what a change does there, not here. What follows is what to run and the rules a change must keep.

```bash
just cloud-build / cloud-test / cloud-format   # cloud-test starts a throwaway PostgreSQL 18 (cloud/Tests/postgres.sh)
just cloud-check-references  # the reference check on the programs as published (the image's build runs the same)
just cloud-pages-test     # the sign-in host's scripts under node --test (cloud/Tests/pages; build-cloud.yml runs it)
just cloud-run            # the web server at a desk on http://localhost:8080, serving cloud/web (cloud-run-signin: the sign-in service on 8081, which starts the throwaway database; start it first)
just cloud-infra-check    # tofu fmt + validate + test for both environments, shellcheck (needs tofu and shellcheck)
```

Two environments, each a Google Cloud project in Tokyo: staging (`inferno-racing-staging`) follows master, production (`inferno-racing-prod`) follows releases. Nobody deploys by hand.

### Deploys and infrastructure

- **GitHub Actions starts a run and reads its result; the work and its log are in Cloud Build.** `cloud-deploy-staging.yml` waits for every other workflow of the pushed commit to pass (`cloud/deploy/github/gate.sh`), then asks; `cloud-deploy-production.yml` asks when a release is published. Asking is a message on the project's `deploy-requests` topic that names a commit (`run.sh`). GitHub's identity (a workload identity federation, accepted only from that workflow file on master or on a version tag, no key) can publish it and read a build's state, nothing else. Do not give it a right to create builds or to run a trigger: either is the right to run a build of its own as the pipeline.
- **The frame vouches, the commit's own pipeline does the work.** `infra/bootstrap/frame.yaml` is made by hand and is the one part of a run that is not the commit's: it checks the commit is on master (production: the commit of a `v*` tag) and submits `cloud/deploy/<environment>.yaml` from that commit. A commit's pipeline runs as the project's owner and cannot vouch for itself, so the check never moves out of the frame. The frame holds every field of a request to one fixed form before using it; a field added to the message is checked there and in `infra/bootstrap/frame_test.sh`. Changing the frame or renaming a deploy workflow means running `bootstrap.sh` again.
- **A step is a script in `cloud/deploy/steps/`** (`lib.sh` is POSIX sh: the OpenTofu image has no bash); the order is `cloud/deploy/<environment>.yaml`'s, described in `infra/README.md` "How a release runs". What the order holds: a commit older than the one serving ends the run, changing nothing; the database's steps (`guard`, then `migrate`, each a Cloud Run job of the run's image under its own login, `run_job`) come before the services, and with no database each passes having done nothing; every service is deployed with no traffic and checked (`/version`, its name at `/health`, and where there is a database that it signed in) before any gets traffic, and one failing leaves the traffic of all; a second plan must change nothing; staging tags the image `staging-<commit>` last, so a commit whose run failed anywhere cannot be released; production builds nothing and runs the image staging ran. The step's id is what the failure issue reports.
- **The commit is compiled into the server** (`-p:InfernoCommit`, `BuildInfo.Commit`), not read from the environment: production runs staging's image and must answer the release's commit.
- **A revision is told its environment, and takes its addresses from a compiled table** (`Service/Deployment.cs`): `INFERNO_ENVIRONMENT` (`staging` or `production`) is in the module's `settings` output behind the switch; the web app's origin, the sign-in host's origin and the relying-party ID are read from the table by that name, never from a request (behind Hosting a service's `Host` is its own `run.app` address) and never compiled in under another key. Absent, nothing #434 adds may exist in the service; a name the table does not hold stops the service at start.
- **One image, several services, and production held back from #434 by one switch** (#434 B10). A container of the image is the service its command names (`command_of` in `lib.sh`). `identity` in `infra/envs/<environment>/main.tf` (on in staging, off in production until the owner's word) decides whether an environment has what #434 adds (`modules/platform/sign_in.tf`): off, it is absent from the plan, with one exception: `mail_key`, on in production, keeps the mail key's slot there ahead of the switch. A step learns what the environment has from the module's outputs (`services`, `sites`, `database`; `read_list`), never from the environment's name; `infra/envs/*/tests/switch.tftest.hcl` hold both sides. The switch holds infrastructure and steps, not the image: production runs staging's image at every release, so **every service must start and answer with nothing #434 adds** (no database: `DATABASE_INSTANCE`, `DATABASE_NAME`, `DATABASE_USER` and `MAIL_KEY_SECRET` exist only where the environment has what they name). A new service or site: its resource behind the switch and in the output, its command and its folder in the `Dockerfile`, its entry in `firebase.json` named by the service. **What is owed before production's switch is turned on is marked "Owed" in `infra/README.md`** (the sweep of used and expired ceremonies and a limit on `begin` among them).
- **OpenTofu declares everything in a project except what the bootstrap made** (the project, the state bucket, the pipeline's identity, GitHub's link, the topic, the trigger) and never adopts those. Access rules are single members of single roles, never a whole policy. It ignores a service's image, command, traffic, environment and volumes, which the deploy steps set: a deploy names its revision and Cloud Run refuses (409) a change to the service under that name with other settings, so **an apply cannot change what a deployed service's revisions carry**. What a revision is told goes through the module's `settings` output and the `deploy` step (`settings_of` in `lib.sh`); a job takes its settings from OpenTofu.
- **A build's log never reaches GitHub**, in an Actions log or an issue: the repository is public and a plan names every account and bucket. A failed run opens one issue per environment (`report.sh`) with the commit, the step and a link to the run.
- **No secret anywhere but one**: no key, token or password in the repository, the state or a script; no service-account key is ever created; the Organization's and the billing account's ids are arguments, never committed. State and variable files are git-ignored. The one stored secret is the mail vendor's send-only key, in Secret Manager, put there by hand and never declared with a value (the rule on mail below); a second one needs the owner's ruling.
- **Spend limits** (#449 A5): a Cloud Run spend cap per project, set under the owner's login and checked against `infra/spend_caps.json` (`bootstrap/spend_cap.sh`); the Hosting off switch (`modules/platform/off_switch.tf`) disables every site of a project together, so a flood on the sign-in host takes the main site down too. It acts about a quarter of an hour after the traffic and once per alert. A disabled site is turned back on by `bootstrap/hosting_on.sh` only: the pipeline's `hosting` step fails while any is off.
- The service is public by `invoker_iam_disabled`, not by a grant to `allUsers`, so that it does not depend on the Organization's policy on public members.

### The database

- **One Cloud SQL for PostgreSQL 18 instance, `main`, with the one database `inferno`** (`modules/platform/database.tf`, behind the switch), reached only through Cloud Run's Cloud SQL socket: its public address accepts no direct connection. **No password exists anywhere**: a program signs in as its own service account, with the account's token as the password (`Data/MetadataToken.cs`: asked of the metadata server at each new connection, never on a timer). The logins: `dbsetup` (the `guard` job), `migrator` (the `migrate` job), the web server's and the sign-in service's; a new login is its account in `database.tf`'s list, its name given to both jobs, and its place in `Logins` and the roles script. Every pool's size is given and every login has a connection limit (`ConnectionBudget`). **Staging's instance is the smallest size and stays so, and connections are overcommitted**: the limits' sum is not held to what the instance has, no pool is made smaller to fit a later login, and a shortage is put right when use shows one. Where a service has a database its `/health` signs in and says `"database":"ok"`, or answers 503.
- **A change to the database is a numbered file or a rule of a script, never a hand.** A migration is `Schema/migrations/0001_what_it_adds.sql`: tables and nothing else, every name with its schema (a file runs with no search path), its comments saying what the tables hold and never what a service does (they are hashed with it), and never edited once released (the runner refuses a changed file; on a pull request `cloud/deploy/github/no_edit.sh` refuses it before the merge). **Staging's database holds real accounts and is never reset**: a correction to a table is a new numbered file. Every grant, policy, function and trigger is in the policy script (`Schema/Policies.cs`, `Schema/Functions.cs`), as the role that owns each thing (`Rule.As`); **a migration file never writes one**. Roles, who may take each, the schemas and the logins' limits are the roles script (`Schema/Roles.cs`). `guard` (`Schema/Guard.cs`) holds the database to the roles script; `migrate` (`Schema/Migrator.cs`) is one transaction, all of a release or none: the policy script, the pending files, the policy script again, the catalog test. A difference under a script's recorded hash was made by hand: it is put back and fails the run.
- **Writing a rule of a script** (`Schema/Script.cs`: a rule is a query that answers the statements that would make it hold). Its query reads the catalog's own tables and resolves no name of ours (no `to_regclass('team.x')`): both steps run with an empty search path, and the guard asks as the setup login, which may use none of our schemas. It answers nothing for a table that is not there yet. A function is PL/pgSQL. A policy or a trigger is compared with what PostgreSQL prints for it (`OwnTeamPrinted`, `Trigger.Printed`), so a new expression needs its printed form beside it. A script gives and puts back; it takes away one kind of thing, a function of ours that is not on its list. A rule of the roles script is also a clause of the catalog test.
- **The catalog test holds the database to exact lists and puts nothing right** (`Schema/Catalog.cs`; a finding fails the run and the release is not committed). A new role, schema, grant or table outside `team` is a line in a list, in the same commit. **A new team table is its file and nothing else** unless the web server must not write it (a line in `Unwritten`), another role needs it (lines in `TablePolicies` and `TableGrants`) or it holds a token's hash (a line in `Withheld` and a column grant without the hash for `team_role` and for `support_role`: neither may read a `*_hash` column of a team table). Every table of `team` has `team_id`, a uuid never null, the key `(team_id, id)`, no unique key, exclusion constraint or foreign key without `team_id`, `team_id` pointing at the anchor `team.team` by an enforced key with cascade, and no foreign key across schemas. A new clause comes with its planted fault (`Tests/CatalogTests.cs`; what the policy script puts back, `Tests/PolicyTests.cs`).
- **The guard is the one way to a team's rows.** A request is a transaction that takes `team_role` and calls `guard.enter(hash)`; every team table's policy is `team_id = (select guard.team_id())`. **`guard.team_id()` keeps its name and arguments for good** (the policies depend on it; the script cannot drop it), `guard.enter` refuses any isolation level but READ COMMITTED, and **a signed-in request is a read-write transaction** (`guard.touch` moves the last use). The web server's role is given nothing in `account` or `operator` and no right on a row's `team_id`; memberships are the sign-in service's alone to write. The sign-in role's rights are per step, and it deletes nothing but an account's passkeys and passes in a recovery; `account.page_pass` is **never updated**; an invitation naming no person is not accepted.
- **The support reader** (#434 B9) is a read-only role, `support_role`, whose login is a person's, made by hand (`infra/bootstrap/support_reader.sh make`; `sql` signs in as it), so **no address is in the repository, the state or an environment's settings, and a test uses `owner@example.com`**. The scripts know the login by Cloud SQL's mark, the role `cloudsqliamuser`; a rule that gives the reader anything reads `Roles.Reader`. It reads one team after `guard.support_enter(team, reason)`, which writes the team's audit row and never names the login in it; nothing is read in the transaction that enters, so the audit row cannot be rolled back after reading. Every team table carries `support_p` with no line written. There is no time-limited grant in front of the login (#442).
- **Tests run on a real PostgreSQL 18 dressed as a new Cloud SQL instance** (`Tests/TestCluster.cs`), found by `INFERNO_TEST_POSTGRES`; they fail, not skip, without it. `Tests/World.cs` makes teams as the sign-in service would (`make-team`, an enrolment and a sign-in for each), so every right is used in the tests; `DatabaseAloneTests` asks every table of `team` by name from the catalog, so **a new team table adds its rows to what `World` makes** and is covered with no test written.

### The data layer

- **Only the data layer refers to the database's driver** (#443 K10.4). `Data` and `Schema` are the data layer; a service holds `Data/MainDatabase`, never a connection, a pool or a driver's exception, and what a service needs of the database is a method added to the data layer (`Data/SignInDatabase.cs`, `Data/TeamDatabase.cs`). The reference check (`Check/References.cs`) reads the programs as published and runs in the `Dockerfile`'s build stage, so no image exists of a program that fails it; every shipped assembly is named by the build's manifest (which assemblies are ours is read from it, never typed in) and is on the committed list `Check/shipped.txt`, and a new library is a line added to the list on purpose.
- **Every statement is a constant in the data layer** (`Data/Statement.cs`): `Statement<TArguments, TRow>.Of("…")`, whose text must be a compile-time constant (CA1857 is an error in every cloud project, `cloud/statements.globalconfig`), declared with its argument record and row record; Dapper reads rows by one name rule (`is_taken` to `IsTaken`). The sign-in service's statements are `Data/SignInSql.cs`, the web server's `Data/TeamSql.cs` (each given `@team` by `TeamRequest`; an argument record with a property named team is refused), and **those that cross teams by design are in `Data/SignInAcrossTeamsSql.cs`**, kept short for the owner to read. A statement on a team table binds `team_id` to `@team` although the role's policy would allow more. Ids are made in C#, and so is every time that is not the statement's own `now()`.
- **The statement check holds every statement to this, with no line written for a new one** (`Tests/StatementCheck.cs`, `StatementScan.cs`, `StatementDoors.cs`, `StatementCheckTests.cs`): it finds every statement in the compiled code of the assemblies the build's manifests name (never a typed list), plans each and reads the plan node by node, and a finding names the statement, its file and the node. To pass it: every node that reads a team table has `team_id = @team` among its own conditions (not under `or`, not through a function or a cast, not matched to another table's `team_id`, not compared with another argument); an insert writes exactly `@team` to `team_id`; no statement updates `team_id`; every index that decides an `on conflict` includes `team_id`; no `merge`; no function but an immutable built-in, `now` or `clock_timestamp` (write `now()`, not `CURRENT_TIMESTAMP`); one statement a text; the columns answer the row record by Dapper's own rule. Three safe shapes are refused on purpose and say so: a correlated `n.team_id = s.team_id`, a multi-row `VALUES`, `insert … select` through a subquery. A statement of `SignInAcrossTeamsSql.cs` is spared the reading rules and nothing else, and one there that needs no sparing is refused. A new rule brings its own planted escapes. An edit's version check is not among the rules: the first table that has `row_version` brings it.
- **Raw SQL leaves the data layer only by named doors**: text that is not a `Statement` is held to an exact list in the test, `Transaction.WayInAsync` may be called only from `TeamDatabase`, and a text handed to the driver must be a literal at the call; a new door is a line added to that list on purpose. `Schema` is outside it: its scripts send text of their own making. `MainDatabase.InTransactionAsync` opens the transaction (READ COMMITTED and read-write, whatever the database's defaults), takes the role and maps the driver's exceptions to `DatabaseException`: the SQLSTATE, the message and the constraint's name, never the detail, which can hold a row's values. Nothing above the data layer sees a connection or a transaction.

### The sign-in service and its pages

- **The pages are static files Hosting serves** (`cloud/signin_web/`; `infra/README.md` "Enrolling by invitation", "Signing in"): no inline script or style, every text a team wrote put in as text, a link's token read from the fragment and kept in the page alone. The content policy and `Cache-Control: no-store` are `firebase.json`'s, on `**`; the `hosting` step asks for every `*.html` by its title. A press calls the browser's passkey dialog with nothing awaited (`common.js`'s keeper opens the ceremony ahead of the press), and `credentialJson` sends what the credential's `toJSON()` wrote with every member it left out filled from the credential's own, reading nothing in a way that can throw: a password manager's extension can hand over a stand-in that leaves out what the library requires. Their tests are `just cloud-pages-test`.
- **Every route is a POST mapped through one of two route groups** (`SignIn/SignInApi.cs`; the one implementation of the route checks is `Service/ApiRoutes.cs`), whose mark a check reads on the endpoint routing matched, before the body is read: a page's route (`/api`) needs exactly one `Origin`, the sign-in origin of the compiled table, and `X-Inferno: 1`; a route the web app's server calls (`/server`) needs no `Origin` at all, and what it is handed is its own proof. **A route is never mapped outside the two groups** (a test walks the endpoint list and holds each route to exactly one mark), no route reads or sets a cookie, and the routes are mapped only where the service was told both its environment and its database. A request is strict JSON of at most 16 KiB (`Service/StrictJson.cs`); every refusal is one answer that says nothing of why, and the reason goes to the log without an address or a token. A pass, a code and a token are `Service/Secret.cs`: 256 random bits, only the SHA-256 of the bytes stored. An origin comes from the compiled table, never from a page's own address.
- **A step is a method of `Data/SignInDatabase.cs` in one transaction**: a ceremony or a code is spent by the one update that finds it unused before anything is verified, and a refusal after that commits. **Every transaction that locks the account's row locks it before any other row of the account**, which keeps a pass or a code from turning into a sign-in while a recovery runs and keeps the steps from deadlocking; a new step that turns one thing of an account into another follows it. A recovery replaces every passkey and ends every pass, unused code, sign-in and pending change of address, and nothing made before it admits anyone after it; a confirmed change of address ends every open recovery.
- **The passkey library is ASP.NET Core Identity's `PasskeyHandler` called directly** (`SignIn/Passkeys.cs`), user verification required and checked again on the result. The library turns any exception inside a verification into a refused answer, so whatever our own code throws while the library runs it is kept and thrown again after it answers (`Faults`, one per ceremony): **a database failure is a 503 and a rollback, never a refused passkey**, and a cancellation still cancels. **No service holds a key ring** (`Service/NoKeyRing.cs` is every service's Data Protection provider and throws). Tests drive the real routes with a software authenticator (`Tests/SoftAuthenticator.cs`), each planted answer refused for its own reason.
- **An ask by email answers every asker alike, at one floor of time** (`SignIn/Asks.cs`: the floor, the work's budget and the count of asks in hand, shared by recovery's ask and the change of address; a new ask at a floor uses it; the caps are in `SignIn/Recovery.cs` and `SignIn/AddressChange.cs`, and the page's and the mail's numbers are held to them by tests). No account, a cap, a failed send and a failed database all answer the same `200 {}` and are told apart only in the log, which holds no address; nothing is written or mailed for an address no account has; the row is committed before the link is mailed, and nothing can run after the answer (the service has no CPU then). A change of address writes every ask alike, so that neither the caps nor the fate of an earlier link tells an account holder whether another address has an account.
- **A change of address needs the passkey at both ends, and no change commits unannounced** (`infra/README.md` "The account's page, and a change of address"): `confirm` needs a pass as well as the link's token (a mistyped address must not hand a stranger the account), and the notice is mailed to the old address before the commit; a notice that cannot be sent rolls back and answers 503. **A security event's detail holds ids only**, since it is shown: never an address, a token or a hash. An address is kept lower-cased by one helper (`MailAddresses.AsKept`).
- **The operator's commands are commands of the sign-in service's program, run as Cloud Run jobs** (#434 B9; `SignIn/MakeTeamCommand.cs`, `modules/platform/sign_in.tf`, `infra/bootstrap/make_team.sh`). A new command: its name in the job's `for_each`, its line in `command_of`, its script. **The invitation's link is in the mailed message alone**: no line of the command, the job or its script holds the link or its token (a test plants a token and holds every outcome's output to that), and only the token's SHA-256 is stored. `make-team` mails the owner's invitation before its transaction commits, so a failed send rolls the team back; it refuses before opening the database where it was told no environment or no mail key.
- **Account mail goes through Resend with a key that can only send, and that key is the system's one stored secret** (`infra/README.md` "Mail"). `OutgoingMail` (`SignIn/Mail.cs`) is made only by a composer and is plain text: never HTML, never a Reply-To. **No outside value reaches a header**: the subject and the sender are constants or the compiled table's, a team's and a person's names go in the body, the recipient passes `MailAddresses.IsPlain`, and a bad value is refused, never cleaned. `ResendMail.cs` is the one class that knows Resend: anything but a 2xx is a `MailFailed` with the step, the status and Resend's error name, never its message, and nothing is queued or retried; at a desk `DeskMail` prints the message, and the tests' sender is `RecordingMail`. Each environment sends from its web app's host (`Deployment.SenderAddress`) under its own key, of Resend's kind `sending_access` tied to that domain, so staging's key cannot send as production. **The key is in Secret Manager and nowhere else**: OpenTofu declares the container `resend-api-key` with no version, since a version would put the value in the state (`mail_key_test.sh` holds every file under `infra/` to that); the owner puts the value in by hand (`infra/bootstrap/mail_key.sh staging|production`); a program is told only the secret's name (`MAIL_KEY_SECRET`) and reads the key again when Resend answers 401 or 403, so a replaced key is taken up with no deploy. **The sign-in service does not start where it was told its environment and database and no mail key.** `prove-mail` (staging only; `infra/bootstrap/prove_mail.sh staging ADDRESS`) is TEMPORARY and stays until production's switch decides whether production's key is proved with it. Resend keeps each message's body for 30 days, an invitation's link included: its account is the owner's alone and no service holds a full-access key to it, and while the connector the build's tooling used to set the account up exists, no message that holds a link is read through it, only delivery states and ids.
- **A run at a desk exists in Debug builds only** (`just cloud-run-signin`, `just cloud-local-make-team`, `just cloud-run`; `INFERNO_ENVIRONMENT=local`, `Service/LocalPages.cs`): all of it is under `#if DEBUG`, the published programs stop at start on `local`, and the reference check refuses a published assembly that holds a desk-only name or literal (the two lists in `Check/References.cs`), so a new one is added there in the same commit.

### The web app's session

- **A cookie alone signs nobody in** (`Server/Session.cs`; `infra/README.md` "The web app's session"): any host under `inferno.racing` can write a `__session` cookie into a browser and Hosting passes it on. `POST /api/session/create` sets the cookie and answers a mark, which the page keeps and sends as `X-Inferno-Session` with every signed-in request; the server answers only where exactly one cookie and exactly one mark agree (constant time), else `401` with its own cookie cleared. **`create` never reads a cookie, only `create`'s answer carries a mark, and the mark is never the hash the database keeps.**
- **The routes are `Server/WebApi.cs`**, each a POST under `/api` through `Service/ApiRoutes.cs` (a page's group: the service's own origin from `Deployment` and `X-Inferno: 1`), strict JSON, every answer `private, no-store`, mapped only where the service was told its environment and its database. The web server reaches the sign-in service through `ISignInService` (`Server/SignInClient.cs`: no `Origin`, no cookie, no redirect, strict answers; a test puts a failing one in its place), and a failure there is a 503 that sets and clears nothing.
- **A signed-in request goes through `Data/TeamDatabase.InRequestAsync` and nothing else**: one transaction, `team_role`, `guard.enter` with the SHA-256 of the token's 32 bytes, the team and its name from `guard.team_id()` and `guard.team_name()`; these are constants of the way in (`Transaction.WayInAsync`), **never a `Statement`**. Only the guard's 'guard: refused' is "signed out"; any other error of the guard is a failure.
- **The pages are `cloud/web/app.*`, `signed-in.*` and `session.js`; `index.html` and `logo.png` are production's public page and do not change, and the main site's header rules are never on `**`** (the public page has an inline style; a rule on `**` also lands on the service's answers). Production publishes the pages with no API behind them.

## Tire Pressure Calculator

The `tire_pressure_calculator/` directory contains the cold tire pressure calculator: a manual Gay-Lussac mode (four FL/FR/RL/RR quadrants: current temp °C + target hot temp °C + target hot pressure bar → cold gauge pressure to set) and a Circuit Prediction mode that predicts per-corner hot temps from the fitted tire warmup model (`data/tire_dataset/tire_model.json`), with inputs for track, car, tire compound (forced per-car choice — one tire on all four corners), condition, lap, ambient, cloud cover, and target lap time (m:ss.s text), plus prefill of the corner-card targets (hot temp from the model's per-car medians; hot pressure from the team table `data/tire_dataset/hot_pressure_targets.yaml` per car + compound, copied into `tire_model.json`). Circuit Prediction is the default mode. In that mode a Preview button beside the mode toggle (Setup while previewing) swaps the four cards' fields for pressure-over-stint charts (`web/js/chart.js`, data from `predictCornerTrajectory` in `model.js`): time from pit exit on x with a tick per lap, gauge pressure on y, the target as a dashed line, the viewport showing 1.5 × the target lap and scrolling on to five times it; the web app only so far. Corner targets are remembered per configuration (car + compound + condition, `TargetMemory` in the settings JSON): a configuration is prefilled the first time it is opened and after Reset, otherwise the targets the user left for it come back. Where the prediction reads a simulated entry (`source: "sim"`, the cutover; the reading rules are docs/tire_model.md §2.7), both show GSI's attribution line under the model-data footer and flag a target lap time outside the car's logged pace or faster than its limit (answered either way); a saved pooled FJ reads the pooled logged entries, with a hint to pick its raw car. Two implementations share the same behavior, strings, and settings JSON shape:

```
tire_pressure_calculator/
  Core/           # C# Avalonia shared UI + modeling (.NET 11, Avalonia 11.3)
    Services/Modeling/   # EnergyBalance, TireModel, loader — C# port of tire_model/predict.py
    Services/CircuitPredictor.cs
    ViewModels/ Views/ Localization/
  Desktop/        # Windows/Linux desktop head
  Android/        # Android head
  Tests/          # xunit tests incl. Python-parity fixture (Fixtures/python_predictions.json)
  web/            # Static web app (plain HTML/CSS/JS, no build step) — deployed to tires.inferno.racing
    js/model.js   # JS port of the modeling layer (pinned to the same parity fixture)
    js/strings.js # Must stay in sync with Core/Localization/strings.json (tested)
    js/app.js     # DOM wiring, localStorage settings (same key/shape as C# AppSettings)
    sw.js         # Service worker (installable PWA, offline); cache version stamped at deploy
    tests/        # node --test suites
```

The web app fetches `tire_model.json` at runtime; deploy workflows copy it from `data/tire_dataset/` next to `index.html`. Retraining the model (`just tire-build-warmup-table`) + redeploy is enough to update it.

### Web app

```bash
just tire-web-test    # node --test parity + unit tests
just tire-web-serve   # serve locally, open http://localhost:8080/tire_pressure_calculator/web/
```

### Building the .NET heads

```bash
# Dev run (requires display - WSLg or X11):
cd /home/m3rlin45/code/motorsports_data_notebook/tire_pressure_calculator && dotnet run --project Desktop

# Windows single-file exe (cross-compiled from Linux, trimmed, not AOT):
cd /home/m3rlin45/code/motorsports_data_notebook/tire_pressure_calculator && \
dotnet publish Desktop/TirePressureCalculator.Desktop.csproj -c Release -r win-x64 --self-contained \
  -p:PublishAot=false -p:PublishTrimmed=true -p:TrimMode=full \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

# Linux AOT native binary (requires clang, zlib1g-dev):
cd /home/m3rlin45/code/motorsports_data_notebook/tire_pressure_calculator && \
dotnet publish Desktop/TirePressureCalculator.Desktop.csproj -c Release -r linux-x64 --self-contained
```

Note: Cross-OS NativeAOT is not supported. Windows builds from Linux use trimmed single-file instead. NativeAOT works for linux-x64 when building on Linux.

## Tire Dataset (tire_etl / tire_model)

`src/motorsports_data_notebook/tire_etl/` extracts the AIM sessions into `data/tire_dataset/` (sessions, laps, timeseries, notes, weather; see `data/tire_dataset/README.md` for the layout and the delta workflow); `src/motorsports_data_notebook/tire_model/` trains and validates the cold tire pressure model from it. Design rules, in priority order:

- **The extractor does the minimum.** Lap/stint splitting, GPS track and layout resolution, channel selection and renaming, notes/weather enrichment. Nothing else. An extractor change means a version bump and a full re-extract (20+ min and a rewrite of every timeseries file), so anything that can be a code change plus a retrain must not live here.
- **Raw samples are stored verbatim at their native rate.** Every selected channel keeps its own raw timecode array from the file: no downsampling, no alignment onto another channel's clock, no interpolation, no dropped or filled samples. Values are stored at the narrowest float width that holds them exactly (float16 where the logger logged float16, float32 otherwise, float64 for positions); the cast is exact by construction, never a rounding. The raw files do not share timebases even within a sensor family (each TPMS corner is its own timebase; the KK-SII dash logs its accelerometer as pairs of samples 2 ms apart on 50 Hz frames, 100 Hz in bursts; the KK-F's `YawRate` is separate from `RollRate`/`PitchRate`), so a storage rule must never be allowed to shift a sample to make channels line up.
- **Resampling and merging happen only at query time.** Putting channels on one clock (lateral g, longitudinal g and speed for the heat rate; IMU candidates onto the GPS clock for validation; TPMS onto the 1 s rolling clock) is the job of the loaders in `tire_etl/dataset.py` and of the consumer, never of the extractor.
- **Cleaning happens at training time.** Stale-TPMS masking, usability filters and any future data-quality rule live in `tire_model/cleaning.py` (tests in `tests/tire_model/test_cleaning.py`) and run when the model loads the data. Fix a data problem there and retrain; do not re-extract. `just tire-clean-laps` materialises the cleaned laps table for queries.
- **The car is what the file says, unless `session_overrides.yaml` says otherwise.** The KK-SII, the KK-F and the KK-F-V2 share one SW4 wheel and the vehicle name on it is changed by hand, so a recording can name the wrong car (its channel set is then the other car's). Such files are listed in `data/tire_dataset/session_overrides.yaml` with the car really recorded and the evidence; the extractor applies it before grouping (`tire_etl/overrides.py`), so the session id, the vehicle profile and `sessions.car` follow the correction and `sessions.car_declared` keeps what the file says. Editing the file re-extracts the affected recordings; never fix a car label anywhere else.
- **The track condition is the weather archive's surface water balance, unless `condition_overrides.yaml` says otherwise** (#395). At the damp boundary the archive is wrong both ways and lap pace does not tell dry from damp (noted-damp sessions run within 2 % of dry pace), so no rule on pace or notes relabels sessions; the owner's word on a track day goes in `data/tire_dataset/condition_overrides.yaml` with the evidence, and `wetness.apply_condition_overrides` applies it wherever the label is made (`warmup_table._attach_weather`, every caller passing `load_condition_overrides(root)`, and `lapsim/geometry.session_conditions`). It is training-time, never the extractor's; editing it needs a retrain.
- **The FJ's constants are pooled; its logged entries are per raw car** (#383). `CAR_FIT_ALIASES` pools the KK-SII, the KK-F and the KK-F-V2 for K, tau, kappa, the shares, the compound K and the corner defaults. The fit also writes each entry (heat per tyre with its pace curve, typical lap time, out-lap) per raw car in `*_by_track_raw_car_cond` beside the pooled tables (`warmup_table.RAW_CAR_ENTRIES`), only where the raw car has at least two training sessions and a pace curve there (the guard, rule (b), `RAW_CAR_MIN_SESSIONS`, `RAW_CAR_NEEDS_CURVE`); elsewhere it reads the pooled entry. Every predictor (`predict._entry_row`, `model.js` `entryRow`, `TireModel.EntryRow`) reads a raw car's own row before the pooled car's at each step of the condition chain; the track and global fallbacks average the pooled rows only. A simulated entry placed for a pooled car answers its raw cars too (`pressure.place`). With the tables in the artifact the calculators' car picker lists the raw cars in place of the FJ (a saved FJ keeps working); the constants and prefills resolve a raw name to the FJ. Measured in docs §2.5a.
- **Sensor selection is the one ETL verdict.** Which accelerometer/gyro series to trust (IMU vs GPS-derived, issue #203) is decided by the extractor and recorded as metadata: one verdict per session for whether the sensor is sound (including `imu_swapped`, where the loader hands the IMU's two horizontal channels out exchanged), plus a source for every 20 s window of the run — `imu`, `gps` (the IMU has no samples or is frozen there) or `discard` (no usable sensor: the GPS fallback has a spike and there is no IMU behind it). The raw channels are still stored unmodified — a discarded window keeps every sample, marked by the sparse `discard` column of the timeseries (true on its rows, null elsewhere) — and the loader (`kinematics.load_kinematics`) applies both. Consumers train on windows, not whole sessions: a discarded window is a hole in the heat input, never a value — per-lap summaries of a lap with a hole are NaN, and the per-second fit restarts from the measured state after it.

## Lap Simulation (tire_model/lapsim)

The simulated-lap heat source (issues #202–#208): a track model, a car model, a driver model and a heat model that stack under the pressure model. The calculators predict from its simulated entries wherever it covers a cell (below); the pressure model's constants are still fitted on logged heat. Reports and caches go to `workspace/lapsim/` (not committed), so a gate's numbers are written into `docs/tire_model.md` §2.12, never here. The tracks are committed, in `data/lapsim/tracks/`, and so are the export of the simulated laps and the car models it is made from, in `data/lapsim/exports/` and `data/lapsim/cars/` (below). Run the gates with `just tire-lapsim <command>`.

- **Nothing in the lap simulation goes into the extractor.** Geometry is computed per session at query time (`lapsim/geometry.py`); `tire_etl/kinematics.position_kinematics` and `layouts._local_xy` are the reference the IMU verdicts were scored against and are used read-only.
- **Course comes from the Doppler velocity, not from position.** The stored `gps_yaw_rate_dps` is libxrk's one-sample difference of the GPS course, so its running sum is the course; curvature is one derivative of that. Position gives the frame, the lap boundaries and the check.
- **Everything is on the position clock.** GPS velocity trails GPS position by 65–440 ms depending on the logger; `geometry.session_geometry` estimates the lag per session and hands out speed and course at `t + lag`. Take V from there, not from `speed_ms` directly, whenever it is paired with position.
- **Metric frame.** `geometry.local_xy` (WGS84 ellipsoid, origin at the layout's start/finish gate) for anything whose scale matters; the extractor's sphere projection is 0.2 % anisotropic.
- **The accelerometer is late too.** It trails GPS position by about 120 ms on the SW4, 50–60 ms on the Inferno 86's loggers and 30 ms on the others (`track.accel_delay`). Shift it onto the position clock before comparing it with anything from GPS at better than a few hundredths of a g.
- **A track is `track.build_track_model(root, layout_key)`**: laps projected onto a reference line within an 80 m window (Suzuka crosses itself), κ from the per-bin median of the Doppler course over 10 m, positive in a right turn. A lap does not end where it began (up to 10 m to the side on a wide straight), so the first reference line is open at the start line.
- **Compare tracks profile against profile, through the heat chain** (`holdout.compare_profiles`): two curvature profiles at one speed trace through `share_heat_rate`, as the log ratio of lap-mean heat per tyre. The day-to-day floor of that number is 0.003–0.012 depending on the layout; a difference between cars means something only beside it, and only with three days and thirty laps behind each side.
- **Laps keep the dataset's `lap_num`**; gate crossings only place `s = 0`. `geometry.clean_lap_index(root)` is the one place the clean-lap and build-lap verdicts are computed. The dry build takes laps on pace alone and does not use the wet label: the road is the same wet or dry, and a wet session is slow.
- **Wet days are a separate basis, and a layout keeps a wet track beside the dry one where it has the laps** (`build_track_model(..., basis="wet")`, 30 laps on 3 days, every car pooled). The line driven in the wet is 1–3 m from the dry line with apexes 4–9 % tighter. "Fast" in the wet is judged among wet sessions only: labelled wet, off the dry pace, then the same 1.05 × and 1.02 × rules against the car's wet reference.
- **The car model is in the ground frame** (`frame.ground_series`: `V·Δψ/Δt` and `ΔV/Δt` over 0.5 s on the position clock). What a session's accelerometer reads of it is a per-session measurement (`frame.session_frame`: lateral slope and zero, longitudinal zero), never a per-car constant: the slope belongs to the layout and the zero steps between days. Nothing is fitted by side (the simulation has one limit both ways), and reading the limit by side is the owner's to decide.
- **Heat for any comparison is production's chain on one lap, the same chain on both sides** (`heat.bin_1s` + `heat.lap_heat`, the seconds counted from the lap's start; a simulated lap goes through it by `heat.sim_heat`). Smoothing a series first lowers its heat, so a table made by one chain cannot be read against laps put through the other. Gate D1 (`check-heat-chain`, `heat_gate.py`) holds the chain to production's own per-lap heat on the laps production fits; gate D3 (lateral heat simulated over logged, and right turns less left) is two more measures in gate C3's report. A frame factor (`heat_gate.frame_factor`) exists only in the sensor's frame, `--heat-frame sensor`; in the tyres' frame, the default, it is 1.
- **A car's numbers come from its sample tables** (`samples.car_tables`: full throttle, coast, braking zones, apexes, on the dry and the wet build laps), with the track's grade taken out. Throttle and brake are read relative to the session's own range (full = top 5 % of closed-to-open, brake on = 5 % of the hardest application), so no threshold is written per car, logger or unit; channels logged on change hold their last value.
- **`mu_y` is the car's cornering limit, and the solver's knob is the driver's use of it** (#312; `limits.car_limit`, `car_gate.set_limit`; docs §2.12 C9). The limit is the best the car has been shown to do: per corner the expected best of m = 20 passes of the lateral the tyres hold over the load on them, the median over the corners with 2m passes (`grip.mu_y_limit`); it is read without the fold in every fold, and no pace moves it. The knob u is the share of it a lap uses, in cornering and braking alike (q = −ln u); a car's *typical use* (`meta.use_ref`, the median over its layouts of the use of a day's best lap) is what is carried to a layout it has not run. Reports keep `u` as the pace against the typical use and add `use`. Do not describe u as grip. A driver's braking share is of `mu_b` at a use of 1, and `mu_b` stays the stops' peak level (`limits.braking_best` is only reported, in gate C2); a car with no driver entry brakes at `mu_b` times the use, so "braked at the limit" as a comparison arm means `mu_b` at the typical use (`car_holdout.convene` holds it there). The limit is read as each sensor's own peak in the corner, which is biased upward by the noise; the reading where the other sensor peaks (`car_limit(..., cross=True)`) is biased downward, the truth lies between, and changing the reading in use is the owner's call. A model without a limit is still set by the old convention (`car_gate.set_convention`). `mu_b`, power and drag are measurements and are not moved by any of it.
- **Drive out of a corner goes through the driven axle** (`SolverCar.drive_share`, `solver.DRIVEN_AXLE_DEFAULT`; on for all three cars): the grip left for drive is the rear's share of the static weight (production's `CAR_FACTS`, stated, not fitted) times what the cornering leaves. The share rides in the last entry of the car's power table, so neither solver form has an argument for it and a share of 1 is the old arithmetic to the last bit. The fit reads its laterals in the tyres' frame (`car.TYRES_FRAME_READS`: `k_corner_drag`, the straight-line stops and the braking shape from the `*_tyre_g` columns).
- **A car is a chassis with powertrains; how it is driven is not the car**. Drag, cornering drag, braking and lateral level are shared by a car's raw cars; an engine change is a new powertrain of the same car (`car.FAMILY`, `car.POWERTRAINS`: the KK-F-V2 under the KK-F; the Inferno 86's second engine from 2026-06-01, with its 4.1 final drive), each with its power against rpm, its gears and its `scale` against the car's first. The driver's shift point is read per day from the logs (`car.shift_rpm_by_day`) and goes to the solver beside the pace knob; a new shift light is not a new car. Never split a car for a change in how it is driven.
- **A gear is made from speed over rpm where the logger has none, at query time** (`car.with_gears`: a day's speed/rpm values fall into one cluster per gear; never in the extractor, never replacing a logged gear). It is numbered among the gears seen, not as the gearbox numbers them. **The gear set is the day's setup** (`car.gear_sets_by_day`, `car.complete_sets`): the KK-SII has per-circuit gearing (two sets; its first Tsukuba day ran the Suzuka gears), so a day's set goes to the solver beside the shift point and is not a new car. A powertrain whose gear is inferred is still driven on its one `p_specific` (`solver.INFERRED_GEARS_DRIVE`, off): on the KK-SII the curve through the gears scored worse (docs §2.12 D1).
- **The solver works on a batch of laps, in two forms that must stay identical** (`solver.solve_laps`, `solver.drive_laps`; a lap's own car and u per row). `lapsim/_tensor.py` is numpy with the laps as an axis (the reference, and what runs without numba); `lapsim/_kernel.py` is the same statements compiled with numba, one lane per lap across the cores. Change the two together: the tests hold node speeds, lap times, u and statuses to the last bit, and a speed-up is accepted only when the C2 and C3 reports come out unchanged. Give the gates batches (all the laps of a layout in one call), never a loop of single laps: one lap alone costs 0.5 s in numpy.
- **Do a thing once at the level it belongs to, and every line of an array at once.** What depends on the session (a sorted, filtered series; a speed on another clock) or on the track (the build laps' band) is computed there and a lap takes a slice of it; a per-row or per-column statistic goes through one call (`geometry.nan_median`, a single pandas grouped call), never a Python loop over groups. A rewrite of this kind is accepted only with the outputs identical: the gate reports, the track JSON, the cached tables and the fit's unrounded workings (§2.12 has the method and the timings).
- **Power is compared at equal rpm and in standard air.** A level read per speed bin mixes the engine with the gear the car was in and the air of the day. `car.air_state` gives each session its moist-air density and SAE J1349 factor; samples are brought to standard air before pooling and `car_gate.Drive` hands each lap its day's powertrain, shift point and air. Drag comes from the same rpm in different gears (`car.fit_drag_rpm`), not from an assumed constant power at the top of a straight.
- **A car is judged at each lap's own u, against a floor and against wrong cars** (`car_holdout`): a lap time alone cannot tell a car from a wrong one, because u is solved from it. A speed-trace error means something only beside the day floor (two logged laps of like lap time from different days), and a fold counts only if a planted wrong car (power × 0.85 with grip raised; another car's parameters) is outside the limits on it.
- **The engine gives `P/V − k·lat²`** (`k_corner_drag`, read from full-throttle samples above 0.5 g; `solver.CORNER_DRAG_DEFAULT`). The rule for any new term to enter the default: lower error on the top quarter of speeds and no higher leave-one-layout-out error. Without this one every car is fast at the end of the straights.
- **The braking limit has a measured shape and an upshift takes a measured time** (docs §2.12 C4; on by default, `solver.BRAKE_SHAPE_DEFAULT`, `solver.SHIFT_LOSS_DEFAULT`). `grip.brake_ellipse` (`car.braking_shape`) is how far the limit under cornering lies from #206's diamond towards the ellipse; `mu_b` is the level of the zones braked in a straight line (`car.braking_level`), because that is the pair that gives a simulated car back. A powertrain's `shift_s` (`car.shift_times`) is the drive lost per upshift. The brake's onset, the time from lift to brake and for the pressure to build (`grip.onset_s` from `car.brake_onset`; the solver cuts each speed peak flat for that long, `_kernel.open_peaks`), is built and off (`solver.BRAKE_ONSET_DEFAULT`): turning it on is the owner's call. Do not tune any of them to the gate. In the solver a term must be arithmetic and square roots only (a blend, not a power): that is what keeps the numpy and the compiled form identical to the last bit, and a term must leave the lap time continuous in u (the shift time is a band of speed, not a place on the road).
- **The road's bank is the track's, read from the elevation model, and every lap is driven on it** (`bank.road_bank`, kept as `TrackModel.bank`, positive where the left side is higher; docs §2.12 B2b). It is folded into the track's arrays by `solver._road` so that a flat road is the old arithmetic to the last bit, at full strength with nothing fitted. There is no default to set: a track with a bank is driven on it and a track without one (no tiles, `--no-dem`) is flat; `Profile.from_track(track, bank=False)` / `Drive.bank = False` exist for the comparison gate C3 reports. No flat-road arm is run. Never carry a learned per-corner grip factor between cars: it mixes the track's bank with a line that belongs to the car class.
- **The tracks are committed with their bank, in `data/lapsim/tracks/`, with attribution to GSI** (#208): gate B2 reads and writes them there, `data/lapsim/README.md` carries the source and the processed-content note GSI's terms ask for (出典：国土地理院ウェブサイト; 「地理院タイル（標高タイル（基盤地図情報数値標高モデル））を加工して作成」), and anything shipped that is computed from a lap driven on them (a simulated entry in the calculators) carries the same attribution. The raw tiles stay in `workspace/lapsim/gsi/` and the tracks of gate B3's folds, which have no bank, in `workspace/lapsim/tracks/folds/`.
- **Heat is of what the tyres hold** (`bank.tyre_lateral_g`: `V²κ·cos b / g − sin b`, b the angle by which the left side is higher; `holdout.tyre_heat(..., bank)`, `SimLap.lat_tyre_g`). That is what an accelerometer on the road's plane reads and so what production's chain is given; `V²κ` is the ground-frame lateral and is more than the tyres hold wherever the road leans into the turn. Compare simulated with logged heat in one frame on both sides. The car's sample tables keep every lateral in both frames (`*_tyre_g` beside the ground-frame column, `bank.to_tyres_frame`) and an apex has the `load` on the tyres there, so that lateral over load is the share of the grip a pass used (#312).
- **Gate C3 is an attainment score, not a pass or a fail** (`car_holdout.attainment`, `GateReport.score`; docs §2.12 C6): a cell is one car at one layout at one level of pace on one measure (speed round the lap, the sizes of the end-of-straight and apex errors, braking), and it passes when the simulated lap is no further from the logged lap than a logged lap of another day is. Measures are read at P75, P90 and P95 of pace (`car_holdout.PACE_LEVELS`); use percentiles of pace, not a margin of lap time, and do not score above P95, where the laps come from one day and have nothing to be set against. The count moves by about 2 cells by chance and a gain under about 5 is not told from noise: judge a change by the cells it wins and loses, and compare two versions of the simulation on the same laps, where position error cancels. Keep a measure this plain: a number for the match to reality, with reality against itself beside it. **Braking is judged by how far the simulated deceleration is from the logged one** (`car_holdout.braking_match`: the RMS difference in g at the same places on the track, wherever the logged lap slows by 0.2 g or more, held out by day; its yardstick is `pace_yardsticks`); there is no braking-point measure.
- **The car's braking limit is the car's; the laps are braked as the driver brakes** (#312; docs §2.12 C7). A model's `driver` entry holds `brake_use` (the level, as a share of `mu_b` at a use of 1) and `brake_use_ellipse` (the shape held under cornering, less than the limit's), read by `car_gate.set_use` from the logged deceleration of the car's laps, each at its own u: the braking force over `mu_b·u` against the lateral over `mu_y·u`, the median per band of lateral, then the solver's own form by least squares. The pace knob multiplies the level like the limit. The car is put at its cornering limit first and the use is read there (`car_gate.at_limit`, then `set_use`); `_with_mu_y` moves the share with `mu_y` so that the laps stay the same laps. The reading must give a planted use back (gate C2: within 2 %). `Drive.brake_use = False` and `SolverCar.from_model(..., brake_use=False)` brake at the limit, for the comparison and for the recovery of a known car. A planted wrong car keeps the fitted car's driver (`car_holdout.convene(..., use=)`). Do not choose the level by the count.
- **The pace knob is the driver's, not a scale on the grip** (#313; docs §2.12 C7; the design is `docs/lapsim_driver_model.md`). Grip belongs to the car, the day and the condition; the lap's pace is how much of it the driver uses. u multiplies `mu_y` and `mu_b`, and a wet lap differs from a dry one by `wet.grip_scale` on the same two numbers and nothing else. Do not describe u as grip, and do not add terms that lean on it being one. The car's limit is its best moments put together, labelled as a floor under the true limit, which cannot be read from one driver's laps; the driver model is every way a lap falls short of it. Settled: the knob is uniform, and a direction by phase or corner is added only if a stint-level test finds one; m = 20, with 10 and 50 reported beside it; a dry day's level is the driver's and goes into the knob; the car is checked by the max driver against the best logged lap, with the sum of the best segments as a diagnostic; a wet day's water level is a condition, solved from the target lap time with no wetness input; a target outside the logged range of pace is answered and flagged, not refused. **Do not read a slope against lap time within a day as how pace moves the lap**: corner-to-corner scatter alone gives slopes of the logged size, and a direction planted in the knob is not read back. A lap time or a speed trace fixes only the product of limit and use.
- **A use cannot pass 1, where a lap is answered** (`solver._knob`, `SolverCar.use_cap`; docs §2.12 "The cap"). With the knob above 1 the cornering stays at the limit and the braking level rises, `min(mu_b·brake_use·u, mu_b)`, to the car's own at u = 1/`brake_use` (the knob's end lap); past it the lap time is flat and a faster target has no root. It is built above the two solver forms (a capped lane is handed its limits with a knob of 1; neither `_kernel` nor `_tensor` knows of it) and is asked for explicitly, `from_model(..., use_cap=True)` / `Drive.use_cap`: by the pace table and by gate C3 for the fitted car's held-out laps, and only for a car whose `mu_y` is its limit. **Do not turn it on in the fit's workings, a recovery, a planted wrong car or a comparison arm**: they use the knob as a free scale.
- **A pace table holds laps, not heat, on the axis of use** (`pace.build_table(model, track)`, `lapsim check-pace-table`; docs §2.12 "Gate D1, the pace table"): twelve laps evenly in q = −ln(use) from a use of 0.40 to 1, each kept as its speed at the track's nodes, and `PaceTable.heat(lap_time, shares)` splits a lap with the caller's force shares, log-log between the knots, within 1 % of a direct solve. Never store per-tyre heat columns in it: heat is defined by the shares of the fit in hand (#208). A table states what it assumes of the car (`assumes`); read a lap against the table of its own powertrain. The lap at a use of 1 is braked as the driver brakes and is not the max driver's lap (kept beside the table as `max_driver_lap_s`). A target lap time is `ok`, `outside_support` (answered and flagged: outside the car's logged range of use, `meta.use_range` saved by gate C2) or `no_solution` (faster than the knob's end lap); a table of a car at its limit has two more knots from a use of 1 to the end lap. The out-lap of each knot runs from the pit exit's join (`meta.pit`) to the line.
- **The wet is the same car at a lower use on the dry track, and no wet term is in the default** (gate D2, `lapsim check-wet`, `wet.py`, `wet_gate.py`; docs §2.12 "Gate D2, the wet"). A wet lap is solved to its lap time, so the wet grip scale, the day's water level and the driver's use are one product no simulated lap depends on; only braking falling less than cornering (`SolverCar.wet_brake`, from `wet.wet_terms`) and the wet line are not absorbed, and neither met its entry rule: `solver.WET_BRAKE_DEFAULT` is off and the wet line is not driven. **D2 is scored against a logged lap of the same wet day** (the wet only; gates C3 and D3 keep the other-day form), so read its count beside the dry gate's same-day count, not beside gate C3's. Do not re-cut the braking term by car to make it pass, and do not build a wet pace table: the dry table read at the target lap time is the wet entry until a wet term enters, its support running down to the car's slowest wet build lap (`meta.use_range_wet`, saved by gate C2). A D2 fold holds out the wet term only; the car is gate C2's dry car.
- **Segment E (#207) compares the simulation's heat with production's heat, as paired runs against real laps, with no fixed limits.** "Observed heat" in E and F is production's own per-lap heat; one chain, production's and unsmoothed, on both sides. A cell is a car at a layout at a level of pace (P75, P90, P95) on one tyre and passes when the simulated lap's heat is no further from the logged lap's than a logged lap of another day is. **Do not report E against a fixed percentage**: #207's fixed limits are gone from code and reports, because a car with 0.85 of the power was inside them in every cell.
- **Gate E1 and gate E2 ride on gate C3's folds** (`heat_match.py`; items in `check-car-holdout`'s report and one in `check-wet`, `wet_gate.wet_heat`; docs §2.12). A held-out lap's own solved lap goes through production's chain (`score_laps(..., share=)` gives `sim_q_<tyre>`; not `h_<tyre>`, which is gate C3's heat *error*); a yardstick pair is two logged laps of the same kind of source; the arm with the car unseen on a track from other cars is `transfer_laps`. Heat at a given lap time is set by the track and the lap time, so **the count does not tell the fitted car from one with 0.85 of the power**; heat is three to five times as steep as lap time, so a lap time that is supplied well still gives a heat that is not the logged lap's. **The pace response is measured in bands of pace, not as a slope** (`heat_match.band_heat`).
- **The simulation-based model is to replace the current calculator model and to run as a simulation in the browser; today it ships as a precomputed pace table** (form A, no solver in the client; docs §2.12 "The goal restated"). The calculators predict from simulated entries (`entry_coverage`, the mechanics bullet below) wherever the simulation covers a cell: every committed track, every raw car with a car model, in the dry, the damp and the wet; a wet or damp cell is covered only where a logged lap time of that condition exists. Elsewhere they predict from the logged entries. What is still the current model: the pressure model's constants (K, τ, κ, shares), fitted on logged heat in the tyres' frame (#376), and the logged fallbacks. **The calculator is judged by MAE over folds of held-out data**: the standing holdout is `just tire-lapsim check-pressure-holdout`, the shipped arm `served` beside the current calculator on the same folds, fits and rows; when the owner says "the n-fold analysis" this is what is meant, not gate F's paired days (which are reported beside). Read that MAE knowing a heat 5 % too low can score better. Do not port the solver or delete the logged entries without the owner's call.
- **The standing holdout on simulated heat** (`just tire-lapsim check-pressure-holdout`; the folds run side by side on half the cores as worker processes of two threads each, `--workers`; its results are in docs §2.12). **A fold's held-out sessions, and only those, are out of every model under a simulated entry** (`pressure_gate.held_out_drive`, `track_without`, `seen_cell`): the pressure fit, the car model, the track's curvature, the frame factor, the fed use. Do not hold out more (a whole car, a whole track) in this evaluation, and do not leave a held-out session in any of them. Gate F's paired-day measure and this MAE can disagree by about 1 mbar each way.
- **How the calculators are compared, and how to do it again: `docs/calculator_evaluation.md`; `just tire-sim-compare` runs every comparison** (gate F, the standing holdout with the simulation-based calculator beside the current one, the KK-F fitted apart and `compare-pressure-holdouts`, `pressure-pace-margins` and the holdout by pace at four fractions). The simulation-based calculator is cut over: `tire_model.json` carries simulated entries from the committed export. A change to a track, a car model, the heat chain or the pressure fit is judged by running that recipe again, and lands by these steps: `lapsim export-entries` rebuilds the export and commits the car models it is made from (`data/lapsim/cars/`), a retrain places the export, and the parity fixture is regenerated.
- **Two switches on that holdout are for experiments and are not defaults** (docs §2.12). `--split KK-F KK-F-V2` fits the KK-F apart from the KK-SII (`pressure_gate.split_pooling` changes `CAR_FIT_ALIASES` for the process only). `--fastest FRACTION` holds each cell's fastest share of dry sessions out of every model, to ask for a lap time under anything trained on. The current calculator's pace curve is already a simulated faster lap, so do not expect the simulation to win on extrapolating pace without data that extrapolates.
- **Gate F (#208) compares the pressure a simulated lap leads to with paired real days** (`just tire-lapsim check-pressure`; `lapsim/pressure.py` the mechanics, `lapsim/pressure_gate.py` the folds, the arms and the report; docs §2.12 "Segment F", "Gate F"). A cell is a raw car at a track on one tyre; it needs three dry days. **No fixed limit in bar and no levels of pace**; with nothing given, the real run beside the simulation is given nothing either (another single day's own lap time and heat), with the logged entry built without the day as the ceiling. Per-tyre heat always goes through the fold model's own shares. The count is about three groups, so read the distances, the planted controls and the simulation against the car's other layouts; do not add measures to enlarge it. A heat 5 % off, another car's parameters and a lap time 1 % slow are seen; **a car with 0.85 of the power is not, in either form**, so do not quote this gate as a check of the car's power. Rules for whoever touches it:
  - **The calculator as it is today is reported by the same measure** (`pressure_gate.report_current`): its fallback at a cell without logged laps, and its own entry with the day's date left out at a cell it has logged.
  - **A fold is a pooled car at a track with every one of its sessions left out**, scored or not, any condition (`pressure_gate.cell_sessions`); it is fitted once and kept in `workspace/lapsim/cache/pressure_folds/`, keyed by the sessions left out, the dataset's files and the bytes of the fit's source and of the loaders it reads the timeseries through (`pressure_gate._FIT_SOURCES`: add a module there when the fit starts to depend on it), so a change to the fit refits and a change to the scoring does not. Always `write_artifacts=False`: the gate writes nothing under `data/`.
  - **Every heat is of the fold's own shares**: `holdout.shares_of(model)` on the fold's model, never `production_shares(root)` inside a fold. A logged lap is binned once (`heat_gate.sensor_lap_bins`, `tyres_frame_lap_bins`) and split per fold; a simulated lap is split from the table's exported bins (`PaceTable.laps_export`, `lapsim/export.py`); the frame factor is read under the fold's shares from the car's laps at its other layouts and is not a stored number (a refit moves it by up to 1.2 %).
  - **A heat source is the entry it would write** (`pressure.Entry`), placed in a copy of the fold's model (`pressure.place`) and read by `validate._calculator_lap_inputs`. `validate._evaluate_fold` is `_fit_fold` + `_prepare_fold_laps` + `_score_fold_laps` and takes `model=` and `lap_inputs_fn=`; a change there has to leave the standing holdout bit for bit (the gate's first check does it on every fold).
  - **The figure is the recommended cold pressure at flying lap 5 against the day's own, with another day beside it; no TPMS pressure is in it.** Pressure against the TPMS (S2) is in the report and never ranks: the day's own heat scaled down by 5 % scores better against it in three of five cells.
  - **The pairing was fixed before the simulation was scored and is not to be moved to make a cell pass** (what a day, another day and a cell are is in `pressure_gate.py` and docs §2.12 "Gate F"). **Two arms are compared on the stints both have** (`pressure_gate.attain`): the simulation has no entry for a day whose kind of source has no frame factor at the car's other layouts, and a yardstick over more stints than the arm beside it is not the same rows.
  - **A day is driven on a track with no lap of its own date in it** (`pressure_gate.donor_track`), and a track from another class exists only where the donors have three days and thirty laps (Tsukuba and Fuji, and Motegi, whose cell has two days); elsewhere only the car is unseen and the cell is tallied apart.
  - **A simulated entry must mean what a logged one means** (the cell's median flying lap and median heat), **so it supplies its lap time from the fed use, per raw car** (`car_gate.fed_use`: the use of a session's median flying lap, median over sessions and then layouts; it is below the typical use, which is a best-lap pace). Never read it off the pooled FJ entry, and never prefill a simulated lap time at the typical use.
  - **A simulated entry's curve is the table's knots** (the ports read any number of nodes linearly, which stays close to the table read log-log; nine nodes on a logged curve's grid do not).
  - **Reported beside, in the same report, and nothing rests on one**: the wet and damp cells (the dry table read at the wet lap time against a run of the *same* wet day), the chronological first visit (a fit of what was logged before a car first ran a track), the pooled simulated entry (its cost is the pooled lap time).
  - **What of the cell the simulated side still sees**: the track's pit exit (`meta.pit` is the median over every car's out-laps, the held-out car's among them) and the own track's reference line, bank and grade.
  - #260's changes to `predict.py` are not in F (#208).
- **The pressure model's heat is in the tyres' frame, so that no frame factor exists** (#376; the default; `lapsim/tyres_frame.py`; docs §2.12 "Heat in the tyres' frame"). Every session's heat input is rebuilt from its GPS course laid on the committed track, so that the fit, its logged entries and a simulated lap meet with a factor of 1 and no IMU-or-GPS verdict is read by any heat (the verdict is kept beside as the label `sensor_source`, for reports and the pairing by kind of source). `heat_frame` is the frame in force (`tyres` outside any `heat_frame.using(...)`; a `heat_frame=None` argument means it), and the fit, `tire-predict-holdout`, `tire-build-warmup-table` and `tire-lapsim check-pressure-holdout` default to it; `--heat-frame sensor` / `using("sensor")` is the sensor verdict's series, kept for comparison, and **only there does a frame factor exist**. The model records `heat_input.frame` (absent: `sensor`) and `heat_input.frame_fallbacks`; `attach_lap_heat` reads the frame from the model, but `pressure.day_entry`, `logged_entry` and `heat_gate.sensor_lap_bins` read the frame in force, so wrap a scoring script in `using(frame_of(model))` (`holdout_rows` refuses a fold whose frame is not the one in force). The other lap-sim gates read heat in the frame of the committed `tire_model.json` (`heat_frame.model_frame`). A layout with no committed track (today `motegi_east`, `fuji_short`, `suzuka_west`, `minami`) is the ground frame, bank and grade 0, with a warning and the layout listed in `frame_fallbacks`; a session with no layout or no GPS geometry is left out of the fit and listed the same way; a dataset with no sessions table is a `HeatFrameError`. Never compare a tyres'-frame fold with a sensor-frame one through a frame factor: the factor does not exist in that frame.
- **Simulated entries: how they are made, placed and read** (docs §2.12 "The cutover"; schema in `workspace/lapsim/committees_2026-11/cutover/schema.md` §1–§9). `lapsim export-entries` (`lapsim/sim_export.py`) commits the simulated laps as `data/lapsim/exports/<raw_car>__<layout>.json` + `index.json` (per raw car and committed track, the pace table of the raw car's latest powertrain as the heat chain bins it, with the raw car's fed use, made as the holdout's `served` arm makes a cell with nothing held out, with GSI's attribution) and, in the same run, the car models they are made from as `data/lapsim/cars/<car>.json` + `index.json` (`sim_export.car_json`; one per car, a family: the KK-F-V2 is the KK-F's; committed so that a retrain shows as a diff of the cars' parameters). Nothing reads the car models yet; gate C2's `workspace/lapsim/cars/` are that gate's own and are not these. `tire_model/sim_entries.place_simulated` places the export where `tire_model.json` is written (`build_warmup_table(write_artifacts=True)`), never in a fold's fit (`pressure_gate.fold_model` refuses one that carries simulated rows), and only in the tyres' frame: each export split through the fit's own shares, read at the fed use in the dry; a wet or damp cell only where the model has a logged lap time of exactly that condition, the dry table read at it, else no row (a dry pace must not be a wet prefill); the out-lap the car's logged one wherever the chain reaches it at the track, else the simulated one. **A simulated row sits beside the logged ones and answers only its own exact condition** (`predict._entry_row`: at the exact step raw sim → raw logged → pooled sim → pooled logged, by `source`, absent meaning logged; every condition fallback and every averaged step reads logged rows only), so every cell the simulation does not serve reads exactly what it read before, and `place_simulated` refuses to write if one moved (`logged_cells_moved`). The FJ raw cars' rows go in #383's raw tables (the pooled FJ rows stay logged, for a saved FJ); the Inferno 86's in the pooled ones. The artifact records `simulation` and `entry_coverage` (from `predict._answering_rows`). **The arm scored is the arm shipped**: `lapsim/served.py` (`serve_cell`, `ServeRules`) places both, and `check-pressure-holdout`'s `served` arm calls it on each fold (`--served-steps` scores the committee's rules and the steps to the shipping ones beside it in one run). `sim_entries.SIM_CONDITIONS` is dry, damp and wet; a model in the sensor's frame gets no simulated row. Never write simulated rows into a fold model, never replace a logged row with a simulated one, and never let a fallback or an average read a simulated row.
- **Segment D's gates on logged laps take gate C3's form** (#206). D2 (the wet) and D3 (lap-mean lateral heat simulated over logged, and the same for right turns minus left) are scored as an attainment: the number with a logged lap beside it (another day's; for D2 the same wet day's), at P75, P90 and P95 of pace, a cell passing when the simulated lap is no further from the logged lap than that logged lap is. The fixed limits written in #206 are not what passes. The unit tests of gate D1 (closed forms, the reference ovals, parity with production's heat) keep their tolerances: they are not a match to reality.
- **A further term is held to the committee's test** (docs §2.12 C7): the rule written before the run and its value read from the logs; day folds and layout folds; a gain above zero in 95 % of day resamples, or its own statistic named beforehand where the count cannot decide; a 40 m blur of the trace moved 4 m earlier (a placebo worth 10 cells on the old default) beaten, and no gain from blurring the candidate's own traces; planted wrong cars still 10 and 20 cells below; heat at an unseen layout no worse; nothing indexed by layout, corner or node, nothing lent by another car.
- **A gate is re-measured, not assumed.** A failed check is fixed or recorded with its cause in §2.12 before the next piece; a threshold the measurements show was wrong is re-baselined on the issue with the original quoted.

## Code Style & Conventions

- **Formatter:** Black, 100-char line length, target py312
- **Type checker:** mypy (check_untyped_defs=true, disallow_untyped_defs=false)
- **Docstrings:** NumPy-style with Parameters/Returns/Raises/Examples sections
- **Type hints:** Use `from __future__ import annotations`, PEP 604 unions (`X | None`), `TYPE_CHECKING` blocks for import-only types
- **Data handling:** Prefer PyArrow tables and `pyarrow.compute` (pc) operations for filtering/transforms over pandas. Convert to pandas/numpy only for analysis steps that require it.
- **Channel names:** Passed as dictionaries (`channel_names["throttle"]` -> `"PPS"`) to support different AIM telemetry formats. Use `_validate_channel_names()` for validation. When adding new channel keys to `DEFAULT_CHANNEL_NAMES` in `profiles.py`, also add the corresponding entries to each vehicle profile in `src/motorsports_data_notebook/data/builtin_profiles.yaml` (channel names vary per vehicle/logger).
- **Vehicle profiles:** Resolve with `profiles.get_profile_for_log(log)` (logger ID + vehicle name), not by logger ID alone — the KK-SII, the KK-F and the KK-F-V2 (the KK-F with a new intake, from 2026-11-13; its profile is a copy of the KK-F's) share SW4 logger 8401203 and are told apart by the Race Studio vehicle name (`Vehicle` metadata in .xrk, file-name token `CMD_<Vehicle>_…` for .xrz). `logger_map` entries may be a profile id or `{default, by_vehicle}`; a logger lent between cars (6520348: the KK-F in 2026-06/07 under `kk_f_dl`, and the 718 Cayman) has `by_vehicle` only, so another car on it gets no profile instead of the wrong one. The tire ETL resolves the same way (`tire_etl.extract.session_channel_names`, #254). The suspension analysis uses the **pot/wheel** motion ratio only (pot travel / wheel travel, dividing the logged shock pot channel); every profile stores a `shock_calibration` block (`wheel_per_sensor`, `damper_per_sensor` per axle, fitted with `scripts/fit_shock_calibration.py`) from which `motion_ratios` derive as `1 / wheel_per_sensor`; `damper_per_wheel` is stored as a directly fitted slope for other modeling, never recomputed as a ratio of slopes.
- **Visualization:** All notebook visualizations use Plotly. Use `show_fig()` for environment-aware display (handles JupyterLite vs standard Jupyter).
- **Tests:** pytest with `pytest-cov`. Use mock `MockLogFile` dataclass objects for isolation. Float comparisons with `pytest.approx`. Test classes named `TestClassName`.

## Architecture Notes

### Data Flow
1. Load file (XRK/XRZ) via `widgets.load_session()` -> LogFile with derived channels
2. Extract laps via `channels.get_best_lap()` / `get_top_laps()`
3. Detect corners via `corners.identify_corners()` (GPS -> local XY -> curvature -> corners)
4. Detect zones via `zones.detect_zones_averaged()` (braking/acceleration across multiple laps)
5. Create segments via `zones.create_track_segments()` (combine corners + zones)
6. Compute stats via `zones.compute_segment_stats()` (per-lap metrics)
7. Visualize via `visualization.*` functions

### Key Design Decisions
- **libxrk 0.5.0 method chaining:** Use `log.filter_by_lap(n).select_channels([...]).resample_to_channel(ref).channels` for efficient lap filtering and channel alignment
- **Single-lap functions receive pre-filtered LogFile:** Functions like `get_corner_data()` and `analyze_suspension_velocity()` expect the caller to filter via `log.filter_by_lap(n)`
- **Multi-lap functions filter internally:** Functions like `detect_zones_averaged()` and `compute_segment_stats()` loop over laps and call `log.filter_by_lap()` internally
- **Grid-based zone averaging:** `zones.average_zones_across_laps()` uses a uniform grid with voting across laps rather than point-by-point comparison
- **GPS smoothing:** Rolling averages on position (15 pts) and curvature (30 pts) to reduce GPS noise
- **Time-based accel zone merging:** Merges acceleration zones separated by short time gaps (gear changes)

## CI/CD

GitHub Actions workflows:
- **ci.yml** — Runs on all pushes/PRs to `master`: lint, typecheck, tests, coverage upload
- **deploy-preview.yml** — On push to `master`: builds the JupyterLite site, deploys to preview
- **deploy-release.yml** — On GitHub Release: same build, deploys to production

## Branches

- **master** — Main branch, target for PRs
- Development branches are feature-specific
- **pr-screenshots** — Orphan branch holding the images shown in PR descriptions (see PR Screenshots). Never merged; do not delete or force-push it

## PR Screenshots

A PR that introduces a major user-visible feature shows a screenshot of the feature in use. The images are not committed in the feature diff: they live on the orphan branch `pr-screenshots` (no shared history with `master`), and the PR description links to them.

1. **Capture at the feature's commit**, not the tip of the stack, so the image shows what that diff delivers (`sl goto` the commit, run the app or its render tests, keep the image outside the repo).
2. **Publish** with `scripts/pr_screenshots.py`, which adds the files under `PREFIX/` in one commit on `pr-screenshots` through the GitHub API (the working copy is not touched; the branch is created as a root commit on first use) and prints a Markdown image line per file:
   ```bash
   uv run python scripts/pr_screenshots.py --prefix desktop_app_cs \
     "Suspension tab: wheel-velocity histograms per corner=/path/to/suspension.png"
   ```
   Each argument is `FILE` or `CAPTION=FILE`; use one prefix per app or area.
3. **Paste the printed lines into the commit message**, above the trailers, under a `Screenshot:` line. `sl pr submit` rebuilds the PR description from the commit message on every submit, so an image added only to the PR body is lost on the next submit.
4. **Check the PR shows it.** Once PRs are linked as a GitHub stack (`gh stack link`), GitHub rejects Sapling's description update ("Cannot change the base branch because the pull request is part of a stack"), so after re-submitting such a stack copy the changed commit message into the PR yourself: `gh pr edit <num> -R OWNER/REPO --body-file <file>`.

The links are pinned to the publishing commit (`raw.githubusercontent.com/OWNER/REPO/<commit>/PREFIX/file.png`), so re-publishing a file under the same name never changes what an older PR shows, and they keep working after the PR's own branch is deleted.

## Notebook Internationalization

### Directory Structure

Notebooks are organized by language under `workspace_template/`:
```
workspace_template/
├── data/           # Shared sample data files (.xrz)
├── en/             # English notebooks (source of truth)
└── ja/             # Japanese translations
```

### Translation Workflow

English notebooks in `en/` are the source of truth. When English notebooks change:

1. **Identify changes**: Compare the modified English notebook with its Japanese counterpart
2. **Update Japanese version**: Translate only the changed content:
   - Markdown cells (headers, explanations, bullet points, tables)
   - Code comments (lines starting with `#`)
   - Print statements and f-string user-facing text
   - Plot titles and axis labels
3. **Do NOT translate**:
   - Variable/function/class names
   - Channel names (`GPS Latitude`, `BrakePress`, `PPS`, etc.)
   - File paths
   - Python keywords
   - DataFrame column names used in code (keep English for code compatibility)

### Translation Glossary

Consistent terminology mapping for motorsports and technical terms:

| English | Japanese | Notes |
|---------|----------|-------|
| lap | ラップ | |
| lap time | ラップタイム | |
| best lap | ベストラップ | |
| top laps / fastest laps | 上位ラップ | Plural, not single fastest |
| corner | コーナー | |
| apex | エイペックス | Keep katakana |
| braking zone | ブレーキングゾーン | |
| acceleration zone | 加速ゾーン | |
| throttle | スロットル | |
| brake pressure | ブレーキ圧 | |
| steering | ステアリング | |
| suspension | サスペンション | |
| damper | ダンパー | |
| shock pot | ショックポット | |
| bump (compression) | バンプ（圧縮） | |
| rebound (extension) | リバウンド（伸長） | |
| motion ratio | モーションレシオ | |
| spring rate | スプリングレート | |
| camber | キャンバー | |
| tire temperature | タイヤ温度 | |
| lateral G | 横G | |
| inline G / longitudinal G | 縦G | |
| throttle acceptance | アクセル踏み込み点 | Include English/katakana reference: (英語: Throttle Acceptance / スロットルアクセプタンス) |
| consistency | 一貫性 | |
| deviation | 偏差 | |
| standard deviation | 標準偏差 | |
| histogram | ヒストグラム | |
| heatmap | ヒートマップ | |
| overlay | オーバーレイ | |
| segment | セグメント | |
| channel | チャンネル | |
| upload | アップロード | |
| widget | ウィジェット | |
| timebase | 時間軸 | Data alignment reference |
| friction (suspension) | 摩擦 | Use native Japanese, not フリクション |

### User Correction Workflow

When users provide translation corrections:

1. **Update the glossary** above if the correction affects a standard term
2. **Apply the correction** to all Japanese notebooks consistently
3. **Document the change** in commit message with rationale

Example correction flow:
- User says: "スロットル開度 is more natural than スロットル for throttle position"
- Update glossary: `throttle (position)` → `スロットル開度`
- Search and replace in all `ja/*.ipynb` files
- Commit: "Update throttle translation to スロットル開度 per user feedback"
