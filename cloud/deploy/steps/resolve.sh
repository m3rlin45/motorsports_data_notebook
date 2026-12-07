#!/usr/bin/env bash
# Finds the image staging ran for this commit (production only). Production builds nothing. A
# release of a commit that staging never ran stops here.
. cloud/deploy/steps/lib.sh
set -o pipefail

if ! gcloud artifacts docker images describe "$IMAGE:staging-$COMMIT" \
  --format='value(image_summary.fully_qualified_digest)' > "$RUN_DIR/image"; then
  echo "staging never ran $COMMIT: there is no image $IMAGE:staging-$COMMIT"
  exit 1
fi
echo "image: $(cat "$RUN_DIR/image")"
