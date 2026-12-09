#!/usr/bin/env bash
# Moves each service's traffic to its revision, once every revision has passed its check.
. cloud/deploy/steps/lib.sh
set -o pipefail

services="$(read_list services)"

for service in $services; do
  read -r revision _ service_url < "$RUN_DIR/revision.$service"

  gcloud run services update-traffic "$service" --project="$PROJECT_ID" --region="$REGION" --quiet \
    --to-revisions="$revision=100"
  wait_for_version "$service_url" 120
done
