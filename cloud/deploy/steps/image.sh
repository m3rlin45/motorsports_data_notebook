#!/usr/bin/env bash
# Builds the services' one image, once per commit, tagged by the commit, and pushes it (staging only).
. cloud/deploy/steps/lib.sh
set -o pipefail

if docker pull --quiet "$IMAGE:$COMMIT" 2>/dev/null; then
  echo "already built: $IMAGE:$COMMIT"
else
  docker build --build-arg COMMIT="$COMMIT" --tag "$IMAGE:$COMMIT" cloud/
  docker push --quiet "$IMAGE:$COMMIT"
fi

# The image by its digest, which is what is deployed: a tag can be moved, a digest cannot.
docker inspect --format='{{index .RepoDigests 0}}' "$IMAGE:$COMMIT" > "$RUN_DIR/image"
echo "image: $(cat "$RUN_DIR/image")"
