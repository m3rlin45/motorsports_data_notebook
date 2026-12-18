#!/usr/bin/env bash
# Moves each service's traffic to its revision, once every revision has passed its check. A service
# behind Identity-Aware Proxy is asked through it, as the check step asks (lib.sh, authorization).
. cloud/deploy/steps/lib.sh
set -o pipefail

services="$(read_list services)"
behind="$(iap)"

for service in $services; do
  read -r revision _ service_url < "$RUN_DIR/revision.$service"

  gcloud run services update-traffic "$service" --project="$PROJECT_ID" --region="$REGION" --quiet \
    --to-revisions="$revision=100"
  header=""
  if [[ " $behind " == *" $service "* ]]; then
    header="$(authorization "$service" "$service_url")"
    trap 'rm -f "$header"' EXIT
  fi
  wait_for_version "$service_url" 120 "$header"
  [[ -z "$header" ]] || rm -f "$header"
done
