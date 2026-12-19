#!/usr/bin/env bash
# Tests policies.sh (#647) against a stand-in for gcloud: each policy is said to be limited (with
# its rules), in effect unlimited, or not read, and a refusal or a failure is never shown as a
# policy that is not set; it ends with a failure when any could not be read; each environment
# reads its own project alone, every call is a read of a policy in effect, and anything else is
# refused before anything is asked. Stand-ins prove what the script says of an answer, not what the
# Organization holds.
#
#   infra/bootstrap/policies_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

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

# The commands the script and the stand-in need, and nothing else.
mkdir -p "$work/system" "$work/bin"
for tool in bash cat grep mktemp rm sed tr; do
  ln -s "$(command -v "$tool")" "$work/system/$tool"
done

# gcloud: a policy named in $REFUSED is refused as Google refuses it; one in $SILENT fails with no
# message; one in $LIMITED has a list of allowed values; one in $ENFORCED is enforced; one in
# $EMPTY has no rules at all, which gcloud prints as null; one in $NOISY is not set and has a
# warning written beside the answer, as gcloud does on its standard error. Any other reads as a policy that is not set does: a boolean one
# (iam.*, run.*, cloudbuild.*) as not enforced, a list one as everything allowed.
cat > "$work/bin/gcloud" <<'STUB'
#!/usr/bin/env bash
printf 'gcloud %s\n' "$*" >> "$CALLS"
constraint="$4"
has() { [[ " ${!1:-} " == *" $constraint "* ]]; }
if has REFUSED; then
  echo "ERROR: (gcloud.org-policies.describe) PERMISSION_DENIED: Permission 'orgpolicy.policy.get' denied on resource '//orgpolicy.googleapis.com/projects/p/policies/${constraint}' (or it may not exist). Remediate access with this Troubleshooter URL - https://example.invalid . This command is authenticated as someone." >&2
  exit 1
elif has SILENT; then
  exit 1
elif has LIMITED; then
  printf 'spec:\n  rules:\n  - values:\n      allowedValues:\n      - in:planted-locations\n'
elif has ENFORCED; then
  printf 'spec:\n  rules:\n  - enforce: true\n'
elif has EMPTY; then
  echo "  null"
else
  if has NOISY; then echo "WARNING: a notice from gcloud, not a rule" >&2; fi
  case "$constraint" in
    iam.* | run.* | cloudbuild.*) printf 'spec:\n  rules:\n  - enforce: false\n' ;;
    *) printf 'spec:\n  rules:\n  - allowAll: true\n' ;;
  esac
fi
STUB
chmod +x "$work/bin/gcloud"

# Runs the script with the stand-in, keeping what it printed, its exit status and the calls.
run() {
  : > "$work/calls"
  set +e
  env -i PATH="$work/bin:$work/system" CALLS="$work/calls" \
    REFUSED="${REFUSED:-}" SILENT="${SILENT:-}" LIMITED="${LIMITED:-}" ENFORCED="${ENFORCED:-}" \
    EMPTY="${EMPTY:-}" NOISY="${NOISY:-}" "$HERE/policies.sh" "$@" > "$work/out" 2>&1
  status=$?
  set -e
}

said() { grep -qxF -- "$1" "$work/out"; }
exited() { [[ $status -eq $1 ]]; }
calls() { [[ "$(grep -c . "$work/calls")" -eq "$1" ]]; }
# What the script said of one constraint: the lines from its own heading to the next.
of() {
  sed -n "/^-- $1\$/,/^-- /p" "$work/out" | sed '1d;/^-- /d'
}
says_of() { grep -qxF -- "$2" <<<"$(of "$1")"; }
says_not_of() { ! grep -qF -- "$2" <<<"$(of "$1")"; }
# A pattern (grep -E) that every call matches, that a count of the calls match, or that nothing the
# script said matches.
every_call_matches() { ! grep -qvE -- "$1" "$work/calls"; }
calls_matching() { [[ "$(grep -cE -- "$2" "$work/calls" || true)" -eq "$1" ]]; }
says_nowhere() { ! grep -qE -- "$1" "$work/out"; }

readonly ALL="iam.allowedPolicyMemberDomains run.managed.requireInvokerIam
iam.workloadIdentityPoolProviders iam.disableServiceAccountKeyCreation
iam.automaticIamGrantsForDefaultServiceAccounts cloudbuild.useBuildServiceAccount
storage.retentionPolicySeconds gcp.restrictServiceUsage gcp.resourceLocations"
readonly UNSET="   no limit in effect (not set, or set to the default)"

# Nothing set: every policy is read, and each says so.
run production
expect "nothing set: ends well" exited 0
expect "nothing set: one read for each of the nine" calls 9
for constraint in $ALL; do
  expect "nothing set: $constraint is shown as no limit" says_of "$constraint" "$UNSET"
done
expect "nothing set: says all were read" said "All 9 read."
expect "production: reads production's project alone" every_call_matches " --project=inferno-racing-prod "
expect "every call is a read of the policy in effect" \
  every_call_matches "^gcloud --quiet org-policies describe [a-zA-Z.]+ --project=[a-z-]+ --effective --format=yaml\(spec\.rules\)$"
expect "the need of the retention policy is shown" said "   needed: a retention period of 365 days, the ledger's"
expect "  and of the services' policy" said "   needed: sqladmin, cloudscheduler and iap allowed"
expect "  and of the locations' policy" said "   needed: asia-northeast1 allowed"

run staging
expect "staging: reads staging's project alone" every_call_matches " --project=inferno-racing-staging "
expect "  once for each of the nine" calls_matching 9 " --project=inferno-racing-staging "

# A refusal is not a policy that is not set.
REFUSED="storage.retentionPolicySeconds" run production
expect "refused: ends with a failure" exited 1
expect "refused: the refusal is said, with Google's reason and no more" \
  says_of storage.retentionPolicySeconds "   COULD NOT BE READ: PERMISSION_DENIED: Permission 'orgpolicy.policy.get' denied on resource '//orgpolicy.googleapis.com/projects/p/policies/storage.retentionPolicySeconds' (or it may not exist)."
expect "refused: it is not shown as no limit" says_not_of storage.retentionPolicySeconds "no limit"
expect "refused: the others are still read" calls 9
expect "refused: the one after it is still shown" says_of gcp.restrictServiceUsage "$UNSET"
expect "refused: says how many are unknown" said "1 of 9 could not be read: whether they are set is unknown."
expect "refused: does not say all were read" says_nowhere "^All "

# Every policy refused, as the builders' account is refused production's.
REFUSED="$(tr '\n' ' ' <<<"$ALL")" run production
expect "all refused: ends with a failure" exited 1
expect "all refused: nothing is shown as no limit" says_nowhere "no limit"
expect "all refused: says all nine are unknown" said "9 of 9 could not be read: whether they are set is unknown."

# A failure with no message is not a policy that is not set either.
SILENT="gcp.resourceLocations" run production
expect "silent failure: ends with a failure" exited 1
expect "silent failure: is said to be unread" \
  says_of gcp.resourceLocations "   COULD NOT BE READ: gcloud failed with no message"

# A limit is shown with its rules.
LIMITED="gcp.resourceLocations" ENFORCED="run.managed.requireInvokerIam" EMPTY="gcp.restrictServiceUsage" run production
expect "limited: ends well" exited 0
expect "limited: a list is shown as a limit" says_of gcp.resourceLocations "   limited, in effect:"
expect "limited: with its values" says_of gcp.resourceLocations "           - in:planted-locations"
expect "limited: an enforced one is shown as a limit" says_of run.managed.requireInvokerIam "       - enforce: true"
expect "limited: no rules at all is no limit" says_of gcp.restrictServiceUsage "$UNSET"

# A warning beside an answer is not a rule.
NOISY="gcp.resourceLocations" run production
expect "warned: ends well" exited 0
expect "warned: a policy that is not set is still shown as no limit" says_of gcp.resourceLocations "$UNSET"
expect "warned: the warning is not shown as its rules" says_not_of gcp.resourceLocations "WARNING"

# Anything else is refused before anything is asked.
for wrong in "" staging2 Production; do
  run "$wrong"
  expect "'${wrong}': refused" exited 2
  expect "'${wrong}': shows the usage" said "infra/bootstrap/policies.sh staging|production"
  expect "'${wrong}': asks nothing" calls 0
done

# The bootstrap shows them as its last step, and goes on when some could not be read.
# shellcheck disable=SC2016 # the line as bootstrap.sh has it, not expanded
expect "bootstrap.sh runs it" grep -qF 'if ! "${HERE}/policies.sh" "$ENVIRONMENT"; then' "$HERE/bootstrap.sh"

if [[ $failures -gt 0 ]]; then
  echo "$failures failed"
  exit 1
fi
echo "all passed"
