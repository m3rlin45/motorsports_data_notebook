#!/usr/bin/env bash
# Tests mail_key.sh (#434 slice 5) against a stand-in for gcloud that keeps the secret's versions
# and their states: the key is read from standard input (the test feeds it through a pipe, which is
# what a terminal is not), checked before anything is asked, handed to gcloud on its standard input
# alone and printed nowhere; the versions enabled before the add are disabled after it, and the one
# added is not; staging and production each reach their own project alone, and only staging is
# pointed at the proof (production's waits for its switch); anything else is refused before
# anything is asked. Stand-ins prove what the script asks for, not that Secret Manager then does it.
#
# It also holds every OpenTofu file to declaring no version of a secret, in any form: a version
# declared in OpenTofu (a resource, a data source or an ephemeral resource) would put the key's
# value in the state. A test of a plan cannot name a resource that is not declared, so this is
# where that rule is held.
#
#   infra/bootstrap/mail_key_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
ROOT="$(cd "$HERE/../.." && pwd)"
readonly ROOT
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly KEY="re_Planted1_kEy0aBcDeFgHiJkLmNoPqRsTuV"
failures=0

expect() {
  local what="$1"
  shift
  if "$@"; then
    echo "ok    $what"
  else
    echo "FAIL  $what"
    sed 's/^/        /' "$work/out"
    failures=$((failures + 1))
  fi
}

# The commands the script and the stand-ins need, and nothing else.
mkdir -p "$work/system" "$work/bin"
for tool in awk bash cat grep sed tr wc; do
  ln -s "$(command -v "$tool")" "$work/system/$tool"
done

# gcloud: the secret's versions are $VERSIONS, a line "NUMBER<tab>STATE" each. A list prints them
# (or with $LIST_FAILS fails); an add keeps what it read on its standard input in $ADDED and adds an
# enabled version (or with $ADD_FAILS fails); a disable disables the version (or fails for the
# version $DISABLE_FAILS names, or with $DISABLE_IGNORED says it did and does not).
cat > "$work/bin/gcloud" <<'STUB'
#!/usr/bin/env bash
printf 'gcloud %s\n' "$*" >> "$CALLS"
case "$1 $2 $3" in
  "secrets versions list")
    if [[ -n "${LIST_FAILS:-}" ]]; then
      echo "ERROR: (gcloud.secrets.versions.list) NOT_FOUND: Secret [resend-api-key] not found." >&2
      exit 1
    fi
    cat "$VERSIONS"
    ;;
  "secrets versions add")
    cat > "$ADDED"
    if [[ -n "${ADD_FAILS:-}" ]]; then
      echo "ERROR: (gcloud.secrets.versions.add) PERMISSION_DENIED: Permission denied." >&2
      exit 1
    fi
    next=$(($(wc -l < "$VERSIONS") + 1))
    printf '%s\tENABLED\n' "$next" >> "$VERSIONS"
    echo "Created version [$next] of the secret [resend-api-key]." >&2
    ;;
  "secrets versions disable")
    if [[ "${DISABLE_FAILS:-}" == "$4" ]]; then
      echo "ERROR: (gcloud.secrets.versions.disable) FAILED_PRECONDITION" >&2
      exit 1
    fi
    if [[ -z "${DISABLE_IGNORED:-}" ]]; then
      awk -F'\t' -v OFS='\t' -v version="$4" '$1 == version { $2 = "DISABLED" } { print }' "$VERSIONS" > "$VERSIONS.new"
      cat "$VERSIONS.new" > "$VERSIONS"
    fi
    ;;
esac
STUB
chmod +x "$work/bin/"*

# fresh: the secret has version 1 disabled and versions 2 and 3 enabled.
fresh() {
  printf '1\tDISABLED\n2\tENABLED\n3\tENABLED\n' > "$work/versions"
  rm -f "$work/added"
  rm -rf "$work/tmp"
  mkdir "$work/tmp"
}

# run INPUT ARGUMENT...: the script, given INPUT on its standard input as it is, with what it
# printed in $work/out.
run() {
  local input="$1"
  shift
  : > "$work/calls"
  printf '%s' "$input" | CALLS="$work/calls" VERSIONS="$work/versions" ADDED="$work/added" TMPDIR="$work/tmp" PATH="$work/bin:$work/system" \
    "$HERE/mail_key.sh" "$@" > "$work/out" 2>&1
}

called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
not() { ! "$@"; }
never_said() { not grep --quiet --fixed-strings -- "$1" "$work/out"; }
# added_exactly TEXT: gcloud's standard input held the text and nothing else, no line end after it.
added_exactly() { [[ -e "$work/added" ]] && cmp --silent <(printf '%s' "$1") "$work/added"; }
# enabled: the versions enabled now.
enabled() { awk -F'\t' '$2 == "ENABLED" { printf "%s ", $1 }' "$work/versions"; }
# the calls, in order, without their flags.
calls_in_order() { sed 's/ --.*//' "$work/calls" | tr '\n' ';'; }
# the key is in no file of the test's but gcloud's standard input, and in no temporary file.
kept_nowhere() {
  [[ "$(grep --recursive --files-with-matches --fixed-strings -- "$KEY" "$work" || true)" == "$work/added" ]] \
    && [[ -z "$(ls -A "$work/tmp")" ]]
}

fresh
expect "staging: runs, the key typed with its line end" run "$KEY"$'\n' staging
expect "staging: lists the versions, adds, disables the two enabled before, then lists again" \
  test "$(calls_in_order)" = "gcloud secrets versions list resend-api-key;gcloud secrets versions add resend-api-key;gcloud secrets versions disable 2;gcloud secrets versions disable 3;gcloud secrets versions list resend-api-key;"
expect "staging: lists by number and state" \
  called "gcloud secrets versions list resend-api-key --project=inferno-racing-staging --format=value(name.basename(),state)"
expect "staging: adds to staging's secret from gcloud's standard input" \
  called "gcloud secrets versions add resend-api-key --project=inferno-racing-staging --data-file=- --quiet"
expect "staging: hands gcloud the key and nothing else, no line end" added_exactly "$KEY"
expect "staging: disables version 2 of staging's secret" called "gcloud secrets versions disable 2 --secret=resend-api-key --project=inferno-racing-staging --quiet"
expect "staging: disables version 3" called "gcloud secrets versions disable 3 "
expect "staging: never disables the version already disabled" not called "disable 1 "
expect "staging: never disables the version it added" not called "disable 4 "
expect "staging: leaves the one added enabled alone" test "$(enabled)" = "4 "
expect "staging: says so" said "version 4 is the one enabled"
expect "staging: points at the proof" said "Prove it: infra/bootstrap/prove_mail.sh staging ADDRESS"
expect "staging: never reaches production's project" not called "inferno-racing-prod"
expect "staging: the key is in no call's arguments" not called "$KEY"
expect "staging: never prints the key" never_said "$KEY"
expect "staging: never prints the key's last part" never_said "${KEY:3}"
expect "staging: keeps the key in no file" kept_nowhere

fresh
expect "a key given with no line end: runs" run "$KEY" staging
expect "a key given with no line end: is the key" added_exactly "$KEY"

fresh
longest="re_$(printf 'a%.0s' $(seq 253))"
expect "the longest key taken (256): runs" run "$longest" staging
expect "the longest key taken: is added" added_exactly "$longest"

printf '1\tDISABLED\n' > "$work/versions"
expect "a secret with no version enabled: runs" run "$KEY" staging
expect "a secret with no version enabled: disables nothing" not called "disable"
expect "a secret with no version enabled: the one added is enabled" test "$(enabled)" = "2 "

for bad in "" "sk_live_0123456789" "re_" "RE_abc" "re_ab cd" "re_ab-cd" "re_ab.cd" $'re_ab\tcd' " $KEY" "re_$(printf 'a%.0s' $(seq 254))"; do
  fresh
  expect "not a key (${#bad} characters): refused" not run "$bad" staging
  expect "  says so" said "refused: what was given is not of the form a Resend key has"
  expect "  asks nothing of Google Cloud" not called "gcloud"
  if [[ ${#bad} -gt 3 ]]; then
    expect "  never prints it" never_said "$bad"
  fi
done

fresh
LIST_FAILS=yes expect "versions that cannot be listed: fails" not run "$KEY" staging
expect "versions that cannot be listed: adds nothing" not called "versions add"
expect "versions that cannot be listed: says what gcloud said" said "NOT_FOUND"

fresh
ADD_FAILS=yes expect "a key that is not added: fails" not run "$KEY" staging
expect "a key that is not added: disables nothing" not called "disable"
expect "a key that is not added: says what gcloud said" said "PERMISSION_DENIED"
expect "a key that is not added: never prints the key" never_said "$KEY"
expect "a key that is not added: versions as they were" test "$(enabled)" = "2 3 "

fresh
DISABLE_FAILS=3 expect "a version that cannot be disabled: fails" not run "$KEY" staging
expect "a version that cannot be disabled: says which" said "version 3, enabled before, could not be disabled"

fresh
DISABLE_IGNORED=yes expect "versions still enabled after the disables: fails" not run "$KEY" staging
expect "versions still enabled after the disables: says so" said "the enabled versions are not the one added alone (enabled: 2 3 4 )"

# Production's key is put in ahead of production's switch, as staging's is, into production's own
# project; nothing there reads or proves it until the switch, so the script does not point at the
# proof.
fresh
expect "production: runs" run "$KEY"$'\n' production
expect "production: lists the versions, adds, disables the two enabled before, then lists again" \
  test "$(calls_in_order)" = "gcloud secrets versions list resend-api-key;gcloud secrets versions add resend-api-key;gcloud secrets versions disable 2;gcloud secrets versions disable 3;gcloud secrets versions list resend-api-key;"
expect "production: lists production's secret by number and state" \
  called "gcloud secrets versions list resend-api-key --project=inferno-racing-prod --format=value(name.basename(),state)"
expect "production: adds to production's secret from gcloud's standard input" \
  called "gcloud secrets versions add resend-api-key --project=inferno-racing-prod --data-file=- --quiet"
expect "production: hands gcloud the key and nothing else, no line end" added_exactly "$KEY"
expect "production: disables version 2 of production's secret" called "gcloud secrets versions disable 2 --secret=resend-api-key --project=inferno-racing-prod --quiet"
expect "production: disables version 3 of production's secret" called "gcloud secrets versions disable 3 --secret=resend-api-key --project=inferno-racing-prod --quiet"
expect "production: never disables the version it added" not called "disable 4 "
expect "production: leaves the one added enabled alone" test "$(enabled)" = "4 "
expect "production: never reaches staging's project" not called "inferno-racing-staging"
expect "production: says the one added is enabled and that its proof waits for the switch" \
  said "inferno-racing-prod: resend-api-key: version 4 is the one enabled. Nothing reads it until production's switch is turned on, and its proof waits for the switch."
expect "production: does not point at the proof" never_said "prove_mail.sh"
expect "production: the key is in no call's arguments" not called "$KEY"
expect "production: never prints the key" never_said "$KEY"
expect "production: never prints the key's last part" never_said "${KEY:3}"
expect "production: keeps the key in no file" kept_nowhere

# Before the release that makes production's slot there is no secret: nothing is added.
fresh
LIST_FAILS=yes expect "production before its slot exists: fails" not run "$KEY" production
expect "production before its slot exists: adds nothing" not called "versions add"
expect "production before its slot exists: says what gcloud said" said "NOT_FOUND"

expect "no environment: refused" not run "$KEY"
expect "no environment: shows the usage" said "infra/bootstrap/mail_key.sh staging|production"
expect "no environment: asks nothing of Google Cloud" not called "gcloud"
expect "the key as an argument: refused" not run "" staging "$KEY"
expect "the key as an argument: asks nothing of Google Cloud" not called "gcloud"
expect "the key as an argument: never prints it" never_said "$KEY"
expect "the key as an argument to production: refused" not run "" production "$KEY"
expect "the key as an argument to production: asks nothing of Google Cloud" not called "gcloud"
expect "the key as an argument to production: never prints it" never_said "$KEY"
expect "an environment that is not one: refused" not run "$KEY" elsewhere
expect "an environment that is not one: asks nothing of Google Cloud" not called "gcloud"

# --- No version of a secret in OpenTofu -------------------------------------------------------------

# declares_a_version FOLDER: an OpenTofu file under it declares a version of a secret, as a
# resource, a data source or an ephemeral resource.
declares_a_version() {
  grep --recursive --quiet --extended-regexp --include='*.tf' --include='*.tftest.hcl' --exclude-dir=.terraform -- \
    '^[[:space:]]*(resource|data|ephemeral)[[:space:]]+"google_secret_manager_(regional_)?secret_version' "$1"
}

: > "$work/out"
expect "no OpenTofu file declares a version of a secret" not declares_a_version "$ROOT/infra"
expect "  and the secret is declared, so the rule is about something" \
  grep --quiet --fixed-strings 'resource "google_secret_manager_secret" "mail_key"' "$ROOT/infra/modules/platform/sign_in.tf"
mkdir -p "$work/planted"
for planted in \
  'resource "google_secret_manager_secret_version" "key" {' \
  '  data "google_secret_manager_secret_version" "key" {' \
  'data "google_secret_manager_secret_version_access" "key" {' \
  'ephemeral "google_secret_manager_secret_version" "key" {' \
  'resource "google_secret_manager_regional_secret_version" "key" {'; do
  printf '# a file\n%s\n}\n' "$planted" > "$work/planted/main.tf"
  expect "  a planted one is found: ${planted}" declares_a_version "$work/planted"
done
printf '# A version declared here would put the key in the state: no google_secret_manager_secret_version.\n' > "$work/planted/main.tf"
expect "  a comment that names one is not a declaration" not declares_a_version "$work/planted"

if [[ "$failures" -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
