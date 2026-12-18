#!/usr/bin/env bash
# Tests support_person.sh against a stand-in for gcloud: what it asks of the job for each of add,
# remove and list, that it prints what the job printed once, waiting for its last line, and never
# the address, and that production and anything it cannot hand on are refused before anything is
# asked. The stand-in logs are the command's own lines (cloud/SignIn/SupportPersonCommand.cs).
# Stand-ins prove what the script asks for, not that Cloud Run then does it.
#
#   infra/bootstrap/support_person_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
ROOT="$(cd "$HERE/../.." && pwd)"
readonly ROOT
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly ADDRESS="sam@example.com"
readonly ID="0193a1b2-0000-7000-8000-000000000005"
readonly SEPARATOR=$'\x1f'
readonly ADDED="support-person: done: added ${ID} (\"Sam, of Inferno Racing\") to the support list."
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

# gcloud: an execute names the execution support-person-q4m8z on its output and says more on its
# error stream, as gcloud does, or with $EXECUTE_FAILS fails saying the address back, as an error
# of the API's might; the execution has ended as $OUTCOME says (succeeded, failed, or running,
# which never ends); the job's log is $work/log, or its first line alone at the first read with
# $LOG_PARTIAL.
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
    echo "support-person-q4m8z"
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
    "$HERE/support_person.sh" "$@" > "$work/out" 2>&1
}

called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
not() { ! "$@"; }
said_once() { [[ "$(grep --count --fixed-strings -- "$1" "$work/out")" -eq 1 ]]; }
never_said() { not grep --quiet --fixed-strings --ignore-case -- "$1" "$work/out"; }

printf '%s\n' "$ADDED" > "$work/log"
expect "add: runs" run staging add "$ADDRESS" "Sam, of Inferno Racing"
expect "add: executes the job support-person on staging's project, not waiting on it" \
  called "gcloud run jobs execute support-person --project=inferno-racing-staging --region=asia-northeast1 --async --format=value(metadata.name) --args="
expect "add: the job's command, then add, the address and the name, a comma kept inside the name" \
  called "--args=^${SEPARATOR}^signin/InfernoCloud.SignIn.dll${SEPARATOR}support-person${SEPARATOR}add${SEPARATOR}${ADDRESS}${SEPARATOR}Sam, of Inferno Racing"
expect "add: reads that execution's log" called 'labels."run.googleapis.com/execution_name"="support-person-q4m8z"'
expect "add: prints the job's last line, once" said_once "$ADDED"
expect "add: says the execution succeeded" said "inferno-racing-staging: support-person: execution support-person-q4m8z succeeded"
expect "add: never prints the address" never_said "$ADDRESS"

# The command the script gives the job is the one the run gives it.
command_of="$(cd "$ROOT" && ENVIRONMENT=staging COMMIT=test bash -c '. cloud/deploy/steps/lib.sh && command_of support-person')"
expect "the job's command is lib.sh's command_of support-person" \
  called "--args=^${SEPARATOR}^${command_of//,/$SEPARATOR}${SEPARATOR}add"

printf '%s\n' "support-person: done: took ${ID} (\"Sam\") off the support list, and ended 2 support memberships in 2 teams, with 1 sign-ins, 0 passes and 0 codes there." > "$work/log"
expect "remove: runs" run staging remove "$ID"
expect "remove: the job's command, then remove and the id" \
  called "--args=^${SEPARATOR}^signin/InfernoCloud.SignIn.dll${SEPARATOR}support-person${SEPARATOR}remove${SEPARATOR}${ID}"
expect "remove: prints what was ended" said "ended 2 support memberships in 2 teams"

printf '%s\n' "support-person: ${ID} \"Sam\", added 2026-12-16 09:00 UTC, on the list" "support-person: done: 1 rows on the support list." > "$work/log"
LOG_PARTIAL=yes expect "list: runs" run staging list
expect "list: the job's command, then list alone" \
  called "--args=^${SEPARATOR}^signin/InfernoCloud.SignIn.dll${SEPARATOR}support-person${SEPARATOR}list"
expect "list: waits for the last line, then prints every row once" said_once "support-person: ${ID} \"Sam\", added"
expect "list: and the last line" said "support-person: done: 1 rows on the support list."
expect "list: read the log again" test "$(grep --count "gcloud logging read" "$work/calls")" -eq 2

printf '%s\n' "an error that quotes ${ADDRESS} and SAM@Example.com" "support-person: refused: no account has that address, verified. Nothing is changed." > "$work/log"
OUTCOME=failed expect "a refusal of the job's: fails" not run staging add "Sam@EXAMPLE.com" "Sam"
expect "a refusal: prints the job's refusal" said "support-person: refused: no account has that address, verified."
expect "a refusal: shown without the address" said "an error that quotes the address and the address"
expect "a refusal: says the execution did not succeed" \
  said "support-person: execution support-person-q4m8z did not succeed (succeeded, failed, cancelled: 0 1 0)"
expect "a refusal: never prints the address" never_said "$ADDRESS"

EXECUTE_FAILS="$ADDRESS" expect "a job that cannot be started: fails" not run staging add "$ADDRESS" "Sam"
expect "a job that cannot be started: says what gcloud said, without the address" said "cannot run with arguments [the address]"
expect "a job that cannot be started: waits on nothing" not called "executions describe"

OUTCOME=running expect "an execution that does not end: fails" not run staging list
expect "an execution that does not end: says so" said "execution support-person-q4m8z has not ended"

expect "production: refused" not run production add "$ADDRESS" "Sam"
expect "production: says nothing of production is touched" said "production: refused: production's switch (#434) is off"
expect "production: asks nothing of Google Cloud" not called "gcloud"
expect "production: never prints the address" never_said "$ADDRESS"

expect "an argument with a control character: refused" not run staging add "$ADDRESS" $'Sam\nBeta'
expect "an argument with a control character: says so" said "refused: an argument holds a control character"
expect "an argument with a control character: asks nothing of Google Cloud" not called "gcloud"

for wrong in "add $ADDRESS" "remove" "remove $ID more" "list more" "grant $ID" ""; do
  # shellcheck disable=SC2086
  expect "'${wrong}': refused with the usage" not run staging $wrong
  expect "'${wrong}': shows the usage" said "infra/bootstrap/support_person.sh staging|production add ADDRESS"
  expect "'${wrong}': asks nothing of Google Cloud" not called "gcloud"
done
expect "an environment that is not one: refused" not run elsewhere list
expect "an environment that is not one: asks nothing of Google Cloud" not called "gcloud"

if [[ "$failures" -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
