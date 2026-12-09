# shellcheck shell=sh disable=SC2034
# Sourced by every step of a run (cloud/deploy/<environment>.yaml). Plain POSIX sh: the
# OpenTofu image has no bash.
#
# A step is given ENVIRONMENT and COMMIT by the pipeline and runs at the repository's root.

set -eu

: "${ENVIRONMENT:?}" "${COMMIT:?}"

REGION="asia-northeast1"

case "$ENVIRONMENT" in
  staging) PROJECT_ID="inferno-racing-staging" ;;
  production) PROJECT_ID="inferno-racing-prod" ;;
  *)
    echo "unknown environment '$ENVIRONMENT'"
    exit 1
    ;;
esac

# The images are in staging's repository, whichever environment runs them: an image is built
# once, by staging's run, and production takes the one staging ran (#449 A2). One image holds
# every service (#434 B10); its name is from when there was one.
IMAGE="asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server"

# Where one step leaves what a later one reads. /workspace is shared by a run's steps.
RUN_DIR="/workspace/run"

# A run for a commit older than the one serving does nothing (see order.sh): each later step
# ends here, and the run passes.
if [ -e "$RUN_DIR/superseded" ]; then
  echo "superseded: $(cat "$RUN_DIR/superseded")"
  exit 0
fi

# read_list NAME: what this environment has of NAME, as the infra step wrote it from OpenTofu's
# outputs: `services` (the Cloud Run services, in the order a run takes them) or `sites` (the
# Hosting sites, each as <the service it is in front of>=<site id>). Words separated by spaces.
# An environment held back from a piece (production's switch, #434 B10) does not list it, and
# that is all a step knows of the switch. Take it into a variable before looping over it, so
# that a run with no list stops there:
#   services="$(read_list services)"
read_list() {
  if [ ! -s "$RUN_DIR/$1" ]; then
    echo "the infra step left no list of $1 in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/$1"
}

# command_of SERVICE: what the image is started with to be that service (cloud/Dockerfile). The
# deploy step sets it on every revision, with the image.
command_of() {
  case "$1" in
    server) echo "server/InfernoCloud.Server.dll" ;;
    signin) echo "signin/InfernoCloud.SignIn.dll" ;;
    *)
      echo "the image has no command for a service '$1'" >&2
      return 1
      ;;
  esac
}

# serves URL SERVICE: whether URL/health answers as that service. Every service of the image
# answers the same commit; its name is what tells one from another.
serves() {
  test "$(curl --silent --fail --max-time 30 "$1/health")" = "{\"status\":\"ok\",\"service\":\"$2\"}"
}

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
