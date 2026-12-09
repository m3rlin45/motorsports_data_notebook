#!/usr/bin/env bash
# Deploys the image to each service of the environment, as a new revision that gets no traffic
# and is reachable at an address of its own. One image; the command makes it that service.
. cloud/deploy/steps/lib.sh
set -o pipefail

services="$(read_list services)"
image="$(cat "$RUN_DIR/image")"

for service in $services; do
  command="$(command_of "$service")"
  gcloud run deploy "$service" --project="$PROJECT_ID" --region="$REGION" --quiet \
    --image="$image" --args="$command" --no-traffic --tag=candidate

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
