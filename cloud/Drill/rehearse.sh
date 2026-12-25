#!/usr/bin/env bash
# Invoked only by the on-demand staging build. Never pass an instance name from the caller.
set -euo pipefail
readonly project=inferno-racing-staging region=asia-northeast1
[[ "$PROJECT_ID" == "$project" && "$BUILD_ID" =~ ^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$ ]] || exit 2
run="${BUILD_ID//-/}"
readonly job="drill-${run:0:20}" source="drill-source-${run:0:20}" target="drill-target-${run:0:20}"
readonly image="$region-docker.pkg.dev/$project/images/recovery:$BUILD_ID"

sql() { gcloud sql instances "$@" --project="$project" --quiet; }
jobs() { gcloud run jobs "$@" --project="$project" --region="$region" --quiet; }

# Synchronous clone can time out while the instance is still being created.
# Keep the accepted operation name and wait for the actual provider result.
finish() {
  [[ -n "$1" ]] && gcloud sql operations wait "$1" --project="$project" --timeout=unlimited --quiet
}
change() {
  local operation
  operation="$(sql "$@" --async --format='value(name)')" || return 1
  finish "$operation"
}
clone() {
  local name="$1" operation
  shift
  operation="$(sql clone main "$name" "$@" --async --format='value(name)')"
  owned+=("$name")
  finish "$operation"
}

# Never claim an existing resource. Build IDs are unique even for retries.
owned=()
created=false
cleanup() {
  local status=$? name
  trap - EXIT
  if "$created"; then jobs delete "$job" || status=1; fi
  for name in "${owned[@]}"; do
    if [[ "$name" != "$source" && "$name" != "$target" ]]; then status=1; continue; fi
    if [[ "$(sql describe "$name" --format='value(settings.deletionProtectionEnabled)')" == True ]]; then
      change patch "$name" --no-deletion-protection || status=1
    fi
    change delete "$name" || status=1
  done
  exit "$status"
}
# After an interrupted build, release one leftover only if the provider
# confirms the clone operation and the exact instance name for that build.
if [[ $# != 0 ]]; then
  [[ $# == 2 && "$1" == cleanup && "$2" =~ ^[a-f0-9-]{36}$ ]] || exit 2
  [[ "$(gcloud builds describe "$BUILD_ID" --project="$project" --format='value(status)')" =~ ^(FAILURE|TIMEOUT|CANCELLED)$ ]] || exit 2
  read -r kind instance <<< "$(gcloud sql operations describe "$2" --project="$project" --format='value(operationType,targetId)')"
  [[ "$kind" == CLONE && ( "$instance" == "$source" || "$instance" == "$target" ) ]] || exit 2
  finish "$2"
  owned+=("$instance")
  cleanup
fi
trap cleanup EXIT
# The slim SDK has Bash and coreutils. Read only the tool's UTC timestamp.
timestamp='"point":"([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2})([.][0-9]+)?Z"'
[[ "$(<fixture.json)" =~ $timestamp ]] || { echo "Missing UTC recovery point."; exit 2; }
# The fixture waits two seconds on each side of this point.
point="${BASH_REMATCH[1]}Z"
stamp="$(date --utc --date="$point" +%s)"
(( stamp <= $(date +%s) && stamp >= $(date +%s) - 3600 )) || exit 2
for attempt in {1..60}; do
  latest="$(sql get-latest-recovery-time main --format='value(latestRecoveryTime)')"
  [[ -n "$latest" ]] || exit 1
  if (( $(date --utc --date="$latest" +%s) > stamp )); then break; fi
  if (( attempt == 60 )); then echo "PITR has not reached the fixture."; exit 1; fi
  sleep 20
done
clone "$target" --point-in-time="$point"
clone "$source"
# The files' originals, from staging's own bucket or from a copy of it. Listed after the restore point, as after a loss.
originals="$(bash "$(dirname "$0")/../Recovery/list.sh" "${ORIGINALS_BUCKET:-$project-raw}")" || exit 1
jobs create "$job" --image="$image" --tasks=1 --max-retries=0 --task-timeout=360s \
  --service-account="migrator@$project.iam.gserviceaccount.com" \
  --set-cloudsql-instances="$project:$region:$source,$project:$region:$target" \
  --set-env-vars="DRILL_ID=$BUILD_ID,FIXTURE=$(base64 -w0 fixture.json),ORIGINALS=$(printf %s "$originals" | base64 -w0)"
created=true
jobs execute "$job" --wait
