#!/usr/bin/env bash
# Releases each Hosting site of the environment (cloud/firebase.json: a site's page, and its one
# rule, which passes every other path to the service it is in front of), then asks each site for
# both: its page, and its own service behind it.
#
# The CLI signs in as the build's own identity. No key or token is stored.
. cloud/deploy/steps/lib.sh
set -o pipefail

sites="$(read_list sites)"

# A site the off switch has disabled stays off until the operator turns it back on (#449 A5):
# a deploy must not do that by itself, while the traffic that tripped the switch may still be
# there. The switch disables every site together, so one site off stops the release of all.
token="$(curl --silent --fail --header 'Metadata-Flavor: Google' \
  'http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token' \
  | node --print 'JSON.parse(require("fs").readFileSync(0, "utf8")).access_token')"
for entry in $sites; do
  site="${entry#*=}"
  latest="$(curl --silent --fail --header "Authorization: Bearer $token" \
    "https://firebasehosting.googleapis.com/v1beta1/sites/$site/releases?pageSize=1" \
    | node --print '(JSON.parse(require("fs").readFileSync(0, "utf8")).releases ?? [{}])[0].type ?? "none"')"
  if [[ "$latest" == SITE_DISABLE ]]; then
    unset token
    echo "the off switch has disabled $site: turn the sites back on with infra/bootstrap/hosting_on.sh"
    exit 1
  fi
done
unset token

# Which site each target means here, in the file where the CLI looks for it, and the targets to
# release. ($sites is split into words on purpose.)
# shellcheck disable=SC2086
node --eval '
  const [project, ...entries] = process.argv.slice(1);
  const hosting = Object.fromEntries(entries.map((entry) => entry.split("=")).map(([target, site]) => [target, [site]]));
  console.log(JSON.stringify({ targets: { [project]: { hosting } } }, null, 2));
' "$PROJECT_ID" $sites > cloud/.firebaserc
only=""
for entry in $sites; do
  only="${only:+$only,}hosting:${entry%%=*}"
done

# Staging's logo and icons, in green, take the place of the sites' own.
if [[ "$ENVIRONMENT" == staging ]]; then
  cp -R cloud/staging/. cloud/
fi

(cd cloud/race && npm ci --ignore-scripts && npm run build)
(cd cloud && npx --yes firebase-tools@15.38.1 deploy --only "$only" \
  --project "$PROJECT_ID" --non-interactive)

for entry in $sites; do
  target="${entry%%=*}"
  site="https://${entry#*=}.web.app"
  wait_for_version "$site" 120
  if ! serves "$site" "$target"; then
    echo "$site/health does not answer as $target"
    exit 1
  fi
  echo "$site reaches $target"

  public="$(node --print 'JSON.parse(require("fs").readFileSync("cloud/firebase.json", "utf8")).hosting.find((entry) => entry.target === process.argv[1]).public' "$target")"
  for file in "cloud/$public"/*.html; do
    name="$(basename "$file" .html)"
    path="/$name"
    if [[ "$name" == index ]]; then path="/"; fi
    title="$(grep --only-matching '<title>[^<]*</title>' "$file")"
    page="$(curl --silent --fail --max-time 30 "$site$path")"
    grep --quiet --fixed-strings "$title" <<<"$page"
    echo "$site$path shows the page ($title)"
  done
done
