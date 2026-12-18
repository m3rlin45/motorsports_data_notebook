#!/usr/bin/env bash
# Asks an environment for a run and waits for its result (#449 A2). Run by the deploy workflows on
# GitHub Actions, signed in to Google Cloud as GitHub's own short-lived identity.
#
# That identity can do two things: publish a message that names a commit, and read a build's
# state. This script does exactly those. It never reads a build's log, which stays in the project:
# the repository and its Actions logs are public.
#
#   run.sh ENVIRONMENT PROJECT_ID COMMIT [TAG]
#
# It writes to GITHUB_OUTPUT: result (passed | failed), step (the step that failed, or the part
# of this script that did), url (the run in the Google Cloud console).
# It exits 1 when the run did not pass.

set -euo pipefail

readonly ENVIRONMENT="$1" PROJECT_ID="$2" COMMIT="$3" TAG="${4:-}"
: "${GITHUB_RUN_ID:?}" "${GITHUB_RUN_ATTEMPT:?}" "${GITHUB_OUTPUT:?}"

readonly TOPIC="deploy-requests"
# How long the commit's pipeline may run once it has started: its file's own timeout
# (cloud/deploy/<environment>.yaml) and ten minutes more, so that a run is never given up on while
# Cloud Build still lets it run. cloud/deploy/tests/deploy_test.sh holds the two together.
case "$ENVIRONMENT" in
  staging) readonly PIPELINE_WAIT=2400 ;;
  production) readonly PIPELINE_WAIT=4200 ;;
  *)
    echo "run.sh: no environment '${ENVIRONMENT}'" >&2
    exit 2
    ;;
esac
# Unique to this attempt of this workflow run: the two builds it starts carry it as a tag.
readonly RUN="${GITHUB_RUN_ID}-${GITHUB_RUN_ATTEMPT}"

finish() {
  local result="$1" step="$2" build="${3:-}"
  {
    echo "result=${result}"
    echo "step=${step}"
    if [[ -n "$build" ]]; then
      echo "url=https://console.cloud.google.com/cloud-build/builds/${build}?project=${PROJECT_ID}"
    fi
  } >> "$GITHUB_OUTPUT"
  if [[ "$result" == passed ]]; then
    echo "::notice title=${ENVIRONMENT}::The run passed for ${COMMIT}."
    exit 0
  fi
  echo "::error title=${ENVIRONMENT}::The run failed at '${step}' for ${COMMIT}."
  exit 1
}

# The build of this run that carries the tag KIND: "id status", or nothing if there is none yet.
build_with() {
  gcloud builds list --project="$PROJECT_ID" --region=global --limit=50 --format=json 2>/dev/null \
    | jq --raw-output --arg run "run-${RUN}" --arg kind "$1" \
      '[.[] | select((.tags // []) | (index($run) != null and index($kind) != null))][0] | select(. != null) | "\(.id) \(.status)"'
}

# wait_for KIND APPEAR FINISH: waits for this run's build tagged KIND to exist (APPEAR seconds)
# and to end (FINISH seconds more). Sets build_id and build_status.
wait_for() {
  local kind="$1" appear="$2" limit="$3" deadline line seen=""
  build_id="" build_status=""
  deadline=$(($(date +%s) + appear))
  while :; do
    line="$(build_with "$kind" || true)"
    if [[ -n "$line" ]]; then
      read -r build_id build_status <<<"$line"
      case "$build_status" in
        SUCCESS | FAILURE | INTERNAL_ERROR | TIMEOUT | CANCELLED | EXPIRED) return 0 ;;
      esac
      if [[ -z "$seen" ]]; then
        seen=1
        deadline=$(($(date +%s) + limit))
        echo "${kind}: build ${build_id} is running"
      fi
    fi
    if [[ "$(date +%s)" -ge "$deadline" ]]; then
      return 1
    fi
    sleep 10
  done
}

# Why wait_for gave up: the build never appeared, or it did not end in time.
overdue() {
  if [[ -z "$build_id" ]]; then echo "it did not start"; else echo "it did not end in time"; fi
}

# The id of the first step of a build that did not succeed.
failed_step() {
  gcloud builds describe "$1" --project="$PROJECT_ID" --region=global --format=json \
    | jq --raw-output '[.steps[] | select(.status != "SUCCESS")][0].id // "unknown"'
}

echo "Asking ${ENVIRONMENT} to run ${COMMIT}${TAG:+ (release ${TAG})}, as run ${RUN}"
message="$(jq --null-input --compact-output \
  --arg commit "$COMMIT" --arg tag "$TAG" --arg run "$RUN" \
  '{commit: $commit, tag: $tag, run: $run}')"
if ! gcloud pubsub topics publish "$TOPIC" --project="$PROJECT_ID" --message="$message" >/dev/null; then
  finish failed "ask (publishing the request)"
fi

# The frame: the project's own check that this commit may run here.
if ! wait_for frame 300 900; then
  finish failed "frame ($(overdue))" "$build_id"
fi
if [[ "$build_status" != SUCCESS ]]; then
  finish failed "frame: $(failed_step "$build_id")" "$build_id"
fi

# The commit's own pipeline, which the frame started.
if ! wait_for pipeline 300 "$PIPELINE_WAIT"; then
  finish failed "pipeline ($(overdue))" "$build_id"
fi
if [[ "$build_status" != SUCCESS ]]; then
  finish failed "$(failed_step "$build_id")" "$build_id"
fi
finish passed "" "$build_id"
