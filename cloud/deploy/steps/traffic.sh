#!/usr/bin/env bash
# Moves the traffic to the revision that passed its check.
. cloud/deploy/steps/lib.sh
set -o pipefail

read -r revision _ service_url < "$RUN_DIR/revision"

gcloud run services update-traffic "$SERVICE" --project="$PROJECT_ID" --region="$REGION" --quiet \
  --to-revisions="$revision=100"
wait_for_version "$service_url" 120

if [[ "$ENVIRONMENT" == staging ]]; then
  # Marks the image as the one staging ran: this is the tag production's run looks for.
  gcloud artifacts docker tags add --quiet "$IMAGE:$COMMIT" "$IMAGE:staging-$COMMIT"
fi
