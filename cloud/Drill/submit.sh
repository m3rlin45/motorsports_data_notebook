#!/usr/bin/env bash
# Run at the repository root. Send only the tracked source on master, using the
# same build identity as the staging release pipeline.
set -euo pipefail
readonly project=inferno-racing-staging
revision="$(sl log -r master -T '{node}')"
[[ "$revision" =~ ^[0-9a-f]{40}$ ]] || exit 2
[[ "$revision" == "$(gh api repos/m3rlin45/motorsports_data_notebook/commits/master --jq .sha)" ]] || {
  echo 'Pull master before running the drill.' >&2
  exit 2
}
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
sl archive -r "$revision" -I path:cloud -I path:uploader "$work/src"
gcloud builds submit "$work/src" --project="$project" --region=global --config="$work/src/cloud/Drill/build.yaml" \
  --service-account="projects/$project/serviceAccounts/pipeline@$project.iam.gserviceaccount.com" \
  --substitutions="_ORIGINALS_BUCKET=${1:-$project-raw}" --async
