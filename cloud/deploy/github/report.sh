#!/usr/bin/env bash
# Keeps one issue per environment that says "the deploy is broken now" (#449 A2). Run by the
# deploy workflows on GitHub Actions after run.sh, whatever its result.
#
#   report.sh ENVIRONMENT COMMIT RESULT [STEP] [URL]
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

readonly TITLE="Cloud deploy failing: ${ENVIRONMENT}"
readonly WORKFLOW_RUN="${GITHUB_SERVER_URL}/${GITHUB_REPOSITORY}/actions/runs/${GITHUB_RUN_ID}"
readonly COMMIT_URL="${GITHUB_SERVER_URL}/${GITHUB_REPOSITORY}/commit/${COMMIT}"

# The open issue this script made earlier, if there is one. Anyone may open an issue with the
# same title in a public repository, so only one written by GitHub Actions counts.
issue="$(gh issue list --repo "$GITHUB_REPOSITORY" --state open --search "in:title \"${TITLE}\"" \
  --json number,title,author --limit 50 \
  --jq "[.[] | select(.title == \"${TITLE}\" and (.author.login | test(\"^(app/)?github-actions\")))][0].number // empty")"

if [[ "$RESULT" == passed ]]; then
  if [[ -n "$issue" ]]; then
    gh issue close "$issue" --repo "$GITHUB_REPOSITORY" \
      --comment "The run for [\`${COMMIT:0:12}\`](${COMMIT_URL}) passed ([workflow run](${WORKFLOW_RUN})). ${ENVIRONMENT} is deploying again."
  fi
  exit 0
fi

body="$(cat <<BODY
The ${ENVIRONMENT} run failed.

- Commit: [\`${COMMIT:0:12}\`](${COMMIT_URL})
- Failed at: \`${STEP:-unknown}\`
- Run in Cloud Build: ${URL:-not started}
- Workflow run: ${WORKFLOW_RUN}

The log is in the Google Cloud project and is not copied here. This issue is closed by the next ${ENVIRONMENT} run that passes.
BODY
)"

if [[ -n "$issue" ]]; then
  gh issue comment "$issue" --repo "$GITHUB_REPOSITORY" --body "$body"
else
  gh issue create --repo "$GITHUB_REPOSITORY" --title "$TITLE" --body "$body" \
    --assignee "$GITHUB_REPOSITORY_OWNER" --label cloud
fi
