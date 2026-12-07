# shellcheck shell=sh disable=SC2034
# Sourced by every step of a run (cloud/deploy/<environment>.yaml). Plain POSIX sh: the
# OpenTofu image has no bash.
#
# A step is given ENVIRONMENT and COMMIT by the pipeline and runs at the repository's root.

set -eu

: "${ENVIRONMENT:?}" "${COMMIT:?}"

REGION="asia-northeast1"
SERVICE="server"

case "$ENVIRONMENT" in
  staging) PROJECT_ID="inferno-racing-staging" ;;
  production) PROJECT_ID="inferno-racing-prod" ;;
  *)
    echo "unknown environment '$ENVIRONMENT'"
    exit 1
    ;;
esac

# The server's images are in staging's repository, whichever environment runs them: an image is
# built once, by staging's run, and production takes the one staging ran (#449 A2).
IMAGE="asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server"

# Where one step leaves what a later one reads. /workspace is shared by a run's steps.
RUN_DIR="/workspace/run"

# A run for a commit older than the one serving does nothing (see order.sh): each later step
# ends here, and the run passes.
if [ -e "$RUN_DIR/superseded" ]; then
  echo "superseded: $(cat "$RUN_DIR/superseded")"
  exit 0
fi

# version_of URL: the commit a server answers at URL/version, or nothing.
version_of() {
  curl --silent --fail --max-time 30 "$1/version" 2>/dev/null \
    | sed -n 's/^{"commit":"\([0-9a-f]\{40\}\)"}$/\1/p'
}

# wait_for_version URL SECONDS: until URL/version answers this run's commit.
wait_for_version() {
  deadline=$(($(date +%s) + $2))
  while :; do
    answered="$(version_of "$1" || true)"
    if [ "$answered" = "$COMMIT" ]; then
      echo "$1/version answers $COMMIT"
      return 0
    fi
    if [ "$(date +%s)" -ge "$deadline" ]; then
      echo "$1/version answers '${answered}', not $COMMIT, after $2 s"
      return 1
    fi
    sleep 3
  done
}
