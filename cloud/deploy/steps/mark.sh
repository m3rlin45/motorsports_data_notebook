#!/usr/bin/env bash
# Marks the image as the one staging ran (staging only): the tag `staging-<commit>` is what
# production's run looks for (resolve.sh). It is the run's last step, so that only a commit whose
# whole run passed can be released: a run that failed at any step leaves no such tag.
. cloud/deploy/steps/lib.sh
set -o pipefail

gcloud artifacts docker tags add --quiet "$IMAGE:$COMMIT" "$IMAGE:staging-$COMMIT"
echo "marked: $IMAGE:staging-$COMMIT"
