#!/usr/bin/env bash
# Lets the purge through its tripwire once (#434 B8): runs the environment's job runner, the Cloud
# Run job "jobs", by hand with --purge-up-to=N, and prints what the run printed. Run from the
# operator's machine under the owner's Google login:
#
#   infra/bootstrap/purge_up_to.sh staging|production N
#
# The hourly run claims at most 5 teams whose 14 days are over, and none where more are due: more
# at once is not what owners deleting their teams look like, so it fails and the owner is mailed
# (cloud/Data/SystemDatabase.cs, MostPurged). Once a person has looked and found the teams due as
# they should be, this run takes up to N of them, N from 1 to 100, the sweep and the teams already
# claimed as an hourly run does; the next hourly run is back at 5. Nothing in the database is
# changed by hand: the job's own login does it all, as every run does.
#
# Production is refused here, before anything is asked of it: its switch (#434) is off, and it has
# no job runner until the owner's word.
#
# The run's log names no team and holds no address (cloud/Jobs/Program.cs). The job is declared by
# OpenTofu and given its image by every run (cloud/deploy/steps/scheduled.sh); starting it with
# arguments needs the right to run a job with overrides, which the owner's login has.

set -euo pipefail

readonly REGION="asia-northeast1"
readonly JOB="jobs"
# What the image is started with to be the job runner (cloud/deploy/steps/lib.sh, command_of, which
# purge_up_to_test.sh holds this to). An execution's arguments replace the job's whole, so they are
# given again, the figure after them.
readonly COMMAND="jobs/InfernoCloud.Jobs.dll,run"

usage() {
  sed -n '6p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -eq 2 ]] || usage
readonly ENVIRONMENT="$1" MOST="$2"

case "$ENVIRONMENT" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production)
    echo "production: refused: production's switch (#434) is off, and it has no job runner until the owner's word. Nothing is run." >&2
    exit 1
    ;;
  *) usage ;;
esac

if ! [[ "$MOST" =~ ^[1-9][0-9]{0,2}$ ]] || [[ "$MOST" -gt 100 ]]; then
  echo "refused: N is a whole number from 1 to 100, the most teams due this run takes. Nothing is run." >&2
  exit 1
fi

# The execution's name is what gcloud prints; what it says besides, on success too, goes to its
# error stream, which is kept aside and shown only when the job was not started.
said="$(mktemp)"
trap 'rm -f "$said"' EXIT
if ! execution="$(gcloud run jobs execute "$JOB" --project="$PROJECT_ID" --region="$REGION" --async \
  --format='value(metadata.name)' --args="${COMMAND},--purge-up-to=${MOST}" 2> "$said")"; then
  echo "${PROJECT_ID}: the job was not started:" >&2
  cat "$said" >&2
  exit 1
fi
if [[ -z "$execution" ]]; then
  echo "${PROJECT_ID}: the job was not started: gcloud named no execution" >&2
  exit 1
fi
echo "${PROJECT_ID}: ${JOB}: execution ${execution}, up to ${MOST} teams due"

# The job's own limit is ten minutes (OpenTofu); this gives up a little after it.
deadline=$(($(date +%s) + 780))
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

# What the run printed, once its last line has reached Cloud Logging, which is a little after the
# job ends: "run: done." where it succeeded, "run failed: ..." or the usage where not.
log=""
deadline=$(($(date +%s) + 90))
while :; do
  log="$(gcloud logging read --project="$PROJECT_ID" --order=asc --limit=200 --format='value(textPayload)' \
    "resource.type=\"cloud_run_job\" AND resource.labels.job_name=\"${JOB}\" AND labels.\"run.googleapis.com/execution_name\"=\"${execution}\"")" \
    || log=""
  if grep --quiet --extended-regexp -- '^(run: done\.|run failed:|usage:)' <<< "$log"; then
    break
  fi
  if [[ "$(date +%s)" -ge "$deadline" ]]; then
    echo "${PROJECT_ID}: ${JOB}: the run's log has no last line yet; what there is:" >&2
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
