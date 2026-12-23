#!/usr/bin/env bash
# Sets, or reads back, a project's Cloud Run spend cap (#449 A5; #435 C5). Run from the operator's
# machine under the owner's Google login:
#
#   infra/bootstrap/spend_cap.sh set   staging|production --billing-account BILLING_ID
#   infra/bootstrap/spend_cap.sh check staging|production --billing-account BILLING_ID
#
# staging-parser and production-parser name the projects their parsers run in (parser_project.sh).
#
# The cap is a budget of the billing account, for one project and one service (Cloud Run), by the
# month, that pauses new usage of the service once the month's spend passes it. OpenTofu has no
# resource for it and the pipeline has no rights on the billing account, so it is set by hand, and
# `check` compares what is set with infra/spend_caps.json. The amount sits above a month of the
# service's two instances running flat out, so that a flood stays bounded by the instances and
# does not become an outage for the rest of the month.
#
# A cap that has acted and been lifted by hand does not act again that month unless its amount is
# raised. The billing account's id is an argument and is not written here.

set -euo pipefail

usage() {
  sed -n '2,6p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -eq 4 && "$3" == --billing-account ]] || usage
readonly ACTION="$1" ENVIRONMENT="$2" BILLING_ACCOUNT="$4"

case "$ENVIRONMENT" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production) readonly PROJECT_ID="inferno-racing-prod" ;;
  staging-parser) readonly PROJECT_ID="inferno-racing-staging-parser" ;;
  production-parser) readonly PROJECT_ID="inferno-racing-prod-parser" ;;
  *) usage ;;
esac

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
readonly CAPS="${HERE}/../spend_caps.json"
readonly NAME="${PROJECT_ID} Cloud Run cap"
readonly API="https://billingbudgets.googleapis.com/v1/billingAccounts/${BILLING_ACCOUNT}/budgets"

want="$(jq --compact-output --arg project "$PROJECT_ID" '.[$project] // empty' "$CAPS")"
[[ -n "$want" ]] || { echo "no cap for ${PROJECT_ID} in ${CAPS}"; exit 1; }
readonly WANT="$want"

PROJECT_NUMBER="$(gcloud projects describe "$PROJECT_ID" --format='value(projectNumber)')"
readonly PROJECT_NUMBER

call() {
  local method="$1" url="$2"
  shift 2
  curl --silent --show-error --fail-with-body --request "$method" "$url" \
    --header "Authorization: Bearer $(gcloud auth print-access-token)" \
    --header "x-goog-user-project: ${PROJECT_ID}" \
    --header "Content-Type: application/json" "$@"
}

current() {
  call GET "${API}?pageSize=100" \
    | jq --compact-output --arg name "$NAME" '[.budgets[]? | select(.displayName == $name)][0] // empty'
}

summary() {
  jq --raw-output '[
    (.budgetFilter.services[0] // "-"),
    (.amount.specifiedAmount.currencyCode // "-"),
    (.amount.specifiedAmount.units // "0"),
    (.spendCap.outputState // "no cap")
  ] | join(" ")'
}

WANTED="$(jq --raw-output '[.service, .currency, .units] | join(" ")' <<<"$WANT")"
readonly WANTED

have="$(current)"

case "$ACTION" in
  check)
    if [[ -z "$have" ]]; then
      echo "${PROJECT_ID}: no spend cap is set (wanted: ${WANTED})"
      exit 1
    fi
    found="$(summary <<<"$have")"
    echo "${PROJECT_ID}: ${found}"
    if [[ "${found% *}" != "$WANTED" ]]; then
      echo "differs from ${CAPS}: wanted ${WANTED}"
      exit 1
    fi
    if [[ "${found##* }" != CONFIGURED ]]; then
      echo "the cap is not armed: its state is ${found##* }"
      exit 1
    fi
    echo "as ${CAPS} says, and armed"
    ;;

  set)
    amount="$(jq --compact-output '{specifiedAmount: {currencyCode: .currency, units: .units}}' <<<"$WANT")"
    if [[ -z "$have" ]]; then
      body="$(jq --null-input --compact-output \
        --arg name "$NAME" --arg project "projects/${PROJECT_NUMBER}" \
        --arg service "$(jq --raw-output .service <<<"$WANT")" --argjson amount "$amount" '{
          displayName: $name,
          budgetFilter: {
            projects: [$project],
            services: [$service],
            creditTypesTreatment: "EXCLUDE_ALL_CREDITS",
            calendarPeriod: "MONTH"
          },
          amount: $amount,
          thresholdRules: [{thresholdPercent: 0.5}, {thresholdPercent: 0.8}, {thresholdPercent: 1.0}],
          notificationsRule: {enableProjectLevelRecipients: true},
          spendCap: {inputState: "CONFIGURED"}
        }')"
      call POST "$API" --data "$body" | summary
      echo "${PROJECT_ID}: spend cap made"
    else
      budget="$(jq --raw-output .name <<<"$have")"
      call PATCH "https://billingbudgets.googleapis.com/v1/${budget}?updateMask=amount,spendCap.inputState" \
        --data "$(jq --null-input --compact-output --argjson amount "$amount" \
          '{amount: $amount, spendCap: {inputState: "CONFIGURED"}}')" | summary
      echo "${PROJECT_ID}: spend cap set to what ${CAPS} says"
    fi
    ;;

  *) usage ;;
esac
