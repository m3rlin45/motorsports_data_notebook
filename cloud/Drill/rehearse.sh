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
      sql patch "$name" --no-deletion-protection || status=1
    fi
    sql delete "$name" || status=1
  done
  exit "$status"
}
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
sql clone main "$target" --point-in-time="$point"
owned+=("$target")
sql clone main "$source"
owned+=("$source")
jobs create "$job" --image="$image" --tasks=1 --max-retries=0 --task-timeout=360s \
  --service-account="migrator@$project.iam.gserviceaccount.com" \
  --set-cloudsql-instances="$project:$region:$source,$project:$region:$target" \
  --set-env-vars="DRILL_ID=$BUILD_ID,FIXTURE=$(base64 -w0 fixture.json)"
created=true
jobs execute "$job" --wait
