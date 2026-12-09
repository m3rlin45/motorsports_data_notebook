#!/usr/bin/env bash
# Checks each service's new revision before any gets traffic: /version answers this commit and
# /health answers as that service, so that a revision started by another service's command does
# not pass. A failed check, of any one of them, leaves the traffic of all where it was.
. cloud/deploy/steps/lib.sh
set -o pipefail

services="$(read_list services)"

for service in $services; do
  read -r _ candidate_url _ < "$RUN_DIR/revision.$service"

  # The first request starts an instance: its time is the container's cold start (#435, to verify).
  curl --silent --output /dev/null --max-time 60 \
    --write-out "$service: first request: %{http_code} in %{time_total} s\n" "$candidate_url/health" || true

  wait_for_version "$candidate_url" 120
  if ! serves "$candidate_url" "$service"; then
    echo "$candidate_url/health does not answer as $service"
    exit 1
  fi
  echo "$candidate_url/health answers as $service"
done
