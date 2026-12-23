#!/usr/bin/env bash
# Makes the project an environment's parser runs in (#437), once and by hand. Run from the operator's
# machine under the owner's Google login:
#
#   infra/bootstrap/parser_project.sh staging|production --organization ORG_ID --billing-account BILLING_ID
#
# The parser decodes files nobody vouches for, so it runs apart from the environment's own project,
# with no data beside it and a spend cap of its own (infra/spend_caps.json). This makes the project,
# its billing, its APIs, the environment's pipeline as what deploys to it, and the cap. The pipeline
# makes the rest. It can be run again: a step already done is left alone.
#
# The two ids are arguments and are not written here. Do not commit what it prints.

set -euo pipefail

usage() {
  sed -n '2,5p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -eq 5 && "$2" == --organization && "$4" == --billing-account ]] || usage
readonly ENVIRONMENT="$1" ORGANIZATION="$3" BILLING_ACCOUNT="$5"
case "$ENVIRONMENT" in
  staging) readonly HOME_PROJECT="inferno-racing-staging" ;;
  production) readonly HOME_PROJECT="inferno-racing-prod" ;;
  *) usage ;;
esac
readonly PROJECT_ID="${HOME_PROJECT}-parser"
readonly PIPELINE="serviceAccount:pipeline@${HOME_PROJECT}.iam.gserviceaccount.com"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE

g() { gcloud --quiet "$@"; }

if g projects describe "$PROJECT_ID" --format='value(projectId)' >/dev/null 2>&1; then
  echo "${PROJECT_ID}: exists"
else
  g projects create "$PROJECT_ID" --organization="$ORGANIZATION" --name="Inferno Racing ${ENVIRONMENT} parser"
fi

linked="$(g billing projects describe "$PROJECT_ID" --format='value(billingAccountName)')"
if [[ "$linked" != "billingAccounts/${BILLING_ACCOUNT}" ]]; then
  g billing projects link "$PROJECT_ID" --billing-account="$BILLING_ACCOUNT" >/dev/null
fi
echo "billing: linked"

g services enable --project="$PROJECT_ID" \
  billingbudgets.googleapis.com cloudresourcemanager.googleapis.com iam.googleapis.com run.googleapis.com
echo "APIs: enabled"

# Cloud Run's own identity here, which reads the image from the environment's repository.
g beta services identity create --service=run.googleapis.com --project="$PROJECT_ID" >/dev/null

# What deploying one service under an account of its own takes, and no more.
for role in roles/run.admin roles/iam.serviceAccountAdmin roles/iam.serviceAccountUser; do
  g projects add-iam-policy-binding "$PROJECT_ID" --member="$PIPELINE" --role="$role" --condition=None >/dev/null
done
echo "${PIPELINE#serviceAccount:} deploys here"

"${HERE}/spend_cap.sh" set "${ENVIRONMENT}-parser" --billing-account "$BILLING_ACCOUNT"
