#!/usr/bin/env bash
# Runs the deploy's steps and its issue script against stand-ins for gcloud, curl and gh, for the
# behaviours a healthy pipeline never shows (#449, "Done when"): a revision that fails its check
# gets no traffic and no release tag, and a second failure is a comment on the issue that is open.
# Stand-ins prove what the scripts ask for, not that Google Cloud or GitHub then does it.
#
#   cloud/deploy/tests/deploy_test.sh

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
readonly ROOT
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly COMMIT_A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
readonly COMMIT_B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
failures=0

expect() {
  local what="$1"
  shift
  if "$@"; then
    echo "ok    $what"
  else
    echo "FAIL  $what"
    failures=$((failures + 1))
  fi
}

# expect_not WHAT COMMAND...: the command must fail (or, of a look in the calls, find nothing).
expect_not() {
  local what="$1"
  shift
  if "$@"; then
    echo "FAIL  $what"
    failures=$((failures + 1))
  else
    echo "ok    $what"
  fi
}

# The steps, with /workspace (which a build has and this machine has not) moved under $work.
mkdir -p "$work/src/cloud/deploy" "$work/bin"
cp -R "$ROOT/cloud/deploy/steps" "$work/src/cloud/deploy/steps"
sed --in-place "s#/workspace#$work/workspace#g" "$work/src/cloud/deploy/steps/lib.sh"

# Stand-ins. Each call is written to $work/calls; curl answers /version with $SERVING.
cat > "$work/bin/gcloud" <<'STUB'
#!/usr/bin/env bash
echo "gcloud $*" >> "$CALLS"
STUB
cat > "$work/bin/curl" <<'STUB'
#!/usr/bin/env bash
url="${*: -1}"
case "$url" in
  */version) printf '{"commit":"%s"}' "$SERVING" ;;
  */health) [[ "$*" == *--write-out* ]] || printf '{"status":"ok"}' ;;
esac
STUB
# Time passes a minute at each look and no wait is real, so that a check which cannot pass ends.
cat > "$work/bin/date" <<'STUB'
#!/usr/bin/env bash
now="$(cat "$CLOCK" 2>/dev/null || echo 0)"
echo $((now + 60)) > "$CLOCK"
echo "$now"
STUB
printf '#!/usr/bin/env bash\n' > "$work/bin/sleep"
cat > "$work/bin/gh" <<'STUB'
#!/usr/bin/env bash
if [[ "$1 $2" == "issue list" ]]; then
  echo "${OPEN_ISSUE:-}"
else
  echo "gh $*" >> "$CALLS"
fi
STUB
chmod +x "$work/bin/"*
export CALLS="$work/calls" CLOCK="$work/clock"

# step NAME: runs a step of a staging run for COMMIT_A, as the pipeline would.
step() {
  (cd "$work/src" && PATH="$work/bin:$PATH" ENVIRONMENT=staging COMMIT="$COMMIT_A" \
    bash "cloud/deploy/steps/$1.sh") > "$work/out" 2>&1
}
called() { grep --quiet --fixed-strings -- "$1" "$CALLS" 2>/dev/null; }
fresh() {
  rm -rf "$work/workspace" "$CALLS" "$CLOCK"
  mkdir -p "$work/workspace/run"
  echo "server-00007 https://candidate.example https://service.example" > "$work/workspace/run/revision"
}

# --- A revision that fails its check ---------------------------------------------------------------

fresh
export SERVING="$COMMIT_B"
expect_not "check fails when the new revision answers another commit" step check
expect_not "  and it asks Google Cloud for nothing: the traffic is where it was" called "gcloud"

fresh
export SERVING="$COMMIT_A"
expect "check passes when the new revision answers this commit" step check
expect_not "  and still moves no traffic itself" called "update-traffic"

# --- Traffic, and the tag production looks for -----------------------------------------------------

fresh
expect "traffic moves all of it to the checked revision" step traffic
expect "  by name" called "update-traffic server --project=inferno-racing-staging --region=asia-northeast1 --quiet --to-revisions=server-00007=100"
expect_not "  and does not mark the image: a later step can still fail" called "tags add"

fresh
expect "mark tags the image as the one staging ran" step mark
expect "  with staging-<commit>" called "tags add --quiet asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server:$COMMIT_A asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server:staging-$COMMIT_A"

fresh
echo "$COMMIT_B is serving" > "$work/workspace/run/superseded"
expect "a superseded run's mark passes" step mark
expect_not "  and tags nothing" called "gcloud"

# In the pipeline mark comes last, after everything that can fail.
expect "mark is the last step of staging's run" \
  bash -c 'test "$(grep "^  - id: " "$1" | tail -1)" = "  - id: mark"' _ "$ROOT/cloud/deploy/staging.yaml"
expect "production's run marks nothing" \
  bash -c '! grep --quiet "mark.sh" "$1"' _ "$ROOT/cloud/deploy/production.yaml"

# --- The issue that says an environment is broken ---------------------------------------------------

# report RESULT: runs report.sh for a staging run of COMMIT_A; OPEN_ISSUE is the open issue, if any.
report() {
  rm -f "$CALLS"
  PATH="$work/bin:$PATH" GITHUB_REPOSITORY=owner/repository GITHUB_REPOSITORY_OWNER=owner \
    GITHUB_SERVER_URL=https://github.example GITHUB_RUN_ID=123 \
    bash "$ROOT/cloud/deploy/github/report.sh" staging "$COMMIT_A" "$1" check https://console.example/build \
    > "$work/out" 2>&1
}

export OPEN_ISSUE=""
expect "a first failure runs" report failed
expect "  and opens the issue, assigned to the owner" called "gh issue create --repo owner/repository --title Cloud deploy failing: staging"
expect "  (assignee and label)" called "--assignee owner --label cloud"
expect "  naming the step that failed" called "Failed at: \`check\`"

export OPEN_ISSUE="7"
expect "a second failure runs" report failed
expect "  and is a comment on the open issue" called "gh issue comment 7 --repo owner/repository"
expect_not "  not a second issue" called "issue create"

expect "a pass with the issue open runs" report passed
expect "  and closes it" called "gh issue close 7 --repo owner/repository"

export OPEN_ISSUE=""
expect "a pass with no issue open runs" report passed
expect "  and does nothing" bash -c '! test -s "$1"' _ "$CALLS"

[[ "$failures" -eq 0 ]] || { echo "$failures failed"; exit 1; }
echo "the steps and the issue script ask for what they should"
