#!/usr/bin/env bash
# Shows the Organization's policies in effect on an environment's project, and changes nothing
# (#647). bootstrap.sh runs it as its last step; it can be run alone, under any login that may read
# them (the owner's), before a release that asks the project for something new:
#
#   infra/bootstrap/policies.sh staging|production
#
# Each policy is one of three things, said plainly: limited (its rules are shown); no limit in
# effect (not set, or set to what is allowed when nothing is set); or could not be read, which says
# nothing about whether it is set. It ends with a failure when any could not be read.

set -euo pipefail

case "${1:-}" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production) readonly PROJECT_ID="inferno-racing-prod" ;;
  *)
    sed -n '6p' "$0" | sed 's/^#[[:space:]]*//'
    exit 2
    ;;
esac

readonly CONSTRAINTS=(
  "iam.allowedPolicyMemberDomains|"
  "run.managed.requireInvokerIam|"
  "iam.workloadIdentityPoolProviders|"
  "iam.disableServiceAccountKeyCreation|"
  "iam.automaticIamGrantsForDefaultServiceAccounts|"
  "cloudbuild.useBuildServiceAccount|"
  "storage.retentionPolicySeconds|a retention period of 365 days, the ledger's"
  "gcp.restrictServiceUsage|sqladmin, cloudscheduler and iap allowed"
  "gcp.resourceLocations|asia-northeast1 allowed"
)

errors="$(mktemp)"
readonly errors
trap 'rm -f "$errors"' EXIT

unread=0
for entry in "${CONSTRAINTS[@]}"; do
  constraint="${entry%%|*}"
  needs="${entry#*|}"
  printf -- '-- %s\n' "$constraint"
  [[ -z "$needs" ]] || printf '   needed: %s\n' "$needs"
  if ! rules="$(gcloud --quiet org-policies describe "$constraint" --project="$PROJECT_ID" \
    --effective --format='yaml(spec.rules)' 2>"$errors")"; then
    reason="$(grep -m1 '^ERROR' "$errors" | sed 's/^ERROR: ([^)]*) //; s/ Remediate access.*//; s/ This command is.*//' || true)"
    echo "   COULD NOT BE READ: ${reason:-gcloud failed with no message}"
    unread=$((unread + 1))
    continue
  fi
  case "$(tr -d '[:space:]' <<<"$rules")" in
    "" | "null" | "spec:{}" | "spec:null" | "spec:rules:[]" | "spec:rules:-allowAll:true" | "spec:rules:-enforce:false")
      echo "   no limit in effect (not set, or set to the default)"
      ;;
    *)
      echo "   limited, in effect:"
      while IFS= read -r line; do printf '     %s\n' "$line"; done <<<"$rules"
      ;;
  esac
done

if [[ $unread -gt 0 ]]; then
  echo "${unread} of ${#CONSTRAINTS[@]} could not be read: whether they are set is unknown."
  exit 1
fi
echo "All ${#CONSTRAINTS[@]} read."
