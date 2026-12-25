#!/usr/bin/env bash
# Marks the images as the ones staging ran (staging only): the tag `staging-<commit>` is what
# production's run looks for (resolve.sh). Only the acceptance run comes after it, so a run that
# failed at any other step leaves no such tag, and its commit cannot be released.
. cloud/deploy/steps/lib.sh
set -o pipefail

gcloud artifacts docker tags add --quiet "$(cat "$RUN_DIR/image.parser")" "$PARSER_IMAGE:staging-$COMMIT"
echo "marked: $PARSER_IMAGE:staging-$COMMIT"
gcloud artifacts docker tags add --quiet "$IMAGE:$COMMIT" "$IMAGE:staging-$COMMIT"
echo "marked: $IMAGE:staging-$COMMIT"
