#!/usr/bin/env bash
# The gate on staging's run (#449 A2; #433, ruling 50): every other workflow that ran for this
# commit's push to master has to pass. Run by "Deploy Cloud (staging)" on GitHub Actions.
#
# It waits for the other workflows to finish, then writes `passed=true` or `passed=false` to
# GITHUB_OUTPUT. A master with any workflow failing, or cancelled because a newer commit landed,
# is skipped: this script never fails for that, and opens nothing.
#
# A workflow that did not run for the commit (one limited to some paths) is not in the list and
# does not count.
#
# Environment: GH_TOKEN (actions: read), GITHUB_REPOSITORY, GITHUB_SHA, GITHUB_RUN_ID,
# GITHUB_OUTPUT. To try it by hand, set GATE_SETTLE=0 and name any commit of master.

set -euo pipefail

: "${GITHUB_REPOSITORY:?}" "${GITHUB_SHA:?}" "${GITHUB_RUN_ID:?}" "${GITHUB_OUTPUT:?}"

# The workflows of one push are queued within seconds of each other, but not at once: the list is
# read only after this long, and has to hold still between two readings.
readonly SETTLE="${GATE_SETTLE:-90}"
readonly INTERVAL="${GATE_INTERVAL:-30}"
# The slowest workflows (the desktop apps' builds) take well under this.
readonly LIMIT="${GATE_LIMIT:-7200}"

# Every other workflow run of this commit's push: one line each, "status conclusion name".
runs() {
  gh api --paginate \
    "repos/${GITHUB_REPOSITORY}/actions/runs?head_sha=${GITHUB_SHA}&event=push&per_page=100" \
    --jq ".workflow_runs[] | select(.id != ${GITHUB_RUN_ID}) | \"\(.status) \(.conclusion // \"-\") \(.name)\"" \
    | sort
}

decide() {
  local passed="$1" why="$2"
  echo "passed=${passed}" >> "$GITHUB_OUTPUT"
  if [[ "$passed" == true ]]; then
    echo "::notice title=Gate passed::${why}"
  else
    echo "::warning title=Staging's run skipped::${why}"
  fi
  exit 0
}

sleep "$SETTLE"
readonly DEADLINE=$(($(date +%s) + LIMIT))
previous="(not read yet)"
while :; do
  current="$(runs)"
  echo "--- $(date -u +%H:%M:%S)"
  echo "${current:-(no other workflow ran for this commit)}"

  if [[ "$current" == "$previous" ]] && { [[ -z "$current" ]] || ! grep --quiet --invert-match '^completed ' <<<"$current"; }; then
    # The list held still and every run in it has finished.
    failed="$(grep --invert-match --extended-regexp '^(completed (success|skipped|neutral) .*)?$' <<<"$current" || true)"
    if [[ -z "$failed" ]]; then
      decide true "Every other workflow of ${GITHUB_SHA} passed."
    fi
    decide false "Not every workflow of ${GITHUB_SHA} passed: $(cut --delimiter=' ' --fields=2- <<<"$failed" | paste --serial --delimiters=';')"
  fi

  if [[ "$(date +%s)" -ge "$DEADLINE" ]]; then
    decide false "The other workflows of ${GITHUB_SHA} had not finished after ${LIMIT} s."
  fi
  previous="$current"
  sleep "$INTERVAL"
done
