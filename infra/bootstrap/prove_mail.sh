#!/usr/bin/env bash
# TEMPORARY (#434, slice 5; it passed on staging on 2026-12-12 and stays until production's switch
# decides whether production's key is proved with it): proves in staging that staging's mail key
# sends and can do nothing more. Runs the operator's command prove-mail, a Cloud Run job of the
# sign-in service's code, and prints what the job printed:
#
#   infra/bootstrap/prove_mail.sh staging ADDRESS
#
# Run from the operator's machine under the owner's Google login, after the key is in Secret
# Manager (infra/bootstrap/mail_key.sh). The job, as the sign-in service's own account
# (cloud/SignIn/ProveMailCommand.cs), reads the key as a send does and prints one line for it, one
# for each step, in this order, and a last line that begins "prove-mail: result:": (b) Resend
# refuses the key the list of the account's domains (401 restricted_api_key: the key may only
# send); (c) Resend refuses a message to ADDRESS from production's sender, on the apex of which
# staging's domain is a subdomain, with 403 in the words it has for a key that is not authorized
# for the sender's domain (the key is tied to staging's domain; any other refusal is not a proof);
# (a) Resend accepts a test message to ADDRESS from staging's sender, which holds no link, and its
# id is printed. A key that can do more than it should is said loudly ("!!!") at (b) or (c), and
# nothing after it is tried. It prints Resend's status and error name where Resend refused, and
# never the address, the key or Resend's words. It ends with 0 only when every step held.
#
# Staging only: production is refused here, before anything is asked of it, and the job refuses
# any environment but staging. The address goes to the execution, which keeps it; this script
# never prints it. Starting the job with arguments needs the right to run a job with overrides,
# which the owner's login has.

set -euo pipefail

readonly REGION="asia-northeast1"
readonly JOB="prove-mail"
# What the image is started with to be the command (cloud/deploy/steps/lib.sh, command_of, which
# prove_mail_test.sh holds this to). An execution's arguments replace the job's whole, so they are
# given again, the address after them.
readonly COMMAND="signin/InfernoCloud.SignIn.dll,prove-mail"
# The arguments are handed to gcloud as one list with this between them (`gcloud topic escaping`).
readonly SEPARATOR=$'\x1f'

usage() {
  sed -n '7p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -eq 2 ]] || usage
readonly ENVIRONMENT="$1" ADDRESS="$2"

case "$ENVIRONMENT" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production)
    echo "production: refused: the proof of mail is run in staging only. Nothing is run." >&2
    exit 1
    ;;
  *) usage ;;
esac

if [[ "$ADDRESS" =~ [[:cntrl:]] ]]; then
  echo "refused: the address holds a control character. Nothing is run." >&2
  exit 1
fi

# A text with the address taken out, in any case, so that what a tool said can be shown.
masked() {
  local text="$1" restore
  restore="$(shopt -p nocasematch || true)"
  shopt -s nocasematch
  text="${text//"$ADDRESS"/the address}"
  $restore
  printf '%s\n' "$text"
}

# The execution's name is what gcloud prints; what it says besides goes to its error stream, which
# is kept aside and shown only when the job was not started.
said="$(mktemp)"
trap 'rm -f "$said"' EXIT
arguments="^${SEPARATOR}^${COMMAND//,/$SEPARATOR}${SEPARATOR}${ADDRESS}"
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
# job ends. Whatever the steps found, a run ends with its result line; a refusal or the usage ends
# it sooner.
readonly LAST='^(prove-mail: (result|refused): |usage: prove-mail)'
log=""
deadline=$(($(date +%s) + 90))
while :; do
  log="$(gcloud logging read --project="$PROJECT_ID" --order=asc --limit=200 --format='value(textPayload)' \
    "resource.type=\"cloud_run_job\" AND resource.labels.job_name=\"${JOB}\" AND labels.\"run.googleapis.com/execution_name\"=\"${execution}\"")" \
    || log=""
  if grep --quiet --extended-regexp -- "$LAST" <<< "$log"; then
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
  echo "${PROJECT_ID}: ${JOB}: execution ${execution} did not succeed (succeeded, failed, cancelled: ${counts}): not every step held" >&2
  exit 1
fi
echo "${PROJECT_ID}: ${JOB}: execution ${execution} succeeded: every step held"
