#!/usr/bin/env bash
# Deploys the image to each service of the environment, as a new revision that gets no traffic
# and is reachable at an address of its own. One image; the command makes it that service.
# Where the environment has a database the revision is also given Cloud Run's socket to it and
# told which it is, as whom to sign in and which environment it is in (OpenTofu's `settings`: the
# environment's name is behind the same switch as the database, so the two come together). A
# service that does not sign in to the database (the master tool, today) is told its environment
# alone, and given no socket. That is
# set here and not by OpenTofu: a deploy names its revision, and Cloud Run refuses a change to the
# service that carries that name with other settings, so an apply cannot add them to a service
# that has been deployed.
. cloud/deploy/steps/lib.sh
set -o pipefail

services="$(read_list services)"
image="$(cat "$RUN_DIR/image")"
instance="$(database)"

for service in $services; do
  command="$(command_of "$service")"
  settings="$(settings_of "$service")"

  database_flags=()
  if [[ -n "$instance" ]]; then
    [[ -n "$settings" ]] || { echo "$service has no settings for the environment's database"; exit 1; }
    if [[ ",$settings," == *",DATABASE_INSTANCE="* ]]; then
      database_flags=(--set-cloudsql-instances="$instance" --update-env-vars="$settings")
    else
      database_flags=(--update-env-vars="$settings")
    fi
  fi

  gcloud run deploy "$service" --project="$PROJECT_ID" --region="$REGION" --quiet \
    --image="$image" --args="$command" --no-traffic --tag=candidate "${database_flags[@]}"

  # The revision the "candidate" tag now names, its own address, and the service's address.
  # (gcloud's own formatting and awk: the builder image has neither python nor jq.)
  gcloud run services describe "$service" --project="$PROJECT_ID" --region="$REGION" \
    --flatten='status.traffic[]' \
    --format='value(status.traffic.tag,status.traffic.revisionName,status.traffic.url,status.url)' \
    | awk -F'\t' '$1 == "candidate" { print $2, $3, $4 }' > "$RUN_DIR/revision.$service"
  [[ -s "$RUN_DIR/revision.$service" ]] || { echo "$service has no revision tagged 'candidate'"; exit 1; }
  read -r revision candidate_url service_url < "$RUN_DIR/revision.$service"
  echo "$service: revision $revision"
  echo "$service: candidate $candidate_url"
  echo "$service: service $service_url"
done
