#!/usr/bin/env bash
# Tests master_access.sh against a stand-in for gcloud: what it asks, and that it never prints the
# address it is given, not even in what gcloud answers. A stand-in proves what the script asks for,
# not that IAP then does it.
#
#   infra/bootstrap/master_access_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly ADDRESS="owner@example.com"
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
for tool in bash cat grep sed; do
  ln -s "$(command -v "$tool")" "$work/system/$tool"
done

cat > "$work/bin/gcloud" <<'STUB'
#!/usr/bin/env bash
echo "gcloud $*" >> "$CALLS"
case "$1 $2 $3" in
  "config get-value account") [[ -n "${ACCOUNT:-}" ]] && echo "$ACCOUNT" || echo "(unset)" ;;
  "iap web add-iam-policy-binding" | "iap web remove-iam-policy-binding" | \
    "iam service-accounts add-iam-policy-binding" | "iam service-accounts remove-iam-policy-binding")
    member=""
    for argument in "$@"; do [[ "$argument" != --member=* ]] || member="${argument#--member=}"; done
    if [[ "${FAILS:-}" == yes || "${FAILS:-}" == "$1" ]]; then
      echo "ERROR: (gcloud.$1.$2.$3) PERMISSION_DENIED: $member" >&2
      exit 1
    fi
    printf 'bindings:\n- members:\n  - %s\n  role: roles/iap.httpsResourceAccessor\netag: x\n' "$member"
    echo "Updated IAM policy for cloud run service [master]." >&2
    ;;
esac
STUB
chmod +x "$work/bin/"*

run() {
  : > "$work/calls"
  CALLS="$work/calls" PATH="$work/bin:$work/system" "$HERE/master_access.sh" "$@" > "$work/out" 2>&1
}

called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
not() { ! "$@"; }

export ACCOUNT="$ADDRESS"

expect "grant: grants the signed-in account" run grant staging
expect "grant: IAP's web user role, on the master service alone, in Tokyo" \
  called "gcloud iap web add-iam-policy-binding --project=inferno-racing-staging --resource-type=cloud-run --service=master --region=asia-northeast1 --member=user:$ADDRESS --role=roles/iap.httpsResourceAccessor --condition=None --quiet"
expect "grant: says so" said "inferno-racing-staging: the person may pass IAP to the master tool"
expect "grant: never prints the address, nor the policy gcloud answers" not said "$ADDRESS"
expect "grant: asks nothing of the project's own policy" not called "projects add-iam-policy-binding"
expect "grant: gives a person no right on a service account" not called "iam service-accounts"

expect "grant ADDRESS: grants the address given" run grant production other@example.com
expect "grant ADDRESS: on production" called "--project=inferno-racing-prod "
expect "grant ADDRESS: as a user" called "--member=user:other@example.com "
expect "grant ADDRESS: never prints it" not said "other@example.com"

expect "revoke: removes the binding" run revoke staging
expect "revoke: of the same role, on the same service" \
  called "gcloud iap web remove-iam-policy-binding --project=inferno-racing-staging --resource-type=cloud-run --service=master --region=asia-northeast1 --member=user:$ADDRESS --role=roles/iap.httpsResourceAccessor --condition=None --quiet"
expect "revoke: says so" said "the person may no longer pass IAP to the master tool"
expect "revoke: never prints the address" not said "$ADDRESS"

expect "grant ADDRESS: an address in capitals is taken in lower case, as IAM prints it" run grant staging Other@Example.COM
expect "  and granted so" called "--member=user:other@example.com "
expect "  and printed in neither form" not said "other@example.com"
expect "  nor as given" not said "Other@Example.COM"
FAILS=yes expect "  a refusal of gcloud's" not run grant staging Other@Example.COM
expect "  masks it as gcloud prints it" said "PERMISSION_DENIED: user:the person's address"
expect "  in neither form" not said "other@example.com"

ask() {
  : > "$work/calls"
  printf '%s\n' "$1" | CALLS="$work/calls" PATH="$work/bin:$work/system" "$HERE/master_access.sh" grant staging ask > "$work/out" 2>&1
}
expect "grant ask: grants the address typed at the prompt" ask Asked@Example.com
expect "  in lower case" called "--member=user:asked@example.com "
expect "  never printing it" not said "asked@example.com"
expect "grant ask: nothing typed is refused" not ask ""
expect "  and nothing is granted" not called "iap web"

FAILS=yes expect "grant: a refusal of gcloud's fails the run" not run grant staging
expect "grant: what gcloud said is shown" said "PERMISSION_DENIED: user:the person's address"
expect "grant: without the address" not said "$ADDRESS"
FAILS=yes expect "revoke: a refusal of gcloud's fails the run" not run revoke staging
expect "revoke: without the address" not said "$ADDRESS"

readonly ROBOT="robot@project.iam.gserviceaccount.com"
readonly THROUGH="--project=inferno-racing-staging --resource-type=cloud-run --service=master --region=asia-northeast1 --member=serviceAccount:$ROBOT --role=roles/iap.httpsResourceAccessor --condition=None --quiet"
readonly SIGNS="$ROBOT --project=inferno-racing-staging --member=serviceAccount:$ROBOT --role=roles/iam.serviceAccountTokenCreator --condition=None --quiet"

expect "grant staging: a service account is granted" run grant staging "$ROBOT"
expect "  IAP's web user role, as a service account" called "gcloud iap web add-iam-policy-binding $THROUGH"
expect "  and the right to sign as itself" called "gcloud iam service-accounts add-iam-policy-binding $SIGNS"
expect "  saying so" said "inferno-racing-staging: the service account may pass IAP to the master tool"
expect "  never printing it" not said "$ROBOT"
ACCOUNT="$ROBOT" expect "grant staging: the signed-in account may be a service account" run grant staging
expect "  and is granted as one" called "gcloud iap web add-iam-policy-binding $THROUGH"
expect "revoke staging: a service account's grants are removed" run revoke staging "$ROBOT"
expect "  IAP's" called "gcloud iap web remove-iam-policy-binding $THROUGH"
expect "  and the right to sign as itself" called "gcloud iam service-accounts remove-iam-policy-binding $SIGNS"
expect "  never printing it" not said "$ROBOT"
FAILS=iap expect "revoke staging: a refusal of the first fails the run" not run revoke staging "$ROBOT"
expect "  without the address" said "PERMISSION_DENIED: serviceAccount:the service account's address"
expect "  in any line" not said "$ROBOT"
expect "  and the second is still removed" called "gcloud iam service-accounts remove-iam-policy-binding $SIGNS"
FAILS=iam expect "grant staging: a refusal of the second fails the run" not run grant staging "$ROBOT"
expect "  without the address" not said "$ROBOT"
expect "  and it is not said to pass" not said "may pass IAP"

for action in grant revoke; do
  expect "$action production: a service account is refused" not run "$action" production "$ROBOT"
  expect "  saying why" said "outside staging the grant is a person's"
  expect "  and nothing is asked" not called "gcloud"
done
expect "a name that is not an address is refused" not run grant staging owner
expect "  and nothing is granted" not called "iap web"
ACCOUNT="" expect "with nobody signed in and no address, refused" not run grant staging
expect "  and nothing is granted" not called "iap web"
expect "an environment that is not one is refused" not run grant elsewhere
expect "an action that is not one is refused" not run make staging
expect "  and nothing is asked" not called "gcloud"

if [[ "$failures" -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
