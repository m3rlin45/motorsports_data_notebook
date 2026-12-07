#!/usr/bin/env bash
# Deploys the image as a new revision that gets no traffic, reachable at an address of its own.
. cloud/deploy/steps/lib.sh
set -o pipefail

gcloud run deploy "$SERVICE" --project="$PROJECT_ID" --region="$REGION" --quiet \
  --image="$(cat "$RUN_DIR/image")" --no-traffic --tag=candidate

gcloud run services describe "$SERVICE" --project="$PROJECT_ID" --region="$REGION" --format=json \
  | python3 -c '
import json, sys

service = json.load(sys.stdin)
candidate = next(t for t in service["status"]["traffic"] if t.get("tag") == "candidate")
print(candidate["revisionName"], candidate["url"], service["status"]["url"])
' > "$RUN_DIR/revision"
read -r revision candidate_url service_url < "$RUN_DIR/revision"
echo "revision: $revision"
echo "candidate: $candidate_url"
echo "service: $service_url"
