#!/usr/bin/env bash
# Tests the frame's vouch step (frame.yaml): the script itself, taken out of the file, run against
# requests it must refuse and requests it must accept. The frame is the one part of a run that is
# not the commit's own and nothing else exercises its refusals before it is installed.
#
#   infra/bootstrap/frame_test.sh [forms]
#
# With "forms" only the checks of the message's fields are run, which need nothing but bash.
# Without it the checks against a repository are run too, on a small one made here (needs git).

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
readonly ONLY="${1:-all}"
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

# The vouch step's script: the block under its "script: |", six spaces in.
awk '
  /^  - id: / { step = $3 }
  step == "vouch" && /^    script: \|$/ { taking = 1; next }
  taking && /^      / { print substr($0, 7); next }
  taking && /^$/ { print ""; next }
  taking { exit }
' "$HERE/frame.yaml" > "$work/vouch.sh"
grep --quiet 'vouched:' "$work/vouch.sh" || { echo "could not read the vouch step out of frame.yaml"; exit 1; }
# The step writes under /workspace, which a build has and this machine has not.
sed --in-place "s#/workspace#$work/workspace#g" "$work/vouch.sh"

readonly GOOD_COMMIT="0123456789abcdef0123456789abcdef01234567"
failures=0

# vouch ENVIRONMENT COMMIT TAG RUN: runs the step; its output is left in $work/out.
vouch() {
  rm -rf "$work/workspace"
  mkdir -p "$work/workspace"
  ENVIRONMENT="$1" COMMIT="$2" TAG="$3" RUN="$4" REPOSITORY="${REPOSITORY:-$work/no-such-repository}" \
    bash "$work/vouch.sh" > "$work/out" 2>&1
}

# refused WHAT SAYING ENVIRONMENT COMMIT TAG RUN: the step must fail, and say SAYING.
refused() {
  local what="$1" saying="$2"
  shift 2
  if vouch "$@"; then
    echo "FAIL  accepted: $what"
    failures=$((failures + 1))
  elif ! grep --quiet --fixed-strings -- "$saying" "$work/out"; then
    echo "FAIL  refused for another reason: $what"
    sed 's/^/        /' "$work/out"
    failures=$((failures + 1))
  else
    echo "ok    refused: $what"
  fi
}

# accepted WHAT ENVIRONMENT COMMIT TAG RUN: the step must pass and leave the commit's pipeline.
accepted() {
  local what="$1"
  shift
  if vouch "$@" && grep --quiet "pipeline of $1" "$work/workspace/pipeline.yaml"; then
    echo "ok    accepted: $what"
  else
    echo "FAIL  not accepted: $what"
    sed 's/^/        /' "$work/out"
    failures=$((failures + 1))
  fi
}

# --- The message's fields: each is of one form and holds nothing else ----------------------------

refused "a commit that is a branch name" "not a commit id" staging master "" 1-1
refused "a short commit id" "not a commit id" staging 0123456 "" 1-1
refused "a commit with more after it" "not a commit id" staging "$GOOD_COMMIT,_X=1" "" 1-1
refused "a commit on a second line" "not a commit id" staging $'x\n'"$GOOD_COMMIT" "" 1-1
refused "a run key that is a word" "not a run key" staging "$GOOD_COMMIT" "" latest
refused "a run key with more after it" "not a run key" staging "$GOOD_COMMIT" "" "1-1,_X=1"
refused "a tag in staging" "staging takes no tag" staging "$GOOD_COMMIT" v1.2.3 1-1
refused "a tag in staging that holds a second field" "staging takes no tag" staging "$GOOD_COMMIT" "x,_RUN=9-9" 1-1
refused "a blank tag in staging" "staging takes no tag" staging "$GOOD_COMMIT" " " 1-1
refused "no tag in production" "not a release tag" production "$GOOD_COMMIT" "" 1-1
refused "a tag in production that is not a version" "not a release tag" production "$GOOD_COMMIT" latest 1-1
refused "a version tag with more after it" "not a release tag" production "$GOOD_COMMIT" "v1.2.3,_RUN=9-9" 1-1
refused "a version tag with a second line" "not a release tag" production "$GOOD_COMMIT" $'v1.2.3\n_RUN=9-9' 1-1
refused "an environment that is not one of the two" "unknown environment" testing "$GOOD_COMMIT" "" 1-1

if [[ "$ONLY" == forms ]]; then
  [[ "$failures" -eq 0 ]] || { echo "$failures failed"; exit 1; }
  echo "the forms hold (the checks against a repository were not run)"
  exit 0
fi

# --- Against a repository: master, a commit off it, a version tag ---------------------------------

export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_SYSTEM=/dev/null
export GIT_AUTHOR_NAME=test GIT_AUTHOR_EMAIL=test@example.invalid
export GIT_COMMITTER_NAME=test GIT_COMMITTER_EMAIL=test@example.invalid
export REPOSITORY="$work/repository"
(
  mkdir -p "$REPOSITORY/cloud/deploy"
  cd "$REPOSITORY"
  git init --quiet --initial-branch=master
  for environment in staging production; do
    echo "# pipeline of $environment" > "cloud/deploy/$environment.yaml"
  done
  git add . && git commit --quiet --message first
  git tag v1.0.0
  echo more >> cloud/deploy/staging.yaml
  git commit --quiet --all --message second
  git switch --quiet --create side
  echo side >> cloud/deploy/staging.yaml
  git commit --quiet --all --message "not on master"
  git tag v9.9.9
  git switch --quiet master
)
first="$(git -C "$REPOSITORY" rev-parse v1.0.0)"
second="$(git -C "$REPOSITORY" rev-parse master)"
side="$(git -C "$REPOSITORY" rev-parse side)"

accepted "staging: the tip of master, no tag" staging "$second" "" 100-1
accepted "staging: an earlier commit of master" staging "$first" "" 100-2
accepted "production: the commit a version tag names" production "$first" v1.0.0 200-1
refused "staging: a commit that is not on master" "is not on master" staging "$side" "" 100-3
refused "production: a commit that is not on master, though tagged" "is not on master" production "$side" v9.9.9 200-2
refused "production: a tag that names another commit" "names $first, not $second" production "$second" v1.0.0 200-3
refused "production: a tag that does not exist" "tag v2.0.0 does not exist" production "$second" v2.0.0 200-4

[[ "$failures" -eq 0 ]] || { echo "$failures failed"; exit 1; }
echo "the frame vouches as it should"
