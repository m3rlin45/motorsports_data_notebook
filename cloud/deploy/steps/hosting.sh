#!/usr/bin/env bash
# Releases the page to Firebase Hosting (cloud/web/, and cloud/firebase.json's one rule, which
# passes every other path to the service), then asks the site for both.
#
# The CLI signs in as the build's own identity. No key or token is stored.
. cloud/deploy/steps/lib.sh
set -o pipefail

# A site the off switch has disabled stays off until the operator turns it back on (#449 A5):
# a deploy must not do that by itself, while the traffic that tripped the switch may still be there.
token="$(curl --silent --fail --header 'Metadata-Flavor: Google' \
  'http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token' \
  | node --print 'JSON.parse(require("fs").readFileSync(0, "utf8")).access_token')"
latest="$(curl --silent --fail --header "Authorization: Bearer $token" \
  "https://firebasehosting.googleapis.com/v1beta1/sites/$PROJECT_ID/releases?pageSize=1" \
  | node --print '(JSON.parse(require("fs").readFileSync(0, "utf8")).releases ?? [{}])[0].type ?? "none"')"
unset token
if [[ "$latest" == SITE_DISABLE ]]; then
  echo "the off switch has disabled the site: turn it back on with infra/bootstrap/hosting_on.sh"
  exit 1
fi

(cd cloud && npx --yes firebase-tools@15.38.1 deploy --only hosting \
  --project "$PROJECT_ID" --non-interactive)

site="https://$PROJECT_ID.web.app"
wait_for_version "$site" 120
page="$(curl --silent --fail --max-time 30 "$site/")"
grep --quiet '<title>Inferno Racing</title>' <<<"$page"
echo "$site/ shows the page"
