#!/usr/bin/env bash
# Keeps one issue per environment that says "the deploy is broken now" (#449 A2), and one that says
# so of staging's acceptance run (#979). Run by the deploy workflows on GitHub Actions after run.sh
# or accept.sh, whatever its result.
#
#   report.sh ENVIRONMENT COMMIT RESULT [STEP] [URL]
#   report.sh acceptance COMMIT RESULT [STEP]
#
# A failed run opens the issue, assigned to the repository's owner; a later failure is a comment
# on it; the next run that passes closes it. The issue carries the commit, the step that failed
# and a link to the run in the Google Cloud console, and never the log: the issues are public.
#
# Environment: GH_TOKEN (issues: write), GITHUB_REPOSITORY, GITHUB_REPOSITORY_OWNER,
# GITHUB_SERVER_URL, GITHUB_RUN_ID.

set -euo pipefail

readonly ENVIRONMENT="$1" COMMIT="$2" RESULT="$3" STEP="${4:-}" URL="${5:-}"
: "${GITHUB_REPOSITORY:?}" "${GITHUB_REPOSITORY_OWNER:?}" "${GITHUB_SERVER_URL:?}" "${GITHUB_RUN_ID:?}"

case "$ENVIRONMENT" in
  acceptance)
    readonly TITLE="Cloud acceptance run failing: staging" AGAIN="Staging passes its acceptance run again."
    readonly WHERE="The log is the workflow run's, and is not copied here."
    ;;
  *)
    readonly TITLE="Cloud deploy failing: ${ENVIRONMENT}" AGAIN="${ENVIRONMENT} is deploying again."
    readonly WHERE="The log is in the Google Cloud project and is not copied here."
    ;;
esac
readonly WORKFLOW_RUN="${GITHUB_SERVER_URL}/${GITHUB_REPOSITORY}/actions/runs/${GITHUB_RUN_ID}"
readonly COMMIT_URL="${GITHUB_SERVER_URL}/${GITHUB_REPOSITORY}/commit/${COMMIT}"

issue="$(gh issue list --repo "$GITHUB_REPOSITORY" --state open --search "in:title \"${TITLE}\"" \
  --json number,title,author --limit 50 \
  --jq "[.[] | select(.title == \"${TITLE}\" and (.author.login | test(\"^(app/)?github-actions\")))][0].number // empty")"

if [[ "$RESULT" == passed ]]; then
  if [[ -n "$issue" ]]; then
    gh issue close "$issue" --repo "$GITHUB_REPOSITORY" \
      --comment "The run for [\`${COMMIT:0:12}\`](${COMMIT_URL}) passed ([workflow run](${WORKFLOW_RUN})). ${AGAIN}"
  fi
  exit 0
fi

BUILD=""
if [[ "$ENVIRONMENT" != acceptance ]]; then
  BUILD="- Run in Cloud Build: ${URL:-not started}"$'\n'
fi
body="$(cat <<BODY
The ${ENVIRONMENT} run failed.

- Commit: [\`${COMMIT:0:12}\`](${COMMIT_URL})
- Failed at: \`${STEP:-unknown}\`
${BUILD}- Workflow run: ${WORKFLOW_RUN}

${WHERE} This issue is closed by the next ${ENVIRONMENT} run that passes.
BODY
)"

if [[ -n "$issue" ]]; then
  gh issue comment "$issue" --repo "$GITHUB_REPOSITORY" --body "$body"
else
  gh issue create --repo "$GITHUB_REPOSITORY" --title "$TITLE" --body "$body" \
    --assignee "$GITHUB_REPOSITORY_OWNER" --label cloud
fi
