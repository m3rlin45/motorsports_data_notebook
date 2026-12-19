#!/usr/bin/env bash
# Tests delete_team.sh against a stand-in for gcloud: what it asks of the job for mark and restore,
# that it prints what the job printed once, waiting for its last line, and that production and
# anything it cannot hand on are refused before anything is asked. The stand-in logs are the
# command's own lines (cloud/SignIn/DeleteTeamCommand.cs). Stand-ins prove what the script asks
# for, not that Cloud Run then does it.
#
#   infra/bootstrap/delete_team_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
ROOT="$(cd "$HERE/../.." && pwd)"
readonly ROOT
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly TEAM="0193a1b2-0000-7000-8000-0000000000e1"
readonly ATTEMPT="0193a1b2-0000-7000-8000-0000000000a7"
readonly NAME="Alpha, Racing"
readonly SEPARATOR=$'\x1f'
readonly MARKED="delete-team: done: marked team ${TEAM} (\"${NAME}\") for deletion at 2026-12-18 09:00:00 UTC; it is purged after 2027-01-01 09:00:00 UTC unless restored. Nobody is mailed: the team has no member. The log's entry: team-delete/${TEAM}-mark-${ATTEMPT}.json."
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

# gcloud: an execute names the execution delete-team-q4m8z on its output and says more on its error
# stream, as gcloud does, or with $EXECUTE_FAILS fails saying it back, as an error of the API's
# might; the execution has ended as $OUTCOME says (succeeded, failed, or running, which never
# ends); the job's log is $work/log, or its first line alone at the first read with $LOG_PARTIAL.
cat > "$work/bin/gcloud" <<'STUB'
#!/usr/bin/env bash
printf 'gcloud %s\n' "$*" >> "$CALLS"
case "$1 $2 $3" in
  "run jobs execute")
    if [[ -n "${EXECUTE_FAILS:-}" ]]; then
      echo "ERROR: (gcloud.run.jobs.execute) PERMISSION_DENIED: cannot run with arguments [$EXECUTE_FAILS]" >&2
      exit 1
    fi
    echo "Creating execution..." >&2
    echo "delete-team-q4m8z"
    ;;
  "run jobs executions")
    case "${OUTCOME:-succeeded}" in
      succeeded) printf '1\t\t\n' ;;
      failed) printf '\t1\t\n' ;;
      running) printf '\t\t\n' ;;
    esac
    ;;
esac
if [[ "$1 $2" == "logging read" ]]; then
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
    "$HERE/delete_team.sh" "$@" > "$work/out" 2>&1
}

called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
not() { ! "$@"; }
said_once() { [[ "$(grep --count --fixed-strings -- "$1" "$work/out")" -eq 1 ]]; }
never_said() { not grep --quiet --fixed-strings -- "$1" "$work/out"; }

printf '%s\n' "$MARKED" > "$work/log"
LOG_PARTIAL=yes expect "mark: runs" run staging mark "$TEAM" "$NAME"
expect "mark: executes the job delete-team on staging's project, not waiting on it" \
  called "gcloud run jobs execute delete-team --project=inferno-racing-staging --region=asia-northeast1 --async --format=value(metadata.name) --args="
expect "mark: the job's command, then mark, the team and its name, a comma kept inside it" \
  called "--args=^${SEPARATOR}^signin/InfernoCloud.SignIn.dll${SEPARATOR}delete-team${SEPARATOR}mark${SEPARATOR}${TEAM}${SEPARATOR}${NAME}"
expect "mark: reads that execution's log" called 'labels."run.googleapis.com/execution_name"="delete-team-q4m8z"'
expect "mark: prints the job's last line, once" said_once "$MARKED"
expect "mark: says the execution succeeded" said "inferno-racing-staging: delete-team: execution delete-team-q4m8z succeeded"

# The command the script gives the job is the one the run gives it.
command_of="$(cd "$ROOT" && ENVIRONMENT=staging COMMIT=test bash -c '. cloud/deploy/steps/lib.sh && command_of delete-team')"
expect "the job's command is lib.sh's command_of delete-team" \
  called "--args=^${SEPARATOR}^${command_of//,/$SEPARATOR}${SEPARATOR}mark"

printf '%s\n' "delete-team: done: restored team ${TEAM} (\"${NAME}\"), marked at 2026-12-18 09:00:00 UTC. Nobody is mailed: the team has no member. The log's entry: team-delete/${TEAM}-restore-${ATTEMPT}.json." > "$work/log"
expect "restore: runs" run staging restore "$TEAM"
expect "restore: the job's command, then restore and the team" \
  called "--args=^${SEPARATOR}^signin/InfernoCloud.SignIn.dll${SEPARATOR}delete-team${SEPARATOR}restore${SEPARATOR}${TEAM}"
expect "restore: prints what was restored" said "restored team ${TEAM}"

printf '%s\n' "delete-team: refused: the team has an owner, who alone deletes it. Nothing is changed." > "$work/log"
OUTCOME=failed expect "a refusal of the job's: fails" not run staging mark "$TEAM" "$NAME"
expect "a refusal: prints the job's refusal" said "delete-team: refused: the team has an owner, who alone deletes it."
expect "a refusal: says the execution did not succeed" \
  said "delete-team: execution delete-team-q4m8z did not succeed (succeeded, failed, cancelled: 0 1 0)"

EXECUTE_FAILS="the job" expect "a job that cannot be started: fails" not run staging mark "$TEAM" "$NAME"
expect "a job that cannot be started: says what gcloud said" said "cannot run with arguments [the job]"
expect "a job that cannot be started: waits on nothing" not called "executions describe"

OUTCOME=running expect "an execution that does not end: fails" not run staging restore "$TEAM"
expect "an execution that does not end: says so" said "execution delete-team-q4m8z has not ended"

expect "production: refused" not run production mark "$TEAM" "$NAME"
expect "production: says nothing of production is touched" said "production: refused: production's switch (#434) is off"
expect "production: asks nothing of Google Cloud" not called "gcloud"

expect "an argument with a control character: refused" not run staging mark "$TEAM" $'Alpha\nRacing'
expect "an argument with a control character: says so" said "refused: an argument holds a control character"
expect "an argument with a control character: asks nothing of Google Cloud" not called "gcloud"

for wrong in "mark $TEAM" "mark" "restore" "restore $TEAM Alpha" "mark $TEAM Alpha more" "purge-now $TEAM Alpha" "make $TEAM" ""; do
  # shellcheck disable=SC2086
  expect "'${wrong}': refused with the usage" not run staging $wrong
  expect "'${wrong}': shows the usage" said "infra/bootstrap/delete_team.sh staging|production mark TEAM \"NAME\" | restore TEAM"
  expect "'${wrong}': asks nothing of Google Cloud" not called "gcloud"
done
expect "an environment that is not one: refused" not run elsewhere restore "$TEAM"
expect "an environment that is not one: asks nothing of Google Cloud" not called "gcloud"

if [[ "$failures" -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
