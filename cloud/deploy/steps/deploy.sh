#!/usr/bin/env bash
# Deploys the image as a new revision that gets no traffic, reachable at an address of its own.
. cloud/deploy/steps/lib.sh
set -o pipefail

gcloud run deploy "$SERVICE" --project="$PROJECT_ID" --region="$REGION" --quiet \
  --image="$(cat "$RUN_DIR/image")" --no-traffic --tag=candidate

# The revision the "candidate" tag now names, its own address, and the service's address.
# (gcloud's own formatting and awk: the builder image has neither python nor jq.)
gcloud run services describe "$SERVICE" --project="$PROJECT_ID" --region="$REGION" \
  --flatten='status.traffic[]' \
  --format='value(status.traffic.tag,status.traffic.revisionName,status.traffic.url,status.url)' \
  | awk -F'\t' '$1 == "candidate" { print $2, $3, $4 }' > "$RUN_DIR/revision"
[[ -s "$RUN_DIR/revision" ]] || { echo "the service has no revision tagged 'candidate'"; exit 1; }
read -r revision candidate_url service_url < "$RUN_DIR/revision"
echo "revision: $revision"
echo "candidate: $candidate_url"
echo "service: $service_url"
