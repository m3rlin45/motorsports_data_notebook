#!/usr/bin/env bash
# Gives each of the operator's commands (#434 B9, B10) this run's image and its command, once the
# services serve that image: a command is a Cloud Run job of the sign-in service's code or of the
# master tool's, started by hand (infra/bootstrap/make_team.sh, master_enrol.sh), and runs the code
# the environment serves. The job is updated
# here and never started. In an environment with none (production, until its switch is on) the
# step passes having done nothing.
. cloud/deploy/steps/lib.sh
set -o pipefail

# Taken into a variable first: a run with no word of the commands stops here.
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
