#!/usr/bin/env bash
# Tests purge_up_to.sh against a stand-in for gcloud: what it asks of the job, that it prints what
# the run printed once, waiting for its last line, and that production and a figure out of range
# are refused before anything is asked. The stand-in logs are the job runner's own lines
# (cloud/Jobs/Program.cs). Stand-ins prove what the script asks for, not that Cloud Run then does it.
#
#   infra/bootstrap/purge_up_to_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
ROOT="$(cd "$HERE/../.." && pwd)"
readonly ROOT
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly DONE="run: done."
failures=0

expect() {
  local what="$1"
  shift
  if "$@"; then
    echo "ok    $what"
  else
    echo "FAIL  $what"
    sed 's/^/        /' "$work/out"
    failures=$((failures + 1))
  fi
}

# The commands the script and the stand-ins need, and nothing else.
mkdir -p "$work/system" "$work/bin"
for tool in awk bash cat grep head mktemp rm sed tr; do
  ln -s "$(command -v "$tool")" "$work/system/$tool"
done

# gcloud: an execute names the execution jobs-q4m8z on its output and says more on its error
# stream, as gcloud does, or with $EXECUTE_FAILS fails; the execution has ended as $OUTCOME says
# (succeeded, failed, or running, which never ends); the run's log is $work/log, or nothing while
# $LOG_LATE says so, or its first line alone at the first read with $LOG_PARTIAL.
cat > "$work/bin/gcloud" <<'STUB'
#!/usr/bin/env bash
printf 'gcloud %s\n' "$*" >> "$CALLS"
case "$1 $2 $3" in
  "run jobs execute")
    if [[ -n "${EXECUTE_FAILS:-}" ]]; then
      echo "ERROR: (gcloud.run.jobs.execute) PERMISSION_DENIED: cannot run with arguments" >&2
      exit 1
    fi
    echo "Creating execution..." >&2
    echo "jobs-q4m8z"
    echo "Execution [jobs-q4m8z] has successfully started running." >&2
    ;;
  "run jobs executions")
    case "${OUTCOME:-succeeded}" in
      succeeded) printf '1\t\t\n' ;;
      failed) printf '\t1\t\n' ;;
      running) printf '\t\t\n' ;;
    esac
    ;;
esac
if [[ "$1 $2" == "logging read" && -z "${LOG_LATE:-}" ]]; then
  if [[ -n "${LOG_PARTIAL:-}" && ! -e "$LOG.read" ]]; then
    : > "$LOG.read"
    head -n 1 "$LOG"
  else
    cat "$LOG"
  fi
fi
STUB
# Time passes a minute at each look and no wait is real, so that a wait that cannot end ends.
cat > "$work/bin/date" <<'STUB'
#!/usr/bin/env bash
now="$(cat "$CLOCK" 2>/dev/null || echo 0)"
echo $((now + 60)) > "$CLOCK"
echo "$now"
STUB
printf '#!/usr/bin/env bash\n' > "$work/bin/sleep"
chmod +x "$work/bin/"*

# run ARGUMENT...: the script, with what it printed in $work/out.
run() {
  : > "$work/calls"
  rm -f "$work/clock" "$work/log.read"
  CALLS="$work/calls" LOG="$work/log" CLOCK="$work/clock" PATH="$work/bin:$work/system" \
    "$HERE/purge_up_to.sh" "$@" > "$work/out" 2>&1
}

called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
not() { ! "$@"; }
# said_once TEXT: the output holds the text on exactly one line.
said_once() { [[ "$(grep --count --fixed-strings -- "$1" "$work/out")" -eq 1 ]]; }

# The run's log as the job runner writes it when it lets eight teams through.
purged() {
  printf '%s\n' \
    "run: commit 0123456789abcdef0123456789abcdef01234567." \
    "sweep: ceremonies: 0 deleted, none left" \
    "purge: teams: 8 purged, 0 found kept, 0 given up, 0 failed" \
    "$DONE" > "$work/log"
}

purged
expect "staging: runs" run staging 8
expect "staging: executes the job jobs on staging's project, not waiting on it" \
  called "gcloud run jobs execute jobs --project=inferno-racing-staging --region=asia-northeast1 --async --format=value(metadata.name) --args="
expect "staging: the job's command, then the figure" called "--args=jobs/InfernoCloud.Jobs.dll,run,--purge-up-to=8"
expect "staging: reads the execution's result from the execution" \
  called "gcloud run jobs executions describe jobs-q4m8z --project=inferno-racing-staging --region=asia-northeast1"
expect "staging: reads that execution's log" called 'labels."run.googleapis.com/execution_name"="jobs-q4m8z"'
expect "staging: prints what the purge did, once" said_once "purge: teams: 8 purged"
expect "staging: and the run's last line, once" said_once "$DONE"
expect "staging: says the execution succeeded" said "inferno-racing-staging: jobs: execution jobs-q4m8z succeeded"
expect "staging: does not show what gcloud says beside the execution's name" not said "has successfully started running"

# The command the script gives the job is the one the run gives it.
command_of="$(cd "$ROOT" && ENVIRONMENT=staging COMMIT=test bash -c '. cloud/deploy/steps/lib.sh && command_of jobs')"
expect "the job's command is lib.sh's command_of jobs" called "--args=${command_of},--purge-up-to=8"

# The run's usage is the one the script hands its figure to.
expect "the job runner takes --purge-up-to=N" grep --quiet --fixed-strings -- '"--purge-up-to="' "$ROOT/cloud/Jobs/Program.cs"

printf '%s\n' "purge: teams: 0 purged, 0 found kept, 0 given up, 1 failed; failed: the ledger's entry: Storage answered 403 to the entry's upload" \
  "run failed: the sweep or the purge did not finish; the next run takes what is left." > "$work/log"
OUTCOME=failed expect "a run that failed: fails" not run staging 8
expect "a run that failed: prints the run's lines" said "purge: teams: 0 purged, 0 found kept, 0 given up, 1 failed"
expect "a run that failed: the log's last line was found" not said "the run's log has no last line yet"
expect "a run that failed: says the execution did not succeed" \
  said "jobs: execution jobs-q4m8z did not succeed (succeeded, failed, cancelled: 0 1 0)"

purged
EXECUTE_FAILS=yes expect "a job that cannot be started: fails" not run staging 8
expect "a job that cannot be started: says what gcloud said" said "PERMISSION_DENIED"
expect "a job that cannot be started: waits on nothing" not called "executions describe"

OUTCOME=running expect "an execution that does not end: fails" not run staging 8
expect "an execution that does not end: says so" said "execution jobs-q4m8z has not ended"
expect "an execution that does not end: reads no log" not called "logging read"

purged
LOG_PARTIAL=yes expect "a log that has its first line but not yet its last: runs" run staging 8
expect "a log that has its first line but not yet its last: waits for it and prints it once" said_once "$DONE"
expect "a log that has its first line but not yet its last: read it again" \
  test "$(grep --count "gcloud logging read" "$work/calls")" -eq 2

LOG_LATE=yes expect "a log that has no last line: the execution's result still decides" run staging 8
expect "a log that has no last line: says so" said "the run's log has no last line yet"

expect "production: refused" not run production 8
expect "production: says nothing of production is touched" said "production: refused: production's switch (#434) is off"
expect "production: asks nothing of Google Cloud" not called "gcloud"

for figure in 0 101 -3 08 1.5 "8,--other" "" "ten"; do
  expect "the figure '${figure}': refused" not run staging "$figure"
  expect "the figure '${figure}': asks nothing of Google Cloud" not called "gcloud"
done
expect "100: runs" run staging 100
expect "1: runs" run staging 1

expect "one argument: refused" not run staging
expect "one argument: shows the usage" said "infra/bootstrap/purge_up_to.sh staging|production N"
expect "one argument: asks nothing of Google Cloud" not called "gcloud"
expect "an environment that is not one: refused" not run elsewhere 8
expect "an environment that is not one: asks nothing of Google Cloud" not called "gcloud"

if [[ "$failures" -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
