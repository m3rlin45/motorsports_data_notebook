#!/usr/bin/env bash
# Checks the new revision before it gets any traffic: /version answers this commit and /health
# answers. A failed check leaves the traffic where it was.
. cloud/deploy/steps/lib.sh
set -o pipefail

read -r _ candidate_url _ < "$RUN_DIR/revision"

# The first request starts an instance: its time is the container's cold start (#435, to verify).
curl --silent --output /dev/null --max-time 60 \
  --write-out 'first request: %{http_code} in %{time_total} s\n' "$candidate_url/health" || true

wait_for_version "$candidate_url" 120
test "$(curl --silent --fail --max-time 30 "$candidate_url/health")" = '{"status":"ok"}'
echo "$candidate_url/health answers"
