#!/usr/bin/env bash
# Tests break_glass.sh against a stand-in for gcloud: what it asks of the job for open and end,
# that it prints what the job printed once, waiting for its last line, and never the reason, and
# that production and anything it cannot hand on are refused before anything is asked. The
# stand-in logs are the command's own lines (cloud/SignIn/BreakGlassCommand.cs). Stand-ins prove
# what the script asks for, not that Cloud Run then does it.
#
#   infra/bootstrap/break_glass_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
ROOT="$(cd "$HERE/../.." && pwd)"
readonly ROOT
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly TEAM="0193a1b2-0000-7000-8000-0000000000e1"
readonly PERSON="0193a1b2-0000-7000-8000-000000000005"
readonly MEMBERSHIP="0193a1b2-0000-7000-8000-0000000000c9"
readonly REASON="Looking into a report of abuse, from the team's owner"
readonly SEPARATOR=$'\x1f'
readonly OPENED="break-glass: done: opened team ${TEAM} (\"Alpha\") to ${PERSON} (\"Sam\") as membership ${MEMBERSHIP}, until 2026-12-18 09:00 UTC; mailed 2 owners and admins; the operator's log keeps break-glass/${MEMBERSHIP}-opening.json."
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

# gcloud: an execute names the execution break-glass-q4m8z on its output and says more on its error
# stream, as gcloud does, or with $EXECUTE_FAILS fails saying the reason back, as an error of the
# API's might; the execution has ended as $OUTCOME says (succeeded, failed, or running, which never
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
    echo "break-glass-q4m8z"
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
    "$HERE/break_glass.sh" "$@" > "$work/out" 2>&1
}

called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
not() { ! "$@"; }
said_once() { [[ "$(grep --count --fixed-strings -- "$1" "$work/out")" -eq 1 ]]; }
never_said() { not grep --quiet --fixed-strings -- "$1" "$work/out"; }

printf '%s\n' "$OPENED" > "$work/log"
LOG_PARTIAL=yes expect "open: runs" run staging open "$TEAM" "$PERSON" 24 "$REASON"
expect "open: executes the job break-glass on staging's project, not waiting on it" \
  called "gcloud run jobs execute break-glass --project=inferno-racing-staging --region=asia-northeast1 --async --format=value(metadata.name) --args="
expect "open: the job's command, then open, the team, the person, the hours and the reason, a comma kept inside it" \
  called "--args=^${SEPARATOR}^signin/InfernoCloud.SignIn.dll${SEPARATOR}break-glass${SEPARATOR}open${SEPARATOR}${TEAM}${SEPARATOR}${PERSON}${SEPARATOR}24${SEPARATOR}${REASON}"
expect "open: reads that execution's log" called 'labels."run.googleapis.com/execution_name"="break-glass-q4m8z"'
expect "open: prints the job's last line, once" said_once "$OPENED"
expect "open: says the execution succeeded" said "inferno-racing-staging: break-glass: execution break-glass-q4m8z succeeded"
expect "open: never prints the reason" never_said "$REASON"

# The command the script gives the job is the one the run gives it.
command_of="$(cd "$ROOT" && ENVIRONMENT=staging COMMIT=test bash -c '. cloud/deploy/steps/lib.sh && command_of break-glass')"
expect "the job's command is lib.sh's command_of break-glass" \
  called "--args=^${SEPARATOR}^${command_of//,/$SEPARATOR}${SEPARATOR}open"

printf '%s\n' "break-glass: done: ended membership ${MEMBERSHIP} of ${PERSON} in team ${TEAM} (\"Alpha\"), with 1 sign-ins, 0 passes and 0 codes there; the operator's log keeps break-glass/${MEMBERSHIP}-ending-0193a1b2-0000-7000-8000-0000000000e1.json." > "$work/log"
expect "end: runs" run staging end "$TEAM" "$PERSON"
expect "end: the job's command, then end, the team and the person" \
  called "--args=^${SEPARATOR}^signin/InfernoCloud.SignIn.dll${SEPARATOR}break-glass${SEPARATOR}end${SEPARATOR}${TEAM}${SEPARATOR}${PERSON}"
expect "end: prints what was ended" said "ended membership ${MEMBERSHIP}"

printf '%s\n' "break-glass: refused: the support account has a membership of the team that is no ended support membership. Nothing is made." > "$work/log"
OUTCOME=failed expect "a refusal of the job's: fails" not run staging open "$TEAM" "$PERSON" 24 "$REASON"
expect "a refusal: prints the job's refusal" said "break-glass: refused: the support account has a membership of the team"
expect "a refusal: says the execution did not succeed" \
  said "break-glass: execution break-glass-q4m8z did not succeed (succeeded, failed, cancelled: 0 1 0)"

EXECUTE_FAILS="$REASON" expect "a job that cannot be started: fails" not run staging open "$TEAM" "$PERSON" 24 "$REASON"
expect "a job that cannot be started: says what gcloud said, without the reason" said "cannot run with arguments [the reason]"
expect "a job that cannot be started: never prints the reason" never_said "$REASON"
expect "a job that cannot be started: waits on nothing" not called "executions describe"

OUTCOME=running expect "an execution that does not end: fails" not run staging end "$TEAM" "$PERSON"
expect "an execution that does not end: says so" said "execution break-glass-q4m8z has not ended"

expect "production: refused" not run production open "$TEAM" "$PERSON" 24 "$REASON"
expect "production: says nothing of production is touched" said "production: refused: production's switch (#434) is off"
expect "production: asks nothing of Google Cloud" not called "gcloud"

expect "an argument with a control character: refused" not run staging open "$TEAM" "$PERSON" 24 $'Looking into\na report'
expect "an argument with a control character: says so" said "refused: an argument holds a control character"
expect "an argument with a control character: asks nothing of Google Cloud" not called "gcloud"

for wrong in "open $TEAM $PERSON 24" "open $TEAM $PERSON" "end $TEAM" "end $TEAM $PERSON more" "list" ""; do
  # shellcheck disable=SC2086
  expect "'${wrong}': refused with the usage" not run staging $wrong
  expect "'${wrong}': shows the usage" said "infra/bootstrap/break_glass.sh staging|production open TEAM SUPPORT-PERSON-ID HOURS"
  expect "'${wrong}': asks nothing of Google Cloud" not called "gcloud"
done
expect "an environment that is not one: refused" not run elsewhere end "$TEAM" "$PERSON"
expect "an environment that is not one: asks nothing of Google Cloud" not called "gcloud"

if [[ "$failures" -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
