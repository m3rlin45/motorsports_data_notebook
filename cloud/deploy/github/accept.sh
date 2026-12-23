#!/usr/bin/env bash
# The acceptance run on staging after a deploy (#979): the test tool's one command
# (cloud/TestTool, "acceptance"), with what the workflow needs to report it. Run by "Deploy Cloud
# (staging)" on GitHub Actions, signed in to Google Cloud as the test operator, with the tool built.
#
#   accept.sh COMMIT
#
# The run proves the commit that staging serves, so it does not begin while another one serves. A
# run that fails when another commit has taken its place meanwhile says nothing of either.
#
# It writes to GITHUB_OUTPUT: result (passed | failed | superseded) and step (the first step that
# failed). What it prints is public: the tool says ids and test addresses alone. It exits 1 when
# the run failed.

set -euo pipefail

readonly COMMIT="$1"
: "${GITHUB_OUTPUT:?}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
readonly ROOT

finish() {
  local result="$1" step="$2" why="$3"
  printf 'result=%s\nstep=%s\n' "$result" "$step" >> "$GITHUB_OUTPUT"
  if [[ "$result" == failed ]]; then
    echo "::error title=acceptance::${why}"
    exit 1
  fi
  echo "::notice title=acceptance::${why}"
  exit 0
}

# Sets serving to this commit where both services answer it, to another where one of them does
# not, and to nothing where one could not be asked.
read_serving() {
  local site answered
  serving="$COMMIT"
  for site in https://staging.inferno.racing https://auth.staging.inferno.racing; do
    answered="$(curl --silent --fail --max-time 30 --retry 3 "${site}/version" | sed -n 's/^{"commit":"\([0-9a-f]\{40\}\)"}$/\1/p' || true)"
    if [[ -z "$answered" ]]; then serving=""; return; fi
    if [[ "$answered" != "$COMMIT" ]]; then serving="$answered"; fi
  done
}

read_serving
if [[ -z "$serving" ]]; then
  finish failed "version" "Staging did not say which commit it serves."
fi
if [[ "$serving" != "$COMMIT" ]]; then
  finish superseded "" "Skipped: staging serves ${serving}, not ${COMMIT}."
fi

said="$(mktemp)"
trap 'rm -f "$said"' EXIT
if dotnet run --no-build --project "${ROOT}/cloud/TestTool/InfernoCloud.TestTool.csproj" -- acceptance | tee "$said"; then
  finish passed "" "The acceptance run passed for ${COMMIT}."
fi

read_serving
if [[ -n "$serving" && "$serving" != "$COMMIT" ]]; then
  finish superseded "" "Superseded: staging came to serve ${serving} during the run for ${COMMIT}, so its failure is not reported."
fi
step="$(sed -n 's/^failed \([a-z-]*\): .*/\1/p' "$said" | head -n 1)"
finish failed "${step:-the tool}" "The acceptance run failed at '${step:-the tool}' for ${COMMIT}."
