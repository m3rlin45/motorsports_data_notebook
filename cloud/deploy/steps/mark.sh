#!/usr/bin/env bash
# Marks the image as the one staging ran (staging only): the tag `staging-<commit>` is what
# production's run looks for (resolve.sh). Only the acceptance run comes after it, so a run that
# failed at any other step leaves no such tag, and its commit cannot be released.
. cloud/deploy/steps/lib.sh
set -o pipefail

gcloud artifacts docker tags add --quiet "$IMAGE:$COMMIT" "$IMAGE:staging-$COMMIT"
echo "marked: $IMAGE:staging-$COMMIT"
