#!/usr/bin/env bash
# The operator's deletion of a team with no owner (#433, ruling 108): runs the operator's command
# delete-team, the environment's Cloud Run job of the sign-in service's code, and prints what the job
# printed. Run from the operator's machine under the owner's Google login:
#
#   infra/bootstrap/delete_team.sh staging|production mark TEAM "NAME" | restore TEAM
#
# mark marks for deletion the team TEAM (its id), whose name in the registry is NAME exactly, where
# it is active and has no owner: the job runner purges it 14 days on, as a team its owner deleted.
# restore takes away a mark this command made, while the 14 days run. A team with an owner is its
# owner's to delete and restore, from the members page and the account page. Each runs in one
# transaction as the sign-in service's database login (cloud/SignIn/DeleteTeamCommand.cs), the
# operator's log's entry before the commit; nobody is mailed, as a team with no owner has no member.
# A run that did what it was asked ends the log with a line that begins "delete-team: done:".
#
# Production is refused here, before anything is asked of it: its switch (#434) is off, and
# nothing of production is touched until the owner's word.
#
# The arguments go to the execution, which keeps them. The job is declared by OpenTofu and given
# its image by every run (cloud/deploy/steps/commands.sh); starting it with arguments needs the
# right to run a job with overrides, which the owner's login has.

set -euo pipefail

readonly REGION="asia-northeast1"
readonly JOB="delete-team"
# What the image is started with to be the command (cloud/deploy/steps/lib.sh, command_of, which
# delete_team_test.sh holds this to). An execution's arguments replace the job's whole, so they
# are given again, the command's own after them.
readonly COMMAND="signin/InfernoCloud.SignIn.dll,delete-team"
# The arguments are handed to gcloud as one list with this between them (`gcloud topic escaping`):
# a control character, which no argument may hold, so that a comma in the team's name stays in it.
readonly SEPARATOR=$'\x1f'

usage() {
  sed -n '6p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -ge 2 ]] || usage
readonly ENVIRONMENT="$1"
shift
case "$1" in
  mark) [[ $# -eq 3 ]] || usage ;;
  restore) [[ $# -eq 2 ]] || usage ;;
  *) usage ;;
esac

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

# The execution's name is what gcloud prints; what it says besides, on success too, goes to its
# error stream, which is kept aside and shown only when the job was not started.
said="$(mktemp)"
trap 'rm -f "$said"' EXIT
given="$(printf "${SEPARATOR}%s" "$@")"
arguments="^${SEPARATOR}^${COMMAND//,/$SEPARATOR}${given}"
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

# What the job printed, once its last line has reached Cloud Logging, which is a little after the
# job ends. A run that did what it was asked ends with the line that says so
# (DeleteTeamCommand.Done); any other end says "refused" or "failed", or is the usage.
if [[ "$counts" == "1 0 0" ]]; then
  last="^delete-team: done:"
else
  last='^(delete-team: (refused|failed)|usage: delete-team)'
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
