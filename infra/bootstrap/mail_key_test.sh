#!/usr/bin/env bash
# Tests mail_key.sh (#434 slice 5) against a stand-in for gcloud that keeps the secret's versions
# and their states: the key is read from standard input (the test feeds it through a pipe, which is
# what a terminal is not), checked before anything is asked, handed to gcloud on its standard input
# alone and printed nowhere; the versions enabled before the add are disabled after it, and the one
# added is not; a state is read in either letter case, a listing that lags is looked at again, and
# one that cannot be read is never taken for no version enabled; --check changes nothing and never
# reads a payload; staging and production each reach their own project alone, and only staging is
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

mkdir -p "$work/system" "$work/bin"
for tool in awk bash cat grep sed wc; do
  ln -s "$(command -v "$tool")" "$work/system/$tool"
done

cat > "$work/bin/gcloud" <<'STUB'
#!/usr/bin/env bash
printf 'gcloud %s\n' "$*" >> "$CALLS"
case "$1 $2 $3" in
  "secrets versions list")
    if [[ -n "${LIST_FAILS:-}" ]]; then
      echo "ERROR: (gcloud.secrets.versions.list) NOT_FOUND: Secret [resend-api-key] not found." >&2
      exit 1
    fi
    left="$(cat "$VERSIONS.left" 2> /dev/null || echo 0)"
    if [[ "$left" -gt 0 ]]; then
      echo $((left - 1)) > "$VERSIONS.left"
      if [[ -n "${LATE_FAILS:-}" ]]; then
        echo "ERROR: (gcloud.secrets.versions.list) UNAVAILABLE" >&2
        exit 1
      fi
      printf '%s\n' "${LATE_SHOWS-$(cat "$VERSIONS.old")}"
    elif [[ -n "${CAPITALS:-}" ]]; then
      awk '{ print toupper($0) }' "$VERSIONS"
    else
      cat "$VERSIONS"
    fi
    ;;
  "secrets versions add")
    cat > "$ADDED"
    if [[ -n "${ADD_FAILS:-}" ]]; then
      echo "ERROR: (gcloud.secrets.versions.add) PERMISSION_DENIED: Permission denied." >&2
      exit 1
    fi
    cat "$VERSIONS" > "$VERSIONS.old"
    echo "${LATE:-0}" > "$VERSIONS.left"
    next=$(($(wc -l < "$VERSIONS") + 1))
    printf '%s\tenabled\n' "$next" >> "$VERSIONS"
    echo "Created version [$next] of the secret [resend-api-key]." >&2
    if [[ -z "${ADD_UNNUMBERED:-}" ]]; then echo "$next"; fi
    ;;
  "secrets versions disable")
    if [[ "${DISABLE_FAILS:-}" == "$4" ]]; then
      echo "ERROR: (gcloud.secrets.versions.disable) FAILED_PRECONDITION" >&2
      exit 1
    fi
    if [[ -z "${DISABLE_IGNORED:-}" ]]; then
      awk -F'\t' -v OFS='\t' -v version="$4" '$1 == version { $2 = "disabled" } { print }' "$VERSIONS" > "$VERSIONS.new"
      cat "$VERSIONS.new" > "$VERSIONS"
    fi
    ;;
esac
STUB
# shellcheck disable=SC2016 # expanded by the stand-in, not here
printf '#!/usr/bin/env bash\nprintf "sleep %%s\\n" "$*" >> "$CALLS"\n' > "$work/bin/sleep"
chmod +x "$work/bin/"*

fresh() {
  printf '1\tdisabled\n2\tenabled\n3\tenabled\n' > "$work/versions"
  rm -f "$work/added" "$work/versions."*
  rm -rf "$work/tmp"
  mkdir "$work/tmp"
}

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
added_exactly() { [[ -e "$work/added" ]] && cmp --silent <(printf '%s' "$1") "$work/added"; }
enabled() { awk -F'\t' '$2 == "enabled" { printf "%s ", $1 }' "$work/versions"; }
times_called() { grep --count --fixed-strings -- "$1" "$work/calls" || true; }
calls_in_order() { sed 's/ --.*//' "$work/calls" | tr '\n' ';'; }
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
  called "gcloud secrets versions add resend-api-key --project=inferno-racing-staging --data-file=- --quiet --format=value(name.basename())"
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

fresh
printf '1\tdisabled\n' > "$work/versions"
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
expect "a version that cannot be disabled: says not to upload again" said "The key was added as version 4: do not upload it again."

fresh
DISABLE_IGNORED=yes expect "versions still enabled after the disables: fails" not run "$KEY" staging
expect "versions still enabled after the disables: says so" said "the latest version is not the only one enabled (latest: 4; enabled: 2 3 4)"

fresh
CAPITALS=yes expect "states in capitals: runs" run "$KEY" staging
expect "states in capitals: leaves the one added enabled alone" test "$(enabled)" = "4 "

for unread in $'3\tACTIVE' $'three\tenabled' "3" $'3\tenabled\tmore' $'2\tenabled\nWARNING: a line of something else'; do
  fresh
  printf '%s\n' "$unread" > "$work/versions"
  expect "a list that cannot be read before the add (${unread//[$'\t\n']/ }): fails" not run "$KEY" staging
  expect "  adds nothing" not called "versions add"
  expect "  says so" said "could not be read"
done

fresh
LATE=2 expect "a list that lags behind: runs" run "$KEY" staging
expect "a list that lags behind: is looked at until it catches up, and the key is added once" \
  test "$(calls_in_order)" = "gcloud secrets versions list resend-api-key;gcloud secrets versions add resend-api-key;gcloud secrets versions disable 2;gcloud secrets versions disable 3;gcloud secrets versions list resend-api-key;sleep 5;gcloud secrets versions list resend-api-key;sleep 5;gcloud secrets versions list resend-api-key;"
expect "a list that lags behind: says the one added is enabled" said "version 4 is the one enabled"

unconfirmed() {
  expect "$1: fails" not run "$KEY" production
  expect "$1: stops looking" test "$(times_called "versions list")" = 7
  expect "$1: says why" said "$2"
  expect "$1: says not to upload again" said "The key was added as version 4: do not upload it again."
  expect "$1: gives the check" said "infra/bootstrap/mail_key.sh production --check"
  expect "$1: never says it is the one enabled" never_said "is the one enabled"
  expect "$1: adds once" test "$(times_called "versions add")" = 1
  expect "$1: never prints the key" never_said "${KEY:3}"
}
fresh
LATE=99 unconfirmed "a list that never catches up" "(latest: 3; enabled: 2 3)"
fresh
LATE=99 LATE_SHOWS="" unconfirmed "a list that stays empty" "(latest: none; enabled: none)"
fresh
LATE=99 LATE_SHOWS=$'4\tACTIVE' unconfirmed "a list that cannot be read after the add" "could not be read"
fresh
LATE=99 LATE_FAILS=yes unconfirmed "a list that fails after the add" "could not be listed"

fresh
ADD_UNNUMBERED=yes expect "an add that gives no number: fails" not run "$KEY" staging
expect "an add that gives no number: disables nothing" not called "disable"
expect "an add that gives no number: says not to upload again" said "The key was added: do not upload it again."

fresh
expect "production: runs" run "$KEY"$'\n' production
expect "production: lists the versions, adds, disables the two enabled before, then lists again" \
  test "$(calls_in_order)" = "gcloud secrets versions list resend-api-key;gcloud secrets versions add resend-api-key;gcloud secrets versions disable 2;gcloud secrets versions disable 3;gcloud secrets versions list resend-api-key;"
expect "production: lists production's secret by number and state" \
  called "gcloud secrets versions list resend-api-key --project=inferno-racing-prod --format=value(name.basename(),state)"
expect "production: adds to production's secret from gcloud's standard input" \
  called "gcloud secrets versions add resend-api-key --project=inferno-racing-prod --data-file=- --quiet --format=value(name.basename())"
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

fresh
LIST_FAILS=yes expect "production before its slot exists: fails" not run "$KEY" production
expect "production before its slot exists: adds nothing" not called "versions add"
expect "production before its slot exists: says what gcloud said" said "NOT_FOUND"

checks_alone() {
  [[ "$(cat "$work/calls")" == "gcloud secrets versions list resend-api-key --project=$1 --format=value(name.basename(),state)" ]] && [[ ! -e "$work/added" ]]
}
for environment in "staging inferno-racing-staging" "production inferno-racing-prod"; do
  read -r name project <<< "$environment"
  for capitals in "" yes; do
    fresh
    printf '10\tenabled\n9\tdisabled\n8\tdestroyed\n' > "$work/versions"
    CAPITALS="$capitals" expect "--check, $name${capitals:+, states in capitals}: passes" run "$KEY" "$name" --check
    expect "  names the version" said "$project: resend-api-key: version 10 is the latest and the only one enabled."
    expect "  lists the versions and does nothing else" checks_alone "$project"
  done
done

check_fails() {
  fresh
  printf '%b' "$2" > "$work/versions"
  expect "--check, $1: fails" not run "" staging --check
  expect "  says so" said "$3"
  expect "  lists the versions and does nothing else" checks_alone inferno-racing-staging
}
check_fails "an earlier version enabled too" '2\tenabled\n1\tenabled\n' "(latest: 2; enabled: 2 1)"
check_fails "the latest version disabled" '2\tdisabled\n1\tenabled\n' "(latest: 2; enabled: 1)"
check_fails "no version enabled" '1\tdisabled\n' "(latest: 1; enabled: none)"
check_fails "no version" '' "(latest: none; enabled: none)"
check_fails "a list that cannot be read" '1\tACTIVE\n' "could not be read"
fresh
LIST_FAILS=yes expect "--check, versions that cannot be listed: fails" not run "" staging --check
expect "  says what gcloud said" said "NOT_FOUND"
expect "--check spelled wrong: refused" not run "$KEY" staging --chekc
expect "  asks nothing of Google Cloud" not called "gcloud"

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
