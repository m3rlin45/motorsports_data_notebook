#!/usr/bin/env bash
# Gives each of the operator's commands (#434 B9, B10) this run's image and its command, once the
# services serve that image. Each command runs the sign-in service's code as a Cloud Run job.
# This step updates job definitions. It succeeds without changes where the switch is off.
. cloud/deploy/steps/lib.sh
set -o pipefail

commands="$(commands)"
if [[ -z "$commands" ]]; then
  echo "this environment has no operator's commands; nothing to do"
  exit 0
fi

image="$(cat "$RUN_DIR/image")"
for command in $commands; do
  started_with="$(command_of "$command")"
  gcloud run jobs update "$command" --project="$PROJECT_ID" --region="$REGION" --quiet \
    --image="$image" --args="$started_with"
  echo "$command: $image"
done
