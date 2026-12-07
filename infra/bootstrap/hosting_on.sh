#!/usr/bin/env bash
# Turns a Hosting site back on after the off switch disabled it (#449 A5). Run from the operator's
# machine under the owner's Google login, once the cause of the traffic is known:
#
#   infra/bootstrap/hosting_on.sh staging|production
#
# The off switch releases the site as "disabled". This releases again the last version the site
# served before that. Until it is run, a deploy does not turn the site on either: the pipeline's
# hosting step stops while the site is disabled (cloud/deploy/steps/hosting.sh).

set -euo pipefail

case "${1:-}" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production) readonly PROJECT_ID="inferno-racing-prod" ;;
  *)
    sed -n '2,5p' "$0" | sed 's/^# \{0,1\}//'
    exit 2
    ;;
esac

# The project's default site has the project's id.
readonly API="https://firebasehosting.googleapis.com/v1beta1/sites/${PROJECT_ID}"

# The login's token is held in memory for this run and is never printed or written.
call() {
  local method="$1" url="$2"
  shift 2
  curl --silent --show-error --fail-with-body --request "$method" "$url" \
    --header "Authorization: Bearer $(gcloud auth print-access-token)" \
    --header "x-goog-user-project: ${PROJECT_ID}" \
    --header "Content-Type: application/json" "$@"
}

releases="$(call GET "${API}/releases?pageSize=25")"
if [[ "$(jq --raw-output '.releases[0].type // "-"' <<<"$releases")" != SITE_DISABLE ]]; then
  echo "${PROJECT_ID}: the site is not disabled"
  exit 0
fi

version="$(jq --raw-output '[.releases[] | select(.type != "SITE_DISABLE")][0].version.name // empty' <<<"$releases")"
[[ -n "$version" ]] || { echo "no earlier release to go back to: run a deploy"; exit 1; }

call POST "${API}/releases?versionName=${version}" \
  --data '{"message": "Turned back on by the operator"}' | jq --raw-output '"released: \(.name)"'
echo "${PROJECT_ID}: the site is on again"
