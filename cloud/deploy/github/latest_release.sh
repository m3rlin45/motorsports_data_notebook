#!/usr/bin/env bash
# The latest release, which production runs (cloud-deploy-production.yml releases a published
# release): the tag of GitHub's latest published release, never a draft or a pre-release, nor a tag
# that no release was published for. Run by "Build Cloud Server" on GitHub Actions, to find the
# release the gates hold a pull request to.
#
#   cloud/deploy/github/latest_release.sh
#
# Environment: GH_TOKEN (contents: read), GITHUB_REPOSITORY. Prints the tag, or nothing where the
# repository has no published release (GitHub answers 404). Any other failure, and a tag that is
# not a version tag, fails.

set -euo pipefail

: "${GITHUB_REPOSITORY:?}"
answer="$(mktemp)"
readonly answer
trap 'rm -f "$answer"' EXIT

if tag="$(gh api "repos/${GITHUB_REPOSITORY}/releases/latest" --jq .tag_name 2> "$answer")"; then
  if [[ ! "$tag" =~ ^v[0-9]+(\.[0-9]+)*$ ]]; then
    printf 'The latest release is tagged %q, which is not a version tag.\n' "$tag" >&2
    exit 1
  fi
  echo "$tag"
  exit 0
fi

if grep --quiet --fixed-strings "(HTTP 404)" "$answer"; then
  exit 0
fi
echo "GitHub did not say which release is the latest:" >&2
cat "$answer" >&2
exit 1
