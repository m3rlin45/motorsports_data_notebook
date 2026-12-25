#!/usr/bin/env bash
# Finds the images staging ran for this commit, the services' and the parser's (production only). Production builds nothing. A
# release of a commit that staging never ran stops here.
. cloud/deploy/steps/lib.sh
set -o pipefail

if ! gcloud artifacts docker images describe "$IMAGE:staging-$COMMIT" \
  --format='value(image_summary.fully_qualified_digest)' > "$RUN_DIR/image"; then
  echo "staging never ran $COMMIT: there is no image $IMAGE:staging-$COMMIT"
  exit 1
fi
echo "image: $(cat "$RUN_DIR/image")"

if ! gcloud artifacts docker images describe "$PARSER_IMAGE:staging-$COMMIT" \
  --format='value(image_summary.fully_qualified_digest)' > "$RUN_DIR/image.parser"; then
  echo "staging never ran $COMMIT: there is no image $PARSER_IMAGE:staging-$COMMIT"
  exit 1
fi
echo "parser: $(cat "$RUN_DIR/image.parser")"
