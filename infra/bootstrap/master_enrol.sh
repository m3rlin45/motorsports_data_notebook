#!/usr/bin/env bash
# Lets an operator's first security key into the master tool (#434 B9; slice 8, piece B2): makes a
# token here, on the operator's machine, runs the master tool's command master-enrol (the
# environment's Cloud Run job) with the token's SHA-256 alone, and prints the link that opens the
# enrolment, which holds the token, once the job says the enrolment is made. Run under the owner's
# Google login:
#
#   infra/bootstrap/master_enrol.sh staging|production "NAME" [replace]
#
# The enrolment is good for fifteen minutes and opens once; a later one closes it. Open the link in
# the browser you sign in to the master tool with, and touch the key: the page enrols it and signs
# you in, and then asks for the second key, which is enrolled under a touch of the first.
#
# An operator whose account has keys is enrolled again only with "replace", the way back when both
# keys are lost: the job removes the keys and ends the sessions in the same transaction
# (cloud/Master/MasterEnrolCommand.cs). Without it the job refuses and nothing is made.
#
# The token is never on a command line, in the job's arguments, in its execution record or in its
# log: the job is given its hash, and the link is printed here alone. The name goes to the job's
# arguments and its log, so it is a name and never an address (no "@").
#
# Production is refused here, before anything is asked of it: its switch (#434) is off, and nothing
# of production is touched until the owner's word.

set -euo pipefail

readonly REGION="asia-northeast1"
readonly JOB="master-enrol"
# What the image is started with to be the command (cloud/deploy/steps/lib.sh, command_of, which
# master_enrol_test.sh holds this to). An execution's arguments replace the job's whole, so they are
# given again, the command's own after them.
readonly COMMAND="master/InfernoCloud.Master.dll,enrol"
# The arguments are handed to gcloud as one list with this between them (`gcloud topic escaping`).
readonly SEPARATOR=$'\x1f'

usage() {
  sed -n '8p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -eq 2 || $# -eq 3 ]] || usage
readonly ENVIRONMENT="$1" NAME="$2" REPLACE="${3:-}"
[[ -z "$REPLACE" || "$REPLACE" == "replace" ]] || usage

case "$ENVIRONMENT" in
  staging)
    readonly PROJECT_ID="inferno-racing-staging"
    # The master tool's address (cloud/Service/Deployment.cs, MasterOrigin).
    readonly ORIGIN="https://master-883572809751.asia-northeast1.run.app"
    ;;
  production)
    echo "production: refused: production's switch (#434) is off, and nothing of production is touched until the owner's word. Nothing is run." >&2
    exit 1
    ;;
  *) usage ;;
esac

if [[ "$NAME" =~ [[:cntrl:]] || "$NAME" == *@* ]]; then
  echo "refused: the name holds a control character or an '@'. Nothing is run." >&2
  exit 1
fi

# The token: 32 random bytes, as the link carries them (base64url), and their SHA-256 in hex, which
# is all the job is told. Kept in this shell alone.
digest() {
  if command -v sha256sum > /dev/null; then sha256sum; else shasum -a 256; fi
}
token="$(head -c 32 /dev/urandom | base64 | tr -d '\n=' | tr '+/' '-_')"
hash="$(printf '%s=' "$token" | tr -- '-_' '+/' | base64 --decode | digest | cut -d ' ' -f 1)"
if [[ ! "$token" =~ ^[A-Za-z0-9_-]{43}$ || ! "$hash" =~ ^[0-9a-f]{64}$ ]]; then
  echo "the token could not be made. Nothing is run." >&2
  exit 1
fi

# The execution's name is what gcloud prints; what it says besides, on success too, goes to its
# error stream, which is kept aside and shown only when the job was not started.
said="$(mktemp)"
trap 'rm -f "$said"' EXIT
arguments="^${SEPARATOR}^${COMMAND//,/$SEPARATOR}${SEPARATOR}${NAME}${SEPARATOR}${hash}${REPLACE:+${SEPARATOR}${REPLACE}}"
if ! execution="$(gcloud run jobs execute "$JOB" --project="$PROJECT_ID" --region="$REGION" --async \
  --format='value(metadata.name)' --args="$arguments" 2> "$said")"; then
  echo "${PROJECT_ID}: the job was not started:" >&2
  cat "$said" >&2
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

# What the job printed, once its last line has reached Cloud Logging. An enrolment made ends with
# the line that says so (MasterEnrolCommand.Made); any other end says "refused", "failed" or
# "cancelled", or is the usage.
if [[ "$counts" == "1 0 0" ]]; then
  last="^${JOB}: enrolment made"
else
  last="^(${JOB}: (refused|failed|cancelled)|usage: enrol)"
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
printf '%s\n' "$log"

if [[ "$counts" != "1 0 0" ]]; then
  echo "${PROJECT_ID}: ${JOB}: execution ${execution} did not succeed (succeeded, failed, cancelled: ${counts})" >&2
  exit 1
fi
echo "${PROJECT_ID}: ${JOB}: execution ${execution} succeeded"
echo
echo "Open this link within 15 minutes, in the browser you will sign in with, and touch your security key."
echo "It opens once. Do not send it anywhere."
echo
echo "${ORIGIN}/#enrol=${token}"
