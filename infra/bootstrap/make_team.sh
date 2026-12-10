#!/usr/bin/env bash
# Makes a team (#434 B9): runs the operator's command make-team, the environment's Cloud Run job of
# the sign-in service's code, and prints what the job printed. Run from the operator's machine under
# the owner's Google login:
#
#   infra/bootstrap/make_team.sh staging|production "TEAM" "OWNER NAME" ADDRESS
#
# make-team writes, in one transaction as the sign-in service's database login, the team's row in
# the registry, its anchor row, the owner's person, the owner's invitation (to ADDRESS, for 7
# days) and the team's audit row for it (cloud/SignIn/MakeTeamCommand.cs). It refuses an ADDRESS
# that has an account or a pending invitation, and then makes nothing.
#
# TEMPORARY, until mail (#434, slice 5): the invitation is not mailed. In staging the job writes the
# invitation's link to its log, and this script prints it once, for the operator to hand on; the
# link lets its holder enrol as the team's owner. Production is refused here, before anything is
# asked of it, and the job refuses there too.
#
# The arguments go to the execution, which keeps them: that is where the owner's address stays
# (#434 B9). This script never prints the address, and the job's output holds none. The job is
# declared by OpenTofu and given its image by every run (cloud/deploy/steps/commands.sh); starting
# it with arguments needs the right to run a job with overrides, which the owner's login has.

set -euo pipefail

readonly REGION="asia-northeast1"
readonly JOB="make-team"
# What the image is started with to be the command (cloud/deploy/steps/lib.sh, command_of, which
# make_team_test.sh holds this to). An execution's arguments replace the job's whole, so they are
# given again, the command's own after them.
readonly COMMAND="signin/InfernoCloud.SignIn.dll,make-team"
# The arguments are handed to gcloud as one list with this between them (`gcloud topic escaping`):
# a control character, which no argument may hold, so that a comma in a name stays in the name.
readonly SEPARATOR=$'\x1f'

usage() {
  sed -n '6p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -eq 4 ]] || usage
readonly ENVIRONMENT="$1" TEAM="$2" OWNER="$3" ADDRESS="$4"

case "$ENVIRONMENT" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production)
    echo "production: refused: mail is not built yet (#434, slice 5), and until it is the owner's invitation link can go only to a staging job's log. Nothing is run." >&2
    exit 1
    ;;
  *) usage ;;
esac

for argument in "$TEAM" "$OWNER" "$ADDRESS"; do
  if [[ "$argument" =~ [[:cntrl:]] ]]; then
    echo "refused: an argument holds a control character. Nothing is run." >&2
    exit 1
  fi
done

# A text with the address taken out, in any case, so that what a tool said can be shown.
masked() {
  local text="$1" restore
  restore="$(shopt -p nocasematch || true)"
  shopt -s nocasematch
  text="${text//"$ADDRESS"/the owner\'s address}"
  $restore
  printf '%s\n' "$text"
}

# The execution's name is what gcloud prints; what it says besides, on success too, goes to its
# error stream, which is kept aside and shown only when the job was not started.
said="$(mktemp)"
trap 'rm -f "$said"' EXIT
arguments="^${SEPARATOR}^${COMMAND//,/$SEPARATOR}${SEPARATOR}${TEAM}${SEPARATOR}${OWNER}${SEPARATOR}${ADDRESS}"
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
# job ends. A team made ends with the invitation's link, which comes after the line that says it
# was made; any other end says "refused" or "failed", or is the usage.
if [[ "$counts" == "1 0 0" ]]; then
  last="^make-team: TEMPORARY, until mail: the owner's invitation link: "
else
  last='^(make-team: (refused|failed)|usage: make-team)'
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
