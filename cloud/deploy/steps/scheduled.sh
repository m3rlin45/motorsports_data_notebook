#!/usr/bin/env bash
# Gives each scheduled job (#434 B8) this run's image and its command, once the services serve that
# image: the job runner, which Cloud Scheduler starts every hour, runs the code the environment
# serves and finds the grants this run's migrate step gave. The job is updated here and never
# started. Until a run has given it its image it is Google's sample job, which prints and ends and
# opens no database. In an environment with none (production, until its switch is on) the step
# passes having done nothing.
. cloud/deploy/steps/lib.sh
set -o pipefail

# Taken into a variable first: a run with no word of the scheduled jobs stops here.
scheduled="$(scheduled)"
if [[ -z "$scheduled" ]]; then
  echo "this environment has no scheduled jobs; nothing to do"
  exit 0
fi

image="$(cat "$RUN_DIR/image")"
for job in $scheduled; do
  started_with="$(command_of "$job")"
  gcloud run jobs update "$job" --project="$PROJECT_ID" --region="$REGION" --quiet \
    --image="$image" --args="$started_with"
  echo "$job: $image"
done
