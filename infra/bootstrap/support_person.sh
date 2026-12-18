#!/usr/bin/env bash
# Keeps the support list (#434 B9): runs the operator's command support-person, the environment's
# Cloud Run job of the sign-in service's code, and prints what the job printed. Run from the
# operator's machine under the owner's Google login:
#
#   infra/bootstrap/support_person.sh staging|production add ADDRESS "NAME" | remove ID | list
#
# add puts on the list the account whose verified address is ADDRESS, with the name teams are
# shown; an address no account has is refused (a support person enrols by invitation like anyone).
# remove takes the list's row ID off the list, and lets that person out of every team that let them
# in, ending their sign-ins, passes and codes there. list prints every row, those taken off
# included, with no address. Each runs in one transaction as the sign-in service's database login
# (cloud/SignIn/SupportPersonCommand.cs); a team lets a person on the list in from its members page,
# and nothing here mails anyone. A run that did what it was asked ends the log with a line that
# begins "support-person: done:".
#
# Production is refused here, before anything is asked of it: its switch (#434) is off, and
# nothing of production is touched until the owner's word.
#
# The arguments go to the execution, which keeps them: that is where the address stays (#434 B9).
# This script never prints the address, and the job's output holds none. The job is declared by
# OpenTofu and given its image by every run (cloud/deploy/steps/commands.sh); starting it with
# arguments needs the right to run a job with overrides, which the owner's login has.

set -euo pipefail

readonly REGION="asia-northeast1"
readonly JOB="support-person"
# What the image is started with to be the command (cloud/deploy/steps/lib.sh, command_of, which
# support_person_test.sh holds this to). An execution's arguments replace the job's whole, so they
# are given again, the command's own after them.
readonly COMMAND="signin/InfernoCloud.SignIn.dll,support-person"
# The arguments are handed to gcloud as one list with this between them (`gcloud topic escaping`):
# a control character, which no argument may hold, so that a comma in a name stays in the name.
readonly SEPARATOR=$'\x1f'

usage() {
  sed -n '6p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -ge 2 ]] || usage
readonly ENVIRONMENT="$1"
shift
ADDRESS=""
case "$1" in
  add)
    [[ $# -eq 3 ]] || usage
    ADDRESS="$2"
    ;;
  remove) [[ $# -eq 2 ]] || usage ;;
  list) [[ $# -eq 1 ]] || usage ;;
  *) usage ;;
esac
readonly ADDRESS

case "$ENVIRONMENT" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production)
    echo "production: refused: production's switch (#434) is off, and nothing of production is touched until the owner's word. Nothing is run." >&2
    exit 1
    ;;
  *) usage ;;
esac

for argument in "$@"; do
  if [[ "$argument" =~ [[:cntrl:]] ]]; then
    echo "refused: an argument holds a control character. Nothing is run." >&2
    exit 1
  fi
done

# A text with the address taken out, in any case, so that what a tool said can be shown.
masked() {
  local text="$1" restore
  if [[ -n "$ADDRESS" ]]; then
    restore="$(shopt -p nocasematch || true)"
    shopt -s nocasematch
    text="${text//"$ADDRESS"/the address}"
    $restore
  fi
  printf '%s\n' "$text"
}

# The execution's name is what gcloud prints; what it says besides, on success too, goes to its
# error stream, which is kept aside and shown only when the job was not started.
said="$(mktemp)"
trap 'rm -f "$said"' EXIT
given="$(printf "${SEPARATOR}%s" "$@")"
arguments="^${SEPARATOR}^${COMMAND//,/$SEPARATOR}${given}"
if ! execution="$(gcloud run jobs execute "$JOB" --project="$PROJECT_ID" --region="$REGION" --async \
  --format='value(metadata.name)' --args="$arguments" 2> "$said")"; then
  echo "${PROJECT_ID}: the job was not started:" >&2
  masked "$(cat "$said")" >&2
  exit 1
fi
if [[ -z "$execution" ]]; then
  echo "${PROJECT_ID}: the job was not started: gcloud named no execution" >&2
  exit 1
fi
echo "${PROJECT_ID}: ${JOB}: execution ${execution}"

# The job's own limit is five minutes (OpenTofu); this gives up a little after it.
deadline=$(($(date +%s) + 420))
while :; do
  counts="$(gcloud run jobs executions describe "$execution" --project="$PROJECT_ID" --region="$REGION" \
    --format='value(status.succeededCount,status.failedCount,status.cancelledCount)' \
    | awk -F'\t' '{ print $1 + 0, $2 + 0, $3 + 0 }')"
  case "$counts" in
    "0 0 0" | "") ;;
    *) break ;;
  esac
  if [[ "$(date +%s)" -ge "$deadline" ]]; then
    echo "${PROJECT_ID}: ${JOB}: execution ${execution} has not ended; look at it in the console" >&2
    exit 1
  fi
  sleep 5
done

# What the job printed, once its last line has reached Cloud Logging, which is a little after the
# job ends. A run that did what it was asked ends with the line that says so
# (SupportPersonCommand.Done), after any lines a list prints; any other end says "refused" or
# "failed", or is the usage.
if [[ "$counts" == "1 0 0" ]]; then
  last="^support-person: done:"
else
  last='^(support-person: (refused|failed)|usage: support-person)'
fi
log=""
deadline=$(($(date +%s) + 90))
while :; do
  log="$(gcloud logging read --project="$PROJECT_ID" --order=asc --limit=200 --format='value(textPayload)' \
    "resource.type=\"cloud_run_job\" AND resource.labels.job_name=\"${JOB}\" AND labels.\"run.googleapis.com/execution_name\"=\"${execution}\"")" \
    || log=""
  if grep --quiet --extended-regexp -- "$last" <<< "$log"; then
    break
  fi
  if [[ "$(date +%s)" -ge "$deadline" ]]; then
    echo "${PROJECT_ID}: ${JOB}: the job's log has no last line yet; what there is:" >&2
    break
  fi
  sleep 5
done
masked "$log"

if [[ "$counts" != "1 0 0" ]]; then
  echo "${PROJECT_ID}: ${JOB}: execution ${execution} did not succeed (succeeded, failed, cancelled: ${counts})" >&2
  exit 1
fi
echo "${PROJECT_ID}: ${JOB}: execution ${execution} succeeded"
