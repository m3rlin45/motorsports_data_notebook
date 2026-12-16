#!/usr/bin/env bash
# Tests make_team.sh against a stand-in for gcloud: what it asks of the job, that it prints what the
# job printed once, waiting for its last line, and never the owner's address, and that production
# and anything it cannot hand on are refused before anything is asked. The stand-in logs are the
# command's own lines (cloud/SignIn/MakeTeamCommand.cs), which hold no link. Stand-ins prove what
# the script asks for, not that Cloud Run then does it.
#
#   infra/bootstrap/make_team_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
ROOT="$(cd "$HERE/../.." && pwd)"
readonly ROOT
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly ADDRESS="ada@example.com"
readonly SEPARATOR=$'\x1f'
readonly MAILED="make-team: mailed the owner's invitation to the owner's address; the mail service's id of the message: 49a3999c-0ce1-4ea6-ab68-afcd6dc2e794."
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

# gcloud: an execute names the execution make-team-x7k2p on its output and says more on its error
# stream, as gcloud does, or with $EXECUTE_FAILS fails saying the address back, as an error of the
# API's might; the execution has ended as $OUTCOME says (succeeded, failed, or running, which never
# ends); the job's log is $work/log, or nothing while $LOG_LATE says so, or its first line alone at
# the first read with $LOG_PARTIAL.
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
    echo "make-team-x7k2p"
    echo "Execution [make-team-x7k2p] has successfully started running." >&2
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
    "$HERE/make_team.sh" "$@" > "$work/out" 2>&1
}

called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
not() { ! "$@"; }
# said_once TEXT: the output holds the text on exactly one line.
said_once() { [[ "$(grep --count --fixed-strings -- "$1" "$work/out")" -eq 1 ]]; }
# never_said TEXT: the output holds the text in no case.
never_said() { not grep --quiet --fixed-strings --ignore-case -- "$1" "$work/out"; }

# The job's log as the command writes it when it makes the team and mails the invitation.
made() {
  printf '%s\n' \
    "make-team: made team 0193a1b2-0000-7000-8000-000000000001 (\"Alpha Racing, Inc.\"), its owner's person 0193a1b2-0000-7000-8000-000000000002 (\"Ada Owner\") and the owner's invitation 0193a1b2-0000-7000-8000-000000000003, which can be accepted until 2026-12-17 12:00 UTC." \
    "$MAILED" > "$work/log"
}

made
expect "staging: runs" run staging "Alpha Racing, Inc." "Ada Owner" "$ADDRESS"
expect "staging: executes the job make-team on staging's project, not waiting on it" \
  called "gcloud run jobs execute make-team --project=inferno-racing-staging --region=asia-northeast1 --async --format=value(metadata.name) --args="
expect "staging: the job's command, then the team, the owner and the address, a comma kept inside a name" \
  called "--args=^${SEPARATOR}^signin/InfernoCloud.SignIn.dll${SEPARATOR}make-team${SEPARATOR}Alpha Racing, Inc.${SEPARATOR}Ada Owner${SEPARATOR}${ADDRESS}"
expect "staging: reads the execution's result from the execution" \
  called "gcloud run jobs executions describe make-team-x7k2p --project=inferno-racing-staging --region=asia-northeast1"
expect "staging: reads that execution's log" \
  called 'labels."run.googleapis.com/execution_name"="make-team-x7k2p"'
expect "staging: prints that the invitation was mailed, once" said_once "$MAILED"
expect "staging: and what was made" said "make-team: made team 0193a1b2-0000-7000-8000-000000000001"
expect "staging: says the execution succeeded" said "inferno-racing-staging: make-team: execution make-team-x7k2p succeeded"
expect "staging: never prints the address" never_said "$ADDRESS"
expect "staging: does not show what gcloud says beside the execution's name" not said "has successfully started running"

# The command the script gives the job is the one the run gives it.
command_of="$(cd "$ROOT" && ENVIRONMENT=staging COMMIT=test bash -c '. cloud/deploy/steps/lib.sh && command_of make-team')"
expect "the job's command is lib.sh's command_of make-team" \
  called "--args=^${SEPARATOR}^${command_of//,/$SEPARATOR}${SEPARATOR}Alpha Racing, Inc."

printf '%s\n' "make-team: refused: this environment keeps no mail key (MAIL_KEY_SECRET), so the owner's invitation cannot be mailed. Nothing is made." > "$work/log"
OUTCOME=failed expect "a refusal of the job's: fails" not run staging "Alpha" "Ada Owner" "$ADDRESS"
expect "a refusal: prints the job's refusal" said "make-team: refused: this environment keeps no mail key"
expect "a refusal: says the execution did not succeed" \
  said "make-team: execution make-team-x7k2p did not succeed (succeeded, failed, cancelled: 0 1 0)"
expect "a refusal: never prints the address" never_said "$ADDRESS"

# Whatever the job's log holds, the address is not printed, in any case.
printf '%s\n' "an error that quotes ${ADDRESS} and ADA@Example.com" "make-team: failed: the database refused" > "$work/log"
OUTCOME=failed expect "a log that quotes the address: fails" not run staging "Alpha" "Ada Owner" "Ada@EXAMPLE.com"
expect "a log that quotes the address: shown without it" said "an error that quotes the owner's address and the owner's address"
expect "a log that quotes the address: never prints it" never_said "$ADDRESS"

made
EXECUTE_FAILS="$ADDRESS" expect "a job that cannot be started: fails" not run staging "Alpha" "Ada Owner" "$ADDRESS"
expect "a job that cannot be started: says what gcloud said, without the address" \
  said "cannot run with arguments [the owner's address]"
expect "a job that cannot be started: never prints the address" never_said "$ADDRESS"
expect "a job that cannot be started: waits on nothing" not called "executions describe"

OUTCOME=running expect "an execution that does not end: fails" not run staging "Alpha" "Ada Owner" "$ADDRESS"
expect "an execution that does not end: says so" said "execution make-team-x7k2p has not ended"
expect "an execution that does not end: reads no log" not called "logging read"

made
LOG_PARTIAL=yes expect "a log that has the line made but not yet the line mailed: runs" run staging "Alpha" "Ada Owner" "$ADDRESS"
expect "a log that has the line made but not yet the line mailed: waits for it and prints it once" said_once "$MAILED"
expect "a log that has the line made but not yet the line mailed: read it again" \
  test "$(grep --count "gcloud logging read" "$work/calls")" -eq 2

# A send that failed, or a run cancelled after its send, ends the job's log in one line, which is
# waited for and printed.
printf '%s\n' "make-team: failed: the owner's invitation was not mailed (mail: the message cannot be said to be sent: Resend answered 403, refusing the key for the sender's domain). Nothing is made." > "$work/log"
OUTCOME=failed expect "a send that failed: fails" not run staging "Alpha" "Ada Owner" "$ADDRESS"
expect "a send that failed: prints the job's line" said "make-team: failed: the owner's invitation was not mailed"
expect "a send that failed: the log's last line was found" not said "the job's log has no last line yet"
printf '%s\n' "make-team: cancelled after the owner's invitation was mailed (the mail service's id of the message: 49a3999c-0ce1-4ea6-ab68-afcd6dc2e794). Nothing is made, and the link the owner was mailed opens nothing; it cannot be sent again, since only its token's hash was kept. Run make-team again." > "$work/log"
OUTCOME=failed expect "a run cancelled after its send: fails" not run staging "Alpha" "Ada Owner" "$ADDRESS"
expect "a run cancelled after its send: prints the job's line" said "make-team: cancelled after the owner's invitation was mailed"
expect "a run cancelled after its send: the log's last line was found" not said "the job's log has no last line yet"

LOG_LATE=yes expect "a log that has no last line: the execution's result still decides" run staging "Alpha" "Ada Owner" "$ADDRESS"
expect "a log that has no last line: says so" said "the job's log has no last line yet"

expect "production: refused" not run production "Alpha" "Ada Owner" "$ADDRESS"
expect "production: says nothing of production is touched" said "production: refused: production's switch (#434) is off"
expect "production: asks nothing of Google Cloud" not called "gcloud"
expect "production: never prints the address" never_said "$ADDRESS"

expect "an argument with a control character: refused" not run staging "Alpha${SEPARATOR}Beta" "Ada Owner" "$ADDRESS"
expect "an argument with a control character: says so" said "refused: an argument holds a control character"
expect "an argument with a control character: asks nothing of Google Cloud" not called "gcloud"
expect "a line break in a name: refused" not run staging $'Alpha\nBeta' "Ada Owner" "$ADDRESS"
expect "a line break in a name: asks nothing of Google Cloud" not called "gcloud"

expect "three arguments: refused" not run staging "Alpha" "$ADDRESS"
expect "three arguments: shows the usage" said "infra/bootstrap/make_team.sh staging|production"
expect "three arguments: asks nothing of Google Cloud" not called "gcloud"
expect "an environment that is not one: refused" not run elsewhere "Alpha" "Ada Owner" "$ADDRESS"
expect "an environment that is not one: asks nothing of Google Cloud" not called "gcloud"

if [[ "$failures" -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
