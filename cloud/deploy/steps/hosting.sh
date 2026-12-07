#!/usr/bin/env bash
# Releases the page to Firebase Hosting (cloud/web/, and cloud/firebase.json's one rule, which
# passes every other path to the service), then asks the site for both.
#
# The CLI signs in as the build's own identity. No key or token is stored.
. cloud/deploy/steps/lib.sh
set -o pipefail

(cd cloud && npx --yes firebase-tools@15.38.1 deploy --only hosting \
  --project "$PROJECT_ID" --non-interactive)

site="https://$PROJECT_ID.web.app"
wait_for_version "$site" 120
page="$(curl --silent --fail --max-time 30 "$site/")"
grep --quiet '<title>Inferno Racing</title>' <<<"$page"
echo "$site/ shows the page"
