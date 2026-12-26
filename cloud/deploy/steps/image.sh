#!/usr/bin/env bash
# Builds the services' one image, once per commit, tagged by the commit, and pushes it (staging only).
# The parser has an image of its own, tagged by what it is built from, so that a commit
# that changes none of that builds and stores nothing.
. cloud/deploy/steps/lib.sh
set -o pipefail

if docker pull --quiet "$IMAGE:$COMMIT" 2>/dev/null; then
  echo "already built: $IMAGE:$COMMIT"
else
  docker build --build-arg COMMIT="$COMMIT" --tag "$IMAGE:$COMMIT" cloud/
  docker push --quiet "$IMAGE:$COMMIT"
fi

docker inspect --format='{{index .RepoDigests 0}}' "$IMAGE:$COMMIT" > "$RUN_DIR/image"
echo "image: $(cat "$RUN_DIR/image")"

parser=(cloud/Parser desktop_app_cs/tools/build_native.py pyproject.toml uv.lock README.md src data/telemetry/channels.yaml)
made_from="$(find "${parser[@]}" -type f -print0 | sort -z | xargs -0 sha256sum | sha256sum | cut -c1-40)"
if docker pull --quiet "$PARSER_IMAGE:$made_from" 2>/dev/null; then
  echo "already built: $PARSER_IMAGE:$made_from"
else
  docker build --tag "$PARSER_IMAGE:$made_from" --file cloud/Parser/Dockerfile .
  docker push --quiet "$PARSER_IMAGE:$made_from"
fi

docker inspect --format='{{index .RepoDigests 0}}' "$PARSER_IMAGE:$made_from" > "$RUN_DIR/image.parser"
echo "parser: $(cat "$RUN_DIR/image.parser")"
