#!/usr/bin/env bash
# Turns the Hosting sites back on after the off switch disabled them (#449 A5). Run from the
# operator's machine under the owner's Google login, once the cause of the traffic is known:
#
#   infra/bootstrap/hosting_on.sh staging|production
#
# The off switch releases every site of the project as "disabled". This releases again, on each
# site that is disabled, the last version it served before that. Until it is run, a deploy does not
# turn a site on either: the pipeline's hosting step stops while one is disabled
# (cloud/deploy/steps/hosting.sh).

set -euo pipefail

case "${1:-}" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production) readonly PROJECT_ID="inferno-racing-prod" ;;
  *)
    sed -n '2,5p' "$0" | sed 's/^# \{0,1\}//'
    exit 2
    ;;
esac

readonly API="https://firebasehosting.googleapis.com/v1beta1"

# The login's token is held in memory for this run and is never printed or written.
call() {
  local method="$1" url="$2"
  shift 2
  curl --silent --show-error --fail-with-body --request "$method" "$url" \
    --header "Authorization: Bearer $(gcloud auth print-access-token)" \
    --header "x-goog-user-project: ${PROJECT_ID}" \
    --header "Content-Type: application/json" "$@"
}

# Every site of the project: the default one, whose id is the project's, and any other.
sites="$(call GET "${API}/projects/${PROJECT_ID}/sites" | jq --raw-output '.sites[]?.name | sub(".*/"; "")')"
[[ -n "$sites" ]] || { echo "${PROJECT_ID}: no Hosting site"; exit 1; }

left=0
for site in $sites; do
  releases="$(call GET "${API}/sites/${site}/releases?pageSize=25")"
  if [[ "$(jq --raw-output '.releases[0].type // "-"' <<<"$releases")" != SITE_DISABLE ]]; then
    echo "${site}: not disabled"
    continue
  fi

  version="$(jq --raw-output '[.releases[] | select(.type != "SITE_DISABLE")][0].version.name // empty' <<<"$releases")"
  if [[ -z "$version" ]]; then
    echo "${site}: no earlier release to go back to: run a deploy"
    left=1
    continue
  fi

  call POST "${API}/sites/${site}/releases?versionName=${version}" \
    --data '{"message": "Turned back on by the operator"}' | jq --raw-output '"released: \(.name)"'
  echo "${site}: on again"
done
exit "$left"
