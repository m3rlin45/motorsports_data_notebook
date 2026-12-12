#!/usr/bin/env bash
# Tests prove_mail.sh (TEMPORARY, #434 slice 5) against a stand-in for gcloud: what it asks of the
# job, that it prints every line the job printed and never the address, and that production and
# anything it cannot hand on are refused before anything is asked. Stand-ins prove what the script
# asks for, not that Cloud Run then does it.
#
#   infra/bootstrap/prove_mail_test.sh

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

# gcloud: an execute names the execution prove-mail-q4m8z on its output and says more on its error
# stream, as gcloud does, or with $EXECUTE_FAILS fails saying the address back; the execution has
# ended as $OUTCOME says (succeeded, failed, or running, which never ends); the job's log is
# $work/log, or nothing while $LOG_LATE says so, or its first line alone at the first read with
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
    echo "prove-mail-q4m8z"
    echo "Execution [prove-mail-q4m8z] has successfully started running." >&2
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
    "$HERE/prove_mail.sh" "$@" > "$work/out" 2>&1
}

called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
not() { ! "$@"; }
# said_once TEXT: the output holds the text on exactly one line.
said_once() { [[ "$(grep --count --fixed-strings -- "$1" "$work/out")" -eq 1 ]]; }
# executed_ending TEXT: the job was started with arguments that end with the text.
executed_ending() { [[ "$(grep --fixed-strings -- "gcloud run jobs execute" "$work/calls")" == *"$1" ]]; }
# never_said TEXT: the output holds the text in no case.
never_said() { not grep --quiet --fixed-strings --ignore-case -- "$1" "$work/out"; }

# The job's log when every step holds, as the command writes it (cloud/SignIn/ProveMailCommand.cs).
working() {
  printf '%s\n' \
    "prove-mail: TEMPORARY (#434, slice 5): what staging's mail key can do, step by step: (b), (c), then (a)." \
    "prove-mail: the key: read from Secret Manager, of the form a Resend key has." \
    "prove-mail: (b) the key may only send: Resend refused it the account's domains (401 restricted_api_key), as it must." \
    "prove-mail: (c) the key is tied to staging's domain: Resend refused a message from production's sender (inferno.racing): 403 validation_error, as it must. A refusal proves the tie only where the other domain is verified in the same Resend account, as both are: a key tied to the subdomain staging.inferno.racing was refused its parent domain inferno.racing." \
    "prove-mail: (a) the test message: accepted from staging's sender (staging.inferno.racing); Resend's id: 49a3999c-0ce1-4ea6-ab68-afcd6dc2e794." \
    "prove-mail: result: every step held: staging's key sends, from staging's domain alone, and does nothing else." > "$work/log"
}

# The job's log for a key that can do more than send: (b) is said loudly and nothing more is tried.
too_wide() {
  printf '%s\n' \
    "prove-mail: TEMPORARY (#434, slice 5): what staging's mail key can do, step by step: (b), (c), then (a)." \
    "prove-mail: the key: read from Secret Manager, of the form a Resend key has." \
    "prove-mail: (b) !!! this key can do more than send: Resend listed the account's domains with it (200). Delete it in Resend now." \
    "prove-mail: (c), (a): not tried, since (b) failed." \
    "prove-mail: result: not every step held." > "$work/log"
}

working
expect "staging: runs" run staging "$ADDRESS"
expect "staging: executes the job prove-mail on staging's project, not waiting on it" \
  called "gcloud run jobs execute prove-mail --project=inferno-racing-staging --region=asia-northeast1 --async --format=value(metadata.name) --args="
expect "staging: the job's command, then the address" \
  called "--args=^${SEPARATOR}^signin/InfernoCloud.SignIn.dll${SEPARATOR}prove-mail${SEPARATOR}${ADDRESS}"
expect "staging: nothing after the address" executed_ending "${SEPARATOR}${ADDRESS}"
expect "staging: reads the execution's result from the execution" \
  called "gcloud run jobs executions describe prove-mail-q4m8z --project=inferno-racing-staging --region=asia-northeast1"
expect "staging: reads that execution's log" \
  called 'labels."run.googleapis.com/execution_name"="prove-mail-q4m8z"'
for step in "the key:" "(b)" "(c)" "(a)"; do
  expect "staging: prints step $step once" said_once "prove-mail: $step "
done
expect "staging: prints Resend's id" said "Resend's id: 49a3999c-0ce1-4ea6-ab68-afcd6dc2e794."
expect "staging: prints the result once" said_once "prove-mail: result: every step held"
expect "staging: says the execution succeeded" \
  said "inferno-racing-staging: prove-mail: execution prove-mail-q4m8z succeeded: every step held"
expect "staging: never prints the address" never_said "$ADDRESS"
expect "staging: does not show what gcloud says beside the execution's name" not said "has successfully started running"

# The command the script gives the job is the one the run gives it.
command_of="$(cd "$ROOT" && ENVIRONMENT=staging COMMIT=test bash -c '. cloud/deploy/steps/lib.sh && command_of prove-mail')"
expect "the job's command is lib.sh's command_of prove-mail" \
  called "--args=^${SEPARATOR}^${command_of//,/$SEPARATOR}${SEPARATOR}${ADDRESS}"

# A key that can do more than send: the job fails, and every line it printed is shown, the loud one
# among them.
too_wide
OUTCOME=failed expect "a key too wide: fails" not run staging "$ADDRESS"
expect "a key too wide: prints the loud line" said "prove-mail: (b) !!! this key can do more than send"
expect "a key too wide: prints what was not tried" said "prove-mail: (c), (a): not tried, since (b) failed."
expect "a key too wide: prints the result" said_once "prove-mail: result: not every step held."
expect "a key too wide: says the execution did not succeed" \
  said "prove-mail: execution prove-mail-q4m8z did not succeed (succeeded, failed, cancelled: 0 1 0): not every step held"
expect "a key too wide: never prints the address" never_said "$ADDRESS"

# Whatever the job's log holds, the address is not printed, in any case.
printf '%s\n' "an error that quotes ${ADDRESS} and ADA@Example.com" "prove-mail: refused: the proof of mail is run in staging only" > "$work/log"
OUTCOME=failed expect "a log that quotes the address: fails" not run staging "Ada@EXAMPLE.com"
expect "a log that quotes the address: shown without it" said "an error that quotes the address and the address"
expect "a log that quotes the address: never prints it" never_said "$ADDRESS"

working
EXECUTE_FAILS="$ADDRESS" expect "a job that cannot be started: fails" not run staging "$ADDRESS"
expect "a job that cannot be started: says what gcloud said, without the address" \
  said "cannot run with arguments [the address]"
expect "a job that cannot be started: never prints the address" never_said "$ADDRESS"
expect "a job that cannot be started: waits on nothing" not called "executions describe"

OUTCOME=running expect "an execution that does not end: fails" not run staging "$ADDRESS"
expect "an execution that does not end: says so" said "execution prove-mail-q4m8z has not ended"
expect "an execution that does not end: reads no log" not called "logging read"

working
LOG_PARTIAL=yes expect "a log that has its first line but not its result: runs" run staging "$ADDRESS"
expect "a log that has its first line but not its result: waits for the result and prints it once" \
  said_once "prove-mail: result: every step held"
expect "a log that has its first line but not its result: read it again" \
  test "$(grep --count "gcloud logging read" "$work/calls")" -eq 2

LOG_LATE=yes expect "a log that has no last line: the execution's result still decides" run staging "$ADDRESS"
expect "a log that has no last line: says so" said "the job's log has no last line yet"

expect "production: refused" not run production "$ADDRESS"
expect "production: says it is staging's alone" said "production: refused: the proof of mail is run in staging only"
expect "production: asks nothing of Google Cloud" not called "gcloud"
expect "production: never prints the address" never_said "$ADDRESS"

expect "an address with a control character: refused" not run staging "ada${SEPARATOR}@example.com"
expect "an address with a control character: says so" said "refused: the address holds a control character"
expect "an address with a control character: asks nothing of Google Cloud" not called "gcloud"
expect "a line break in the address: refused" not run staging $'ada@example.com\nbo@example.com'
expect "a line break in the address: asks nothing of Google Cloud" not called "gcloud"

expect "no address: refused" not run staging
expect "no address: shows the usage" said "infra/bootstrap/prove_mail.sh staging ADDRESS"
expect "no address: asks nothing of Google Cloud" not called "gcloud"
expect "no address: shows no flag" not said "--"
expect "two addresses: refused" not run staging "$ADDRESS" "bo@example.com"
expect "two addresses: asks nothing of Google Cloud" not called "gcloud"
expect "a flag after the address: refused (there is none)" not run staging "$ADDRESS" --force
expect "a flag after the address: asks nothing of Google Cloud" not called "gcloud"
expect "an environment that is not one: refused" not run elsewhere "$ADDRESS"
expect "an environment that is not one: asks nothing of Google Cloud" not called "gcloud"

if [[ "$failures" -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
