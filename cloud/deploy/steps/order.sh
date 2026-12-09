#!/usr/bin/env bash
# A commit is never deployed over a newer one (#449 A2). Merges that land close together can
# reach this point out of order: the older commit's tests may finish last. If the commit now
# serving already contains this run's commit, the run ends here, having changed nothing.
. cloud/deploy/steps/lib.sh
set -o pipefail

# The web server, which every environment has and every run deploys, says what is serving.
url="$(gcloud run services describe server --project="$PROJECT_ID" --region="$REGION" \
  --format='value(status.url)' 2>/dev/null || true)"
if [[ -z "$url" ]]; then
  echo "no service yet: this is the environment's first run"
  exit 0
fi

serving="$(version_of "$url" || true)"
if [[ -z "$serving" ]]; then
  echo "the service answers no commit yet (the sample container): nothing to be older than"
  exit 0
fi
echo "serving: $serving"

if [[ "$serving" != "$COMMIT" ]] && git merge-base --is-ancestor "$COMMIT" "$serving" 2>/dev/null; then
  echo "$serving, which is serving, is newer than $COMMIT" > "$RUN_DIR/superseded"
  cat "$RUN_DIR/superseded"
fi
