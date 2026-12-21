#!/usr/bin/env bash
# Makes, once and by hand, what an environment's pipeline cannot make for itself, since it runs
# inside it (#449 A4). Run from the operator's machine under the owner's Google login:
#
#   infra/bootstrap/bootstrap.sh staging    --organization ORG_ID --billing-account BILLING_ID
#   infra/bootstrap/bootstrap.sh production --organization ORG_ID --billing-account BILLING_ID
#
# It makes, in this order: the project, on the billing account; the first APIs; the state bucket;
# the pipeline's identity (owner of the project); the link by which GitHub Actions proves itself
# and the two rights it carries; the topic and the trigger that start a run; the one right of the
# account the trigger starts its builds as (trigger_rights.sh); a budget alert.
# It ends by showing the Organization's policies in effect on the project, which it does not change.
#
# It can be run again: every step looks before it makes, and a step already done is left alone
# (the link's condition and the trigger are rewritten, so that a change to them here takes effect).
#
# It holds no key, token or password and makes none: no service-account key is ever created.
# The Organization's id and the billing account's id are arguments and are not written here.
# Do not commit what it prints.

set -euo pipefail


readonly REGION="asia-northeast1"
readonly REPOSITORY="m3rlin45/motorsports_data_notebook"
readonly REPOSITORY_ID="1093504245"
readonly REPOSITORY_OWNER_ID="2054801"
readonly POOL="github"
readonly PROVIDER="github-actions"
readonly TOPIC="deploy-requests"
readonly TRIGGER="deploy"
readonly PIPELINE_NAME="pipeline"

usage() {
  sed -n '2,7p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

say() { printf '\n== %s\n' "$*"; }


[[ $# -ge 1 ]] || usage
readonly ENVIRONMENT="$1"
shift

ORGANIZATION=""
BILLING_ACCOUNT=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    --organization)
      ORGANIZATION="$2"
      shift 2
      ;;
    --billing-account)
      BILLING_ACCOUNT="$2"
      shift 2
      ;;
    *) usage ;;
  esac
done
[[ -n "$ORGANIZATION" && -n "$BILLING_ACCOUNT" ]] || usage

case "$ENVIRONMENT" in
  staging)
    readonly PROJECT_ID="inferno-racing-staging"
    readonly PROJECT_NAME="Inferno Racing staging"
    readonly BUDGET_AMOUNT="5000"
    readonly WORKFLOW="cloud-deploy-staging.yml"
    readonly CONDITION="assertion.repository_id == '${REPOSITORY_ID}' \
&& assertion.repository_owner_id == '${REPOSITORY_OWNER_ID}' \
&& assertion.event_name == 'push' \
&& assertion.ref == 'refs/heads/master' \
&& assertion.workflow_ref == '${REPOSITORY}/.github/workflows/${WORKFLOW}@refs/heads/master'"
    ;;
  production)
    readonly PROJECT_ID="inferno-racing-prod"
    readonly PROJECT_NAME="Inferno Racing production"
    readonly BUDGET_AMOUNT="3000"
    readonly WORKFLOW="cloud-deploy-production.yml"
    readonly CONDITION="assertion.repository_id == '${REPOSITORY_ID}' \
&& assertion.repository_owner_id == '${REPOSITORY_OWNER_ID}' \
&& assertion.event_name == 'release' \
&& assertion.ref.startsWith('refs/tags/v') \
&& assertion.workflow_ref.startsWith('${REPOSITORY}/.github/workflows/${WORKFLOW}@refs/tags/v')"
    ;;
  *) usage ;;
esac

readonly STATE_BUCKET="gs://${PROJECT_ID}-tofu-state"
readonly PIPELINE_ACCOUNT="${PIPELINE_NAME}@${PROJECT_ID}.iam.gserviceaccount.com"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE

g() { gcloud --quiet "$@"; }

patiently() {
  local attempt
  for attempt in 1 2 3 4 5 6; do
    if "$@"; then return 0; fi
    echo "refused (attempt ${attempt} of 6); waiting 30 s for the new project to settle"
    sleep 30
  done
  return 1
}


say "Project ${PROJECT_ID}"
if g projects describe "$PROJECT_ID" --format='value(projectId)' >/dev/null 2>&1; then
  echo "exists"
else
  g projects create "$PROJECT_ID" --organization="$ORGANIZATION" --name="$PROJECT_NAME"
fi
PROJECT_NUMBER="$(g projects describe "$PROJECT_ID" --format='value(projectNumber)')"
readonly PROJECT_NUMBER

linked="$(g billing projects describe "$PROJECT_ID" --format='value(billingAccountName)')"
if [[ "$linked" == "billingAccounts/${BILLING_ACCOUNT}" ]]; then
  echo "billing: linked"
else
  g billing projects link "$PROJECT_ID" --billing-account="$BILLING_ACCOUNT" >/dev/null
  echo "billing: linked now"
fi


say "APIs"
g services enable --project="$PROJECT_ID" \
  billingbudgets.googleapis.com \
  cloudbuild.googleapis.com \
  cloudresourcemanager.googleapis.com \
  iam.googleapis.com \
  iamcredentials.googleapis.com \
  logging.googleapis.com \
  orgpolicy.googleapis.com \
  pubsub.googleapis.com \
  run.googleapis.com \
  serviceusage.googleapis.com \
  storage.googleapis.com \
  sts.googleapis.com
echo "enabled"

# Cloud Run's own identity in this project, made now and not at the first deploy: staging's
# image repository names production's as a reader (infra/envs/staging), and a rule cannot name
# an identity that does not exist yet.
g beta services identity create --service=run.googleapis.com --project="$PROJECT_ID" >/dev/null 2>&1 || true
echo "Cloud Run's identity: service-${PROJECT_NUMBER}@serverless-robot-prod.iam.gserviceaccount.com"


say "State bucket ${STATE_BUCKET}"
if g storage buckets describe "$STATE_BUCKET" --format='value(name)' >/dev/null 2>&1; then
  echo "exists"
else
  g storage buckets create "$STATE_BUCKET" --project="$PROJECT_ID" --location="$REGION" \
    --uniform-bucket-level-access --public-access-prevention
fi
g storage buckets update "$STATE_BUCKET" --versioning >/dev/null


say "Pipeline identity ${PIPELINE_ACCOUNT}"
if g iam service-accounts describe "$PIPELINE_ACCOUNT" --project="$PROJECT_ID" >/dev/null 2>&1; then
  echo "exists"
else
  g iam service-accounts create "$PIPELINE_NAME" --project="$PROJECT_ID" \
    --display-name="The release pipeline (Cloud Build)"
fi
g projects add-iam-policy-binding "$PROJECT_ID" \
  --member="serviceAccount:${PIPELINE_ACCOUNT}" --role="roles/owner" --condition=None >/dev/null
echo "owner of ${PROJECT_ID}"


say "GitHub's link (workload identity pool '${POOL}', provider '${PROVIDER}')"
if g iam workload-identity-pools describe "$POOL" --project="$PROJECT_ID" --location=global >/dev/null 2>&1; then
  echo "pool exists"
else
  patiently g iam workload-identity-pools create "$POOL" --project="$PROJECT_ID" --location=global \
    --display-name="GitHub Actions"
fi

readonly MAPPING="google.subject=assertion.sub,attribute.repository_id=assertion.repository_id,attribute.ref=assertion.ref,attribute.workflow_ref=assertion.workflow_ref"
provider_flags=(
  --project="$PROJECT_ID" --location=global --workload-identity-pool="$POOL"
  --issuer-uri="https://token.actions.githubusercontent.com"
  --attribute-mapping="$MAPPING"
  --attribute-condition="$CONDITION"
)
if g iam workload-identity-pools providers describe "$PROVIDER" \
  --project="$PROJECT_ID" --location=global --workload-identity-pool="$POOL" >/dev/null 2>&1; then
  g iam workload-identity-pools providers update-oidc "$PROVIDER" "${provider_flags[@]}" >/dev/null
  echo "provider exists; condition rewritten"
else
  g iam workload-identity-pools providers create-oidc "$PROVIDER" "${provider_flags[@]}" \
    --display-name="GitHub Actions"
fi
echo "accepts a token only when: ${CONDITION}"

readonly GITHUB="principalSet://iam.googleapis.com/projects/${PROJECT_NUMBER}/locations/global/workloadIdentityPools/${POOL}/*"


say "Topic ${TOPIC}"
if g pubsub topics describe "$TOPIC" --project="$PROJECT_ID" >/dev/null 2>&1; then
  echo "exists"
else
  g pubsub topics create "$TOPIC" --project="$PROJECT_ID"
fi

g pubsub topics add-iam-policy-binding "$TOPIC" --project="$PROJECT_ID" \
  --member="$GITHUB" --role="roles/pubsub.publisher" >/dev/null
g projects add-iam-policy-binding "$PROJECT_ID" \
  --member="$GITHUB" --role="roles/cloudbuild.builds.viewer" --condition=None >/dev/null
echo "GitHub may publish to ${TOPIC} and read a build's state"


say "Trigger ${TRIGGER}"
if g builds triggers describe "$TRIGGER" --project="$PROJECT_ID" --region=global >/dev/null 2>&1; then
  g builds triggers delete "$TRIGGER" --project="$PROJECT_ID" --region=global >/dev/null
  echo "existed; made again from frame.yaml"
fi
patiently g builds triggers create pubsub --name="$TRIGGER" --project="$PROJECT_ID" --region=global \
  --description="Starts a deploy when GitHub Actions asks for one (#449)" \
  --topic="projects/${PROJECT_ID}/topics/${TOPIC}" \
  --inline-config="${HERE}/frame.yaml" \
  --service-account="projects/${PROJECT_ID}/serviceAccounts/${PIPELINE_ACCOUNT}" \
  --substitutions="_ENVIRONMENT=${ENVIRONMENT},_REPOSITORY=https://github.com/${REPOSITORY},_PIPELINE_ACCOUNT=${PIPELINE_ACCOUNT},_COMMIT=\$(body.message.data.commit),_TAG=\$(body.message.data.tag),_RUN=\$(body.message.data.run)" \
  --subscription-filter='_COMMIT.matches("^[0-9a-f]{40}$")' >/dev/null
echo "made"


say "The trigger's one right"
patiently "${HERE}/trigger_rights.sh" make "$ENVIRONMENT"


say "Budget alert (${BUDGET_AMOUNT} yen a month)"
readonly BUDGET_NAME="${PROJECT_ID} monthly"
existing="$(g billing budgets list --billing-account="$BILLING_ACCOUNT" --billing-project="$PROJECT_ID" \
  --filter="displayName='${BUDGET_NAME}'" --format='value(name,amount.specifiedAmount.units)')"
if [[ -z "$existing" ]]; then
  g billing budgets create --billing-account="$BILLING_ACCOUNT" --billing-project="$PROJECT_ID" \
    --display-name="$BUDGET_NAME" \
    --budget-amount="${BUDGET_AMOUNT}JPY" \
    --filter-projects="projects/${PROJECT_NUMBER}" \
    --threshold-rule=percent=0.5 \
    --threshold-rule=percent=0.9 \
    --threshold-rule=percent=1.0 >/dev/null
  echo "made"
else
  read -r budget amount <<<"$existing"
  if [[ "$amount" == "$BUDGET_AMOUNT" ]]; then
    echo "exists"
  else
    g billing budgets update "$budget" --billing-account="$BILLING_ACCOUNT" --billing-project="$PROJECT_ID" \
      --budget-amount="${BUDGET_AMOUNT}JPY" >/dev/null
    echo "was ${amount} yen a month; set"
  fi
fi


say "Organization policies in effect (read only)"
if ! "${HERE}/policies.sh" "$ENVIRONMENT"; then
  echo "Read those as the owner before a release: infra/bootstrap/policies.sh ${ENVIRONMENT}"
fi


say "Done: ${ENVIRONMENT}"
variable="CLOUD_$(tr '[:lower:]' '[:upper:]' <<<"$ENVIRONMENT")_PROJECT_NUMBER"
cat <<EOF
Project number: ${PROJECT_NUMBER}

The ${ENVIRONMENT} workflow does nothing until the repository knows that number. When to set it
is in infra/README.md: in staging once a run started by hand has passed (from then on every merge
is run), in production before the first release:

  gh variable set ${variable} --body ${PROJECT_NUMBER} -R ${REPOSITORY}

A project number is not a secret.
EOF
