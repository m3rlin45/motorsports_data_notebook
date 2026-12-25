#!/usr/bin/env bash
# Checks each service's new revision before any gets traffic: /version answers this commit and
# /health answers as that service, so that a revision started by another service's command does
# not pass. A failed check, of any one of them, leaves the traffic of all where it was.
#
# A service behind Identity-Aware Proxy (the master tool) is asked through IAP, with a token the
# pipeline signs (lib.sh, authorization); asked with none it must be refused by IAP itself, so that
# a revision IAP does not hold never gets traffic. Cloud Run's own invoker check refuses a request
# with no token too (403), which proves only that the revision is not public: IAP's refusal is a
# 401, a 302 to Google's sign-in, or any answer that carries IAP's header
# x-goog-iap-generated-response. A private service (the parser, the worker) is asked with an identity
# token; asked with none, Cloud Run must refuse it (403).
. cloud/deploy/steps/lib.sh
set -o pipefail

services="$(read_list services)"
behind="$(iap)"
hidden="$(private)"

for service in $services; do
  read -r _ candidate_url service_url < "$RUN_DIR/revision.$service"

  header=""
  if [[ " $behind " == *" $service "* ]]; then
    unasked_headers="$RUN_DIR/unasked.$service"
    unasked="$(curl --silent --output /dev/null --dump-header "$unasked_headers" --max-time 60 \
      --write-out '%{http_code} %{redirect_url}' "$candidate_url/health" || true)"
    unasked_code="${unasked%% *}"
    unasked_to="${unasked#* }"
    echo "$service: asked with no token: $unasked_code"
    if grep --quiet --ignore-case '^x-goog-iap-generated-response:' "$unasked_headers" 2>/dev/null; then
      echo "$service: the refusal is IAP's (its header)"
    elif [[ "$unasked_code" == 401 ]]; then
      echo "$service: the refusal is IAP's (401)"
    elif [[ "$unasked_code" == 302 && "$unasked_to" == https://accounts.google.com/* ]]; then
      echo "$service: the refusal is IAP's (to Google's sign-in)"
    else
      rm -f "$unasked_headers"
      echo "$candidate_url/health is not refused by IAP when asked with no token: IAP does not hold it"
      exit 1
    fi
    rm -f "$unasked_headers"
  elif [[ " $hidden " == *" $service "* ]]; then
    unasked_code="$(curl --silent --output /dev/null --max-time 60 --write-out '%{http_code}' "$candidate_url/health" || true)"
    if [[ "$unasked_code" != 403 ]]; then
      echo "$candidate_url/health answers $unasked_code, not 403, when asked with no token: $service is not private"
      exit 1
    fi
    echo "$service: refused with no token (403)"
  fi
  header="$(authorization "$service" "$candidate_url" "$service_url")"
  trap 'rm -f "$header"' EXIT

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
