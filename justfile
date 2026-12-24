# Linting and formatting
format:
    uv run black src/ tests/ scripts/ inferno-driving-coach/src/

lint:
    uv run black --check src/ tests/ scripts/ inferno-driving-coach/src/

typecheck:
    #!/usr/bin/env bash
    set -uo pipefail
    uv run mypy src/ scripts/
    rc1=$?
    cd inferno-driving-coach && uv run mypy src/
    rc2=$?
    exit $(( rc1 > rc2 ? rc1 : rc2 ))

format-notebooks:
    uv run nbqa black workspace_template/en/ workspace_template/ja/

lint-notebooks:
    uv run nbqa black --check workspace_template/en/ workspace_template/ja/

typecheck-notebooks:
    uv run nbqa mypy workspace_template/en/ workspace_template/ja/

# Testing, in as many processes as the machine has cores, 16 at most. PYTEST_ADDOPTS, where it is
# set, says how instead, as CI's does: `PYTEST_ADDOPTS="-n 0" just test` runs one test at a time.
test:
    PYTEST_ADDOPTS="${PYTEST_ADDOPTS:--n auto --maxprocesses=16 --dist=worksteal}" uv run pytest tests/ --cov=motorsports_data_notebook --cov-report=term-missing --cov-report=html:coverage_html

# Run static checks
check-static: lint typecheck lint-notebooks typecheck-notebooks

# Run all checks
check: check-static test

# Workspace management
clean:
    rm -rf workspace/* && mkdir -p workspace/en workspace/ja workspace/data && cp workspace_template/en/*.ipynb workspace/en/ && cp workspace_template/ja/*.ipynb workspace/ja/ && cp workspace_template/data/*.xrz workspace/data/

# AIM files are routinely 10-90 MB; Tornado's default websocket limit (10 MiB)
# silently drops larger uploads from the file picker, so raise it.
# use_redirect_file is off so Jupyter opens the http URL directly: under WSL,
# xdg-open routes URLs to wslview (the Windows browser) but hands the default
# redirect .html file to whatever claims text/html locally (an editor, say).
run:
    uv run jupyter lab workspace/ --ServerApp.use_redirect_file=False \
        --ServerApp.tornado_settings='{"websocket_max_message_size": 268435456}'

run-clean: clean run

# Tire ETL pipeline — extract per-sample telemetry into data/tire_dataset/
tire-etl *ARGS:
    uv run python -m motorsports_data_notebook.tire_etl.cli extract {{ARGS}}

telemetry-add CHANNEL *ARGS:
    uv run --extra tire-etl python -m motorsports_data_notebook.tire_etl.added_channels {{CHANNEL}} {{ARGS}}

# One `claude -p` (Sonnet) call per track day over the run-notes .txt files
# and the sessions' RaceStudio "Long Comment"s: matches notes to sessions,
# extracts cold pressures / tire compound / track condition. Cached per day
# in data/tire_dataset/session_notes/; rebuilds notes_matches.parquet.
tire-notes *ARGS:
    uv run python -m motorsports_data_notebook.tire_etl.cli enrich-notes {{ARGS}}

# Review sessions whose track/laps were reconciled from GPS (wrong dash variant,
# missing track token, re-split laps) or are still unresolved
tire-track-audit *ARGS:
    uv run python -m motorsports_data_notebook.tire_etl.cli audit-tracks {{ARGS}}

# Compare the working-copy manifest with a committed revision by file group
# (added / removed / regrouped / changed sessions); `--base REV` defaults to `.`
tire-manifest-diff *ARGS:
    uv run python -m motorsports_data_notebook.tire_etl.cli manifest-diff {{ARGS}}

# Per-session IMU-vs-GPS verdicts (accel_source / gyro_source) with the
# regression numbers and the A2 gate; --recheck recomputes with current thresholds
tire-kinematics-audit *ARGS:
    uv run python -m motorsports_data_notebook.tire_etl.cli kinematics-audit {{ARGS}}

# Fetch historical weather for sessions (Open-Meteo hourly archive)
tire-weather *ARGS:
    uv run python -m motorsports_data_notebook.tire_etl.cli enrich-weather {{ARGS}}

# Fetch JMA AMeDAS 10-minute observations at each circuit's nearest station,
# for every track day and the two days before; complete days are never refetched
tire-amedas *ARGS:
    uv run python -m motorsports_data_notebook.tire_etl.cli enrich-amedas {{ARGS}}

# Ad-hoc SQL query over the dataset via DuckDB
tire-query SQL *ARGS:
    uv run python -m motorsports_data_notebook.tire_etl.cli query "{{SQL}}" {{ARGS}}

# Run all phases in order (full refresh)
tire-refresh: tire-etl tire-notes tire-weather tire-amedas

# Write the cleaned laps table (training-side masking + tire_usable) to a
# parquet file for ad-hoc queries; prints the path (`--out PATH` to choose it)
tire-clean-laps *ARGS:
    uv run python -m motorsports_data_notebook.tire_model.cli clean-laps {{ARGS}}

# Detect candidate broken TPMS sensors (low-variance channels) for human review
tire-sensor-audit *ARGS:
    uv run python -m motorsports_data_notebook.tire_model.cli audit-sensors {{ARGS}}

# Fit the energy-balance tire warmup model from the committed dataset
tire-build-warmup-table *ARGS:
    uv run python -m motorsports_data_notebook.tire_model.cli build-warmup-table {{ARGS}}

# Predict per-corner cold pressures (see `tire-predict --help`)
tire-predict *ARGS:
    uv run python -m motorsports_data_notebook.tire_model.cli predict {{ARGS}}

# Per-corner MAE report vs. notes-recorded cold pressures (uses production model)
tire-predict-validate *ARGS:
    uv run python -m motorsports_data_notebook.tire_model.cli validate {{ARGS}}

# Within-session check of the simulated-lap pace model (observed vs simulated fast-lap heat)
tire-pace-check *ARGS:
    uv run python -m motorsports_data_notebook.tire_model.cli pace-check {{ARGS}}

# Diagnose the thermal fit with logged entries or measured lap inputs
tire-predict-holdout *ARGS:
    uv run python -m motorsports_data_notebook.tire_model.cli holdout {{ARGS}}

# Lap simulation gates (#202): `just tire-lapsim check-geometry` (B1),
# `check-driven-line` (B2), `check-track-holdout` (B3), `check-frame` (C0),
# `check-envelope-samples` (C1), `maneuver-windows` (C1's rules as one table, 2.5 minutes), `check-car-fit` (C2), `check-car-holdout` (C3), `check-heat-chain` and
# `check-pace-table` (D1), `check-wet` (D2); each under two minutes, C3 about seven;
# `survey-fuji` (#251: Fuji GP from the prefecture's LiDAR; the first run fetches 2.1 GB);
# `survey-okayama` (#558: Okayama and its pit lane from the Okayama iBox photo and GSI's heights;
# about 1 GB);
# `check-pressure` (F: the first run refits the pressure model seventeen times, about
# twenty minutes; later runs read the fits from workspace/lapsim/cache/pressure_folds/).
# `check-pressure-holdout`: the standing holdout of the shipped model (MAE over folds of
# held-out sessions, each session's cell read as the calculators read it), folds side by side.
# Reports, caches and gate C2's car JSON go to workspace/lapsim/; the driven lines are committed
# in data/lapsim/driven_lines/, and `export-entries` writes the
# committed export and the car models it is made from (data/lapsim/exports/, data/lapsim/cars/).
tire-lapsim *ARGS:
    uv run python -m motorsports_data_notebook.tire_model.lapsim.cli {{ARGS}}

# Gate F and the standing holdout of the shipped model with its variants, in order
# (docs/calculator_evaluation.md says what each measures). The first run fits about fifty
# folds of the pressure model (an hour or so); later runs read them from
# workspace/lapsim/cache/pressure_folds/. Reports: workspace/lapsim/reports/F*.md
tire-sim-compare:
    #!/usr/bin/env bash
    set -euo pipefail
    run() { uv run python -m motorsports_data_notebook.tire_model.lapsim.cli "$@" > /dev/null; }
    run check-pressure                                   # F: a track the car has not run, and beside
    run check-pressure-holdout                           # FH: the shipped model's holdout, MAE over folds
    run check-pressure-holdout --split KK-F KK-F-V2      # FHS: the KK-F fitted apart
    run compare-pressure-holdouts --a "" --b __split-KK-F+KK-F-V2  # FHC: pooled against split
    run pressure-pace-margins                            # FHM: what a holdout by pace asks for
    for f in 0.25 0.5 0.8 0.9; do
        run check-pressure-holdout --fastest "$f"        # FHP: a lap time under the training pace
        # each fraction its own report, FHP_pressure_holdout_pace__fast<percent>.md
    done
    ls -1 workspace/lapsim/reports/F*.md

# Run the tire pressure calculator web app tests (parity vs. Python fixture)
tire-web-test:
    node --test 'tire_pressure_calculator/web/tests/*.test.mjs'

# Serve the tire pressure calculator web app locally
tire-web-serve:
    @echo "Open http://localhost:8080/tire_pressure_calculator/web/"
    python3 -m http.server 8080

# C# desktop analyzer (desktop_app_cs/) — see desktop_app_cs/PLAN.md
cs-build:
    cd desktop_app_cs && dotnet build InfernoAnalyzer.slnx

cs-test:
    cd desktop_app_cs && dotnet test Tests/InfernoAnalyzer.Tests.csproj

# The same tests compiled with NativeAOT and run as a native executable, the mode the app ships in
# (linux-x64; requires clang, zlib1g-dev and `just cs-native`). CI does this on Windows and Linux.
cs-test-aot *ARGS:
    cd desktop_app_cs && dotnet publish Tests/InfernoAnalyzer.Tests.csproj -c Release -r linux-x64 \
        && Tests/bin/Release/net11.0/linux-x64/publish/InfernoAnalyzer.Tests -noColor {{ARGS}}

cs-format:
    cd desktop_app_cs && dotnet format InfernoAnalyzer.slnx

# Run the app (optional: a session file to load as Session A, or a fixture JSON for the Time/Distance demo)
cs-run FILE="":
    #!/usr/bin/env bash
    set -euo pipefail
    file="{{FILE}}"
    if [ -n "$file" ]; then file="$(realpath "$file")"; fi
    cd desktop_app_cs && dotnet run --project App/InfernoAnalyzer.App.csproj -- ${file:+"$file"}

# Regenerate App/fixtures/laps.json from the sample session (two fastest laps, speed timebase)
cs-fixture *ARGS:
    uv run python desktop_app_cs/tools/extract_fixture.py \
        "workspace_template/data/CMD_Inferno 86_Fuji GP Sh_Generic testing_a_2248.xrz" {{ARGS}}

# Build the libxrk/libibt FFI libraries for this machine (needs cargo); add RIDS="--rids linux-x64 win-x64" for cross builds
cs-native *ARGS:
    python3 desktop_app_cs/tools/build_native.py {{ARGS}}

# Python-parity fixture for the C# session loader (Tests/Fixtures/session_86.json; Rust backend, as the C# port binds).
# The oracle is the libxrk / libibt the project installs: uv.lock pins them, and build_native.py builds the FFI
# libraries from those same releases. For an iRacing sample pass the .ibt and
# --out desktop_app_cs/Tests/Fixtures/session_ibt.json.
cs-session-fixture *ARGS:
    LIBXRK_BACKEND=rust uv run python desktop_app_cs/tools/extract_session_fixture.py {{ARGS}}

# Python-parity fixture for one C# analysis kernel, e.g. `just cs-kernel-fixture corners` (Tests/Fixtures/<module>_86.json)
cs-kernel-fixture MODULE:
    LIBXRK_BACKEND=rust uv run python desktop_app_cs/tools/extract_kernel_fixture.py --module {{MODULE}}

# Python-parity fixture for the C# profiles loader (Tests/Fixtures/profiles.json)
cs-profiles-fixture:
    uv run python desktop_app_cs/tools/extract_profiles_fixture.py

# High-density stress fixture: every top lap on the 500 Hz shock-pot timebase (~0.8 M points/channel)
cs-fixture-dense:
    uv run python desktop_app_cs/tools/extract_fixture.py \
        "workspace_template/data/CMD_Inferno 86_Fuji GP Sh_Generic testing_a_2248.xrz" \
        --top 20 --timebase LF_Shock_Pot --out desktop_app_cs/App/fixtures/laps_dense.json

# Windows exe cross-compiled from Linux for a quick look: one file (trimmed, JIT, its native libraries
# bundled and unpacked by .NET at start-up). The release build is CI's NativeAOT one (cross-OS
# NativeAOT is not supported).
cs-publish-win:
    cd desktop_app_cs && dotnet publish App/InfernoAnalyzer.App.csproj -c Release -r win-x64 --self-contained \
        -p:PublishAot=false -p:PublishTrimmed=true -p:TrimMode=full \
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

# Linux NativeAOT binary, one file: the parsers linked in, the graphics libraries embedded and unpacked
# to a cache folder at start-up (requires clang, zlib1g-dev and `just cs-native`)
cs-publish-linux:
    cd desktop_app_cs && dotnet publish App/InfernoAnalyzer.App.csproj -c Release -r linux-x64 --self-contained \
        -p:InfernoSelfExtract=true

# Cloud server (cloud/) — the first deploy, issue #449
cloud-build:
    cd cloud && dotnet build InfernoCloud.slnx

# Every cloud test, in CI's shards side by side, each on a throwaway PostgreSQL 18 of its own (needs
# initdb and pg_ctl). As many run at once as there are processors, or INFERNO_TEST_JOBS.
cloud-test: cloud-build
    cloud/Tests/run-suite.sh

# Run the recovery checks on a private PostgreSQL instance.
cloud-recovery-e2e:
    #!/usr/bin/env bash
    set -euo pipefail
    scratch="$(mktemp -d)"
    cp cloud/Tests/postgres.sh "$scratch/"
    trap '"$scratch/postgres.sh" stop; rm -f "$scratch/postgres.sh"; rmdir "$scratch"' EXIT
    unset INFERNO_ENVIRONMENT INFERNO_SECURITY_LEDGER INFERNO_VAULT_LEDGER INFERNO_TEST_POSTGRES_DATA
    unset INFERNO_RECOVERY_SOURCE_DATABASE INFERNO_RECOVERY_TARGET_DATABASE INFERNO_RECOVERY_VAULT_TOKEN
    unset DATABASE_INSTANCE DATABASE_HOST DATABASE_PORT DATABASE_NAME DATABASE_USER
    export INFERNO_TEST_POSTGRES_PORT="${INFERNO_TEST_POSTGRES_PORT:-54528}"
    INFERNO_TEST_POSTGRES="$("$scratch/postgres.sh" start)"
    export INFERNO_TEST_POSTGRES
    filter='FullyQualifiedName~.SecurityPolicyTests.'
    filter+='|FullyQualifiedName~.StatementCheckTests.'
    filter+='|FullyQualifiedName~.SecurityCaptureTests.'
    filter+='|FullyQualifiedName~.SecurityLedgerTests.'
    filter+='|FullyQualifiedName~.RecoveryEndToEndTests.'
    filter+='|FullyQualifiedName~.RecoveryEvidenceTests.'
    filter+='|FullyQualifiedName~.RecoveryReplayTests.'
    (cd cloud && dotnet test Tests --filter "$filter" -- RunConfiguration.TreatNoTestsAsError=true)

# The committed snapshot of the schema and of the statements (cloud/Snapshot; #443 K10.4, K10.5), written
# afresh: the schema of a database migrated from empty on a throwaway PostgreSQL (as cloud-test starts
# one), and every statement of the build as that database describes it. SnapshotTests fails while either
# file differs from what this writes; commit them with the change that moved them.
cloud-snapshot:
    #!/usr/bin/env bash
    set -euo pipefail
    run="$(mktemp -d /tmp/cloud-snapshot.XXXXXX)"
    export INFERNO_TEST_POSTGRES_DATA="$run/postgres"
    trap 'cloud/Tests/postgres.sh stop; rm -rf "$run"' EXIT
    INFERNO_TEST_POSTGRES="$(cloud/Tests/postgres.sh start)"
    export INFERNO_TEST_POSTGRES
    (cd cloud && INFERNO_WRITE_SNAPSHOT=1 dotnet run --project Tests -- -class InfernoCloud.Tests.SnapshotTests)

# The additive gate (cloud/deploy/github/additive.sh) at a desk: the working copy's snapshot of the
# schema set beside a revision's (master by default), with that revision's migration files, as a pull
# request's is beside its base. Run `just cloud-snapshot` first if a migration file changed.
cloud-additive REV="master":
    #!/usr/bin/env bash
    set -euo pipefail
    base="$(mktemp -d)"
    trap 'rm -rf "$base"' EXIT
    sl cat -r {{quote(REV)}} -o "$base/%p" cloud/Snapshot/schema.txt 'glob:cloud/Schema/migrations/*.sql'
    cloud/deploy/github/additive.sh . {{quote(REV)}}="$base"

cloud-format:
    cd cloud && dotnet format InfernoCloud.slnx

# The pages' scripts, the sign-in host's and the web app's, outside a browser (node --test;
# build-cloud.yml runs the same).
cloud-pages-test:
    node --test cloud/Tests/pages/common.test.mjs cloud/Tests/pages/invitation.test.mjs cloud/Tests/pages/recovery.test.mjs cloud/Tests/pages/account.test.mjs cloud/Tests/pages/sign-in.test.mjs cloud/Tests/pages/members.test.mjs cloud/Tests/pages/app.test.mjs cloud/Tests/pages/master.test.mjs

# The reference check on the programs as published (cloud/Check; #443 K10.4): only the data layer
# refers to the database's driver. The image's own build runs the same check (cloud/Dockerfile).
cloud-check-references:
    #!/usr/bin/env bash
    set -euo pipefail
    published="$(mktemp -d)"
    trap 'rm -rf "$published"' EXIT
    cd cloud
    for program in Server SignIn Schema Jobs Master; do
        dotnet publish "$program/InfernoCloud.$program.csproj" -c Release -o "$published/$program" > /dev/null
    done
    dotnet run --project Check/InfernoCloud.Check.csproj -c Release -- Check/shipped.txt "$published"/*

# Run the web server at a desk (INFERNO_ENVIRONMENT=local, which exists in a Debug build only, as `dotnet run`
# builds): the main site's pages (cloud/web) and the web app's API on http://localhost:8080, beside the sign-in
# service of cloud-run-signin on 8081. Its database is the one DATABASE_HOST, DATABASE_PORT, DATABASE_NAME and
# DATABASE_USER name, or else the throwaway one cloud-run-signin started (start that first: this one starts
# none), signed in to as the web server's login.
cloud-run:
    #!/usr/bin/env bash
    set -euo pipefail
    cd cloud
    if [ -z "${DATABASE_HOST:-}" ]; then
        export DATABASE_HOST=127.0.0.1 DATABASE_PORT="${INFERNO_TEST_POSTGRES_PORT:-24518}" \
            DATABASE_NAME=inferno_test DATABASE_USER=server@example.iam
    fi
    INFERNO_ENVIRONMENT=local INFERNO_RAW_BUCKET=inferno-racing-staging-raw INFERNO_PAGES="$PWD/web" PORT=8080 \
        dotnet run --project Server/InfernoCloud.Server.csproj

# Run the sign-in service at a desk (INFERNO_ENVIRONMENT=local, which exists in a Debug build only, as
# `dotnet run` builds; the image is published in Release): its pages and its API on http://localhost:8081.
# Its database is the one DATABASE_HOST, DATABASE_PORT, DATABASE_NAME and DATABASE_USER name, or else
# the tests' throwaway PostgreSQL, started and deployed afresh (empty) and stopped when the service stops.
cloud-run-signin:
    #!/usr/bin/env bash
    set -euo pipefail
    cd cloud
    if [ -z "${DATABASE_HOST:-}" ]; then
        INFERNO_TEST_POSTGRES="$(Tests/postgres.sh start)"
        trap 'Tests/postgres.sh stop' EXIT
        export INFERNO_TEST_POSTGRES
        dotnet run --project Tests -- -class InfernoCloud.Tests.LocalRunTests
        export DATABASE_HOST=127.0.0.1 DATABASE_NAME=inferno_test DATABASE_USER=signin@example.iam
        DATABASE_PORT="$(sed -n 's/.*Port=\([0-9]*\).*/\1/p' <<<"$INFERNO_TEST_POSTGRES")"
        export DATABASE_PORT
    fi
    INFERNO_ENVIRONMENT=local INFERNO_RAW_BUCKET=inferno-racing-staging-raw INFERNO_PAGES="$PWD/signin_web" PORT=8081 \
        dotnet run --project SignIn/InfernoCloud.SignIn.csproj

# The test tool (infra/README.md), on staging or with --local first at a desk: new-team NAME, sign-in ADDRESS, acceptance.
[positional-arguments]
cloud-test-tool *ARGS:
    @dotnet run --project cloud/TestTool -- "$@"

# Make a team in the database of a desk's cloud-run-signin (running in another terminal); the desk
# prints the owner's invitation, whose link opens cloud-run's page (running in a third) in a browser
# on this machine.
cloud-local-make-team TEAM OWNER ADDRESS *TEST:
    #!/usr/bin/env bash
    set -euo pipefail
    cd cloud
    # The defaults are the throwaway server's (cloud/Tests/postgres.sh), as cloud-run-signin deploys it.
    INFERNO_ENVIRONMENT=local DATABASE_HOST="${DATABASE_HOST:-127.0.0.1}" \
        DATABASE_PORT="${DATABASE_PORT:-${INFERNO_TEST_POSTGRES_PORT:-24518}}" \
        DATABASE_NAME="${DATABASE_NAME:-inferno_test}" DATABASE_USER="${DATABASE_USER:-signin@example.iam}" \
        dotnet run --project SignIn/InfernoCloud.SignIn.csproj -- make-team {{quote(TEAM)}} {{quote(OWNER)}} {{quote(ADDRESS)}} {{TEST}}

# OpenTofu's formatting, validity and plan tests for all environments (reads no state), and the deploy scripts.
# Needs tofu and shellcheck on the PATH; CI runs the same checks (build-cloud.yml), with ShellCheck 0.12.0,
# and says so where the desk's ShellCheck is another version.
cloud-infra-check:
    #!/usr/bin/env bash
    set -euo pipefail
    tofu fmt -check -recursive -diff infra/
    for root in envs/staging envs/production envs/staging-vault envs/vault; do
        tofu -chdir="infra/$root" init -backend=false -input=false -lockfile=readonly > /dev/null
        tofu -chdir="infra/$root" validate
        tofu -chdir="infra/$root" test
    done
    uv run --no-project python infra/modules/vault/tests/workflows.py
    shellcheck_version="$(shellcheck --version | sed -n 's/^version: //p')"
    if [ "$shellcheck_version" != 0.12.0 ]; then
        echo "cloud-infra-check: ShellCheck here is $shellcheck_version; CI runs 0.12.0 (build-cloud.yml), which may warn otherwise" >&2
    fi
    shellcheck -x infra/bootstrap/*.sh cloud/deploy/steps/*.sh cloud/deploy/github/*.sh cloud/deploy/tests/*.sh cloud/Tests/*.sh
    infra/bootstrap/frame_test.sh
    infra/bootstrap/support_reader_test.sh
    infra/bootstrap/owner_alerts_test.sh
    infra/bootstrap/master_access_test.sh
    infra/bootstrap/make_team_test.sh
    infra/bootstrap/support_person_test.sh
    infra/bootstrap/break_glass_test.sh
    infra/bootstrap/prove_mail_test.sh
    infra/bootstrap/mail_key_test.sh
    infra/bootstrap/trigger_rights_test.sh
    cloud/deploy/tests/deploy_test.sh
    cloud/deploy/tests/no_edit_test.sh
    cloud/deploy/tests/additive_test.sh

# Wheel building
build-wheel:
    #!/usr/bin/env bash
    set -euo pipefail
    uv build --wheel
    mkdir -p pypi
    rm -f pypi/motorsports_data_notebook-*.whl
    cp dist/motorsports_data_notebook-*.whl pypi/

# JupyterLite site building
# libxrk and libibt wasm wheels are resolved from PyPI by micropip at
# %pip-install time (both publish pyemscripten wheels); the only locally
# hosted wheel is the project's own (build-wheel), since
# motorsports-data-notebook is not published to PyPI.
_clean-lite-artifacts:
    rm -rf .lite_contents dist

_prepare-lite-contents:
    #!/usr/bin/env bash
    set -euo pipefail
    mkdir -p .lite_contents/en .lite_contents/ja .lite_contents/data
    cp workspace_template/data/*.xrz .lite_contents/data/
    VERSION=$(uv run python -c "import tomllib; print(tomllib.load(open('pyproject.toml','rb'))['project']['version'])")
    for nb in workspace_template/en/*.ipynb; do
        name=$(basename "$nb" .ipynb)
        cp "$nb" ".lite_contents/en/${name}_v${VERSION}.ipynb"
    done
    for nb in workspace_template/ja/*.ipynb; do
        name=$(basename "$nb" .ipynb)
        cp "$nb" ".lite_contents/ja/${name}_v${VERSION}.ipynb"
    done

_execute-lite-notebooks:
    cd .lite_contents && uv run python ../scripts/execute_notebooks.py

_build-lite-site:
    #!/usr/bin/env bash
    set -euo pipefail
    rm -rf dist .jupyterlite.doit.db
    uv run jupyter lite build --contents .lite_contents --output-dir dist
    rm -rf .lite_contents

serve-lite:
    uv run jupyter lite serve --output-dir dist

_prepare-and-execute-lite: _prepare-lite-contents _execute-lite-notebooks

# Sequential on purpose: just's [parallel] has an ETXTBSY race spawning
# shebang recipes, and build-wheel takes seconds — notebook execution is
# the long pole either way.
build-lite-full: _clean-lite-artifacts build-wheel _prepare-and-execute-lite _build-lite-site

build-and-serve-lite: build-lite-full serve-lite

# Cleanup
clean-build:
    rm -rf pypi/ dist/
