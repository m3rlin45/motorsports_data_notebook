#!/usr/bin/env bash
# The break-glass (#434 B9; #433, rulings 72 and 110): runs the operator's command break-glass, the
# environment's Cloud Run job of the sign-in service's code, and prints what the job printed. Run
# from the operator's machine under the owner's Google login, for abuse, security or a legal demand:
#
#   infra/bootstrap/break_glass.sh staging|production open TEAM SUPPORT-PERSON-ID HOURS "REASON" | end TEAM SUPPORT-PERSON-ID
#
# open lets the person on the support list SUPPORT-PERSON-ID (support_person.sh list) into the team
# TEAM (its id) as a viewer for HOURS, 1 to 72, without the team's consent: the team's owner and
# admins are mailed with the reason and the end, the members page shows it, and an entry goes into
# the operator's log. end removes it, with the sign-ins, passes and codes it gave. Each runs in one
# transaction as the sign-in service's database login (cloud/SignIn/BreakGlassCommand.cs), the log's
# entry and the mail before the commit. A run that did what it was asked ends the log with a line
# that begins "break-glass: done:".
#
# Production is refused here, before anything is asked of it: its switch (#434) is off, and
# nothing of production is touched until the owner's word.
#
# The arguments go to the execution, which keeps them, the reason with them. This script never
# prints the reason, and the job's output holds none. The job is declared by
# OpenTofu and given its image by every run (cloud/deploy/steps/commands.sh); starting it with
# arguments needs the right to run a job with overrides, which the owner's login has.

set -euo pipefail

readonly REGION="asia-northeast1"
readonly JOB="break-glass"
# What the image is started with to be the command (cloud/deploy/steps/lib.sh, command_of, which
# break_glass_test.sh holds this to). An execution's arguments replace the job's whole, so they
# are given again, the command's own after them.
readonly COMMAND="signin/InfernoCloud.SignIn.dll,break-glass"
# The arguments are handed to gcloud as one list with this between them (`gcloud topic escaping`):
# a control character, which no argument may hold, so that a comma in the reason stays in it.
readonly SEPARATOR=$'\x1f'

usage() {
  sed -n '6p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -ge 2 ]] || usage
readonly ENVIRONMENT="$1"
shift
REASON=""
case "$1" in
  open)
    [[ $# -eq 5 ]] || usage
    REASON="$5"
    ;;
  end) [[ $# -eq 3 ]] || usage ;;
  *) usage ;;
esac
readonly REASON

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

# A text with the reason taken out, so that what a tool said can be shown.
masked() {
  local text="$1"
  if [[ -n "$REASON" ]]; then
    text="${text//"$REASON"/the reason}"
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
# (BreakGlassCommand.Done); any other end says "refused" or "failed", or is the usage.
if [[ "$counts" == "1 0 0" ]]; then
  last="^break-glass: done:"
else
  last='^(break-glass: (refused|failed)|usage: break-glass)'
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
