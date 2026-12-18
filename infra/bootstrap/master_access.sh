#!/usr/bin/env bash
# Lets a person through Identity-Aware Proxy to an environment's master tool, or stops letting them
# (#434 B9; slice 8). Run from the operator's machine under the owner's Google login:
#
#   infra/bootstrap/master_access.sh grant  staging|production [ADDRESS|ask]
#   infra/bootstrap/master_access.sh revoke staging|production [ADDRESS|ask]
#
# For someone else's address, give "ask": the script asks for it on the terminal. An address given
# as an argument stays in the shell's history (and is seen in the process list while it runs), so
# the prompt is the way. The address is taken in lower case, as IAM prints it.
#
# The grant is IAP's "IAP-secured Web App User" (roles/iap.httpsResourceAccessor) on the Cloud Run
# service "master" alone, for a person's Google address: by default the account gcloud is signed
# in as. The project's Owner role does not pass IAP, so the owner needs it too. It is made here, by
# hand, and never by OpenTofu, so that the address is in no file of the repository and in no state:
# this script never prints it, and what gcloud answers (the whole policy, the address in it) is
# shown only when gcloud fails, and then without it. The pipeline's own grant, for its check, is
# OpenTofu's (infra/modules/platform/master.tf). With Google's managed OAuth client, IAP admits
# only an identity of the project's organization.

set -euo pipefail

readonly REGION="asia-northeast1"
readonly SERVICE="master"
readonly ROLE="roles/iap.httpsResourceAccessor"

usage() {
  sed -n '2,6p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -ge 2 && $# -le 3 ]] || usage
readonly ACTION="$1" ENVIRONMENT="$2" ARGUMENT="${3:-}"

case "$ENVIRONMENT" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production) readonly PROJECT_ID="inferno-racing-prod" ;;
  *) usage ;;
esac

case "$ACTION" in
  grant) readonly VERB="add-iam-policy-binding" ;;
  revoke) readonly VERB="remove-iam-policy-binding" ;;
  *) usage ;;
esac

# A text with the address taken out, so that what gcloud said can be shown.
ADDRESS=""
masked() {
  local text="$1"
  if [[ -n "$ADDRESS" ]]; then
    text="${text//"$ADDRESS"/the person\'s address}"
  fi
  printf '%s\n' "$text"
}

# The address of the account gcloud is signed in as, the one asked for, or the one given, in lower
# case; a person's, not a service account's (the pipeline's grant is OpenTofu's).
address() {
  local given="$1" address=""
  if [[ "$given" == ask ]]; then
    read -r -p "The person's Google address: " address || true
  elif [[ -n "$given" ]]; then
    address="$given"
  else
    address="$(gcloud config get-value account 2> /dev/null || true)"
  fi
  address="${address,,}"
  if [[ -z "$address" || "$address" == "(unset)" ]]; then
    echo "no address: gcloud is signed in as nobody, and none was given" >&2
    exit 1
  fi
  if [[ "$address" != *@* || "$address" == *.gserviceaccount.com || "$address" == *[[:space:]]* ]]; then
    echo "not a person's Google address: the grant is a person's" >&2
    exit 1
  fi
  printf '%s\n' "$address"
}

ADDRESS="$(address "$ARGUMENT")"

said=""
if ! said="$(gcloud iap web "$VERB" --project="$PROJECT_ID" --resource-type=cloud-run \
  --service="$SERVICE" --region="$REGION" --member="user:$ADDRESS" --role="$ROLE" \
  --condition=None --quiet 2>&1)"; then
  masked "$said" >&2
  exit 1
fi

case "$ACTION" in
  grant) echo "${PROJECT_ID}: the person may pass IAP to the master tool" ;;
  revoke) echo "${PROJECT_ID}: the person may no longer pass IAP to the master tool" ;;
esac
