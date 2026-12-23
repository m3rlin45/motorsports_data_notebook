#!/usr/bin/env bash
# Lets a person, or on staging a service account, through IAP to an environment's master tool, or
# stops letting them (#434 B9; slice 8). Run from the operator's machine under the owner's login:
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
# only an identity of the project's organization. This service's IAP grant gives a
# person full operator access to the master tool.
#
# On staging the tool takes a service account as an operator too (#976), so there its address is
# accepted: it gets the same IAP grant and the right to sign as itself (token creator on itself),
# since it passes IAP with a token it signs. Production refuses one. Both grants are asked for even
# when one fails, so that a run that did half can be run again.

set -euo pipefail

readonly REGION="asia-northeast1"
readonly SERVICE="master"
readonly ROLE="roles/iap.httpsResourceAccessor"
readonly SIGNS="roles/iam.serviceAccountTokenCreator"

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

ADDRESS=""
masked() {
  local text="$1"
  if [[ -n "$ADDRESS" ]]; then
    text="${text//"$ADDRESS"/$WHO\'s address}"
  fi
  printf '%s\n' "$text"
}

address() {
  local given="$1" address=""
  if [[ "$given" == ask ]]; then
    read -r -p "The Google address: " address || true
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
  if [[ "$address" != *@* || "$address" == *[[:space:]]* ]]; then
    echo "not a Google address" >&2
    exit 1
  fi
  if [[ "$address" == *.gserviceaccount.com && "$ENVIRONMENT" != staging ]]; then
    echo "not a person's Google address: outside staging the grant is a person's" >&2
    exit 1
  fi
  printf '%s\n' "$address"
}

ADDRESS="$(address "$ARGUMENT")"

case "$ADDRESS" in
  *.gserviceaccount.com) readonly WHO="the service account" MEMBER="serviceAccount:$ADDRESS" ;;
  *) readonly WHO="the person" MEMBER="user:$ADDRESS" ;;
esac

failed=""
binding() {
  local said
  if ! said="$(gcloud "$@" --condition=None --quiet 2>&1)"; then
    masked "$said" >&2
    failed=yes
  fi
}

binding iap web "$VERB" --project="$PROJECT_ID" --resource-type=cloud-run \
  --service="$SERVICE" --region="$REGION" --member="$MEMBER" --role="$ROLE"
if [[ "$MEMBER" == serviceAccount:* ]]; then
  binding iam service-accounts "$VERB" "$ADDRESS" --project="$PROJECT_ID" --member="$MEMBER" --role="$SIGNS"
fi
[[ -z "$failed" ]] || exit 1

case "$ACTION" in
  grant) echo "${PROJECT_ID}: $WHO may pass IAP to the master tool" ;;
  revoke) echo "${PROJECT_ID}: $WHO may no longer pass IAP to the master tool" ;;
esac
