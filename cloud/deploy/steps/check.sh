#!/usr/bin/env bash
# Checks each service's new revision before any gets traffic: /version answers this commit and
# /health answers as that service, so that a revision started by another service's command does
# not pass. A failed check, of any one of them, leaves the traffic of all where it was.
#
# A service behind Identity-Aware Proxy (the master tool) is asked through IAP, with a token the
# pipeline signs (lib.sh, authorization); asked with none it must be refused, so that a revision
# IAP does not hold never gets traffic.
. cloud/deploy/steps/lib.sh
set -o pipefail

services="$(read_list services)"
behind="$(iap)"

for service in $services; do
  read -r _ candidate_url _ < "$RUN_DIR/revision.$service"

  header=""
  if [[ " $behind " == *" $service "* ]]; then
    # With no token: IAP's refusal or its sign-in page, never the service's answer.
    unasked="$(curl --silent --output /dev/null --max-time 60 --write-out '%{http_code}' "$candidate_url/health" || true)"
    echo "$service: asked with no token: $unasked"
    if [[ "$unasked" == 2* ]]; then
      echo "$candidate_url/health answers with no token: IAP does not hold it"
      exit 1
    fi
    header="$(authorization "$service" "$candidate_url")"
    trap 'rm -f "$header"' EXIT
  fi

  # The first request starts an instance: its time is the container's cold start (#435, to verify).
  curl --silent --output /dev/null --max-time 60 ${header:+--header "@$header"} \
    --write-out "$service: first request: %{http_code} in %{time_total} s\n" "$candidate_url/health" || true

  wait_for_version "$candidate_url" 120 "$header"
  if ! serves "$candidate_url" "$service" "$header"; then
    echo "$candidate_url/health does not answer as $service"
    exit 1
  fi
  echo "$candidate_url/health answers as $service"
  [[ -z "$header" ]] || rm -f "$header"
done
