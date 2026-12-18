#!/usr/bin/env bash
# Leaves the old Cloud Build account of an environment's project the one right its trigger needs
# (#602), or checks that it holds no other. Run from the operator's machine under the owner's
# Google login; bootstrap.sh runs "make" after it makes the trigger:
#
#   infra/bootstrap/trigger_rights.sh make  staging|production
#   infra/bootstrap/trigger_rights.sh check staging|production
#
# The account is Google's own, PROJECT_NUMBER@cloudbuild.gserviceaccount.com. Google grants it
# roles/cloudbuild.builds.builder on the whole project when Cloud Build's API is turned on: 78
# rights, among them reading, writing and deleting the objects of every bucket, the
# OpenTofu state's and the ledger's among them. Our builds do not run as it (the trigger names the
# pipeline's account), but a trigger starts every build it makes as this account, so the account
# must keep cloudbuild.builds.create, as Google's Cloud Build pages say: without it no run starts.
#
# "make" leaves it that one right. It makes the custom role "triggerStarts", which holds
# cloudbuild.builds.create and nothing else (or gives the role back its one right, or brings the
# role back if it was deleted), grants it to the account, and only then takes
# roles/cloudbuild.builds.builder away, so that the trigger is never left without the right. It
# ends by printing the command that gives the broad role back should a run then fail to start, and
# every role the account holds on the project. Run again, it changes nothing. It touches only
# grants without a condition: a grant under a condition gives the right only when the condition
# holds, so it is never taken for the role, and one already there is printed and left.
#
# "check" prints every role the account holds on the project, and fails, loudly, unless that is
# triggerStarts alone, granted without a condition, at stage GA (a disabled role grants nothing),
# holding cloudbuild.builds.create alone. It is how production's grants are read: no account but
# the owner's may read that project's policy. It reads the project's policy only: it does not see
# a grant to the account on a bucket, a service account, the folder or the Organization.

set -euo pipefail
# A command that fails inside $(...) stops the script too.
shopt -s inherit_errexit

readonly ROLE_ID="triggerStarts"
readonly RIGHT="cloudbuild.builds.create"
readonly BROAD="roles/cloudbuild.builds.builder"

usage() {
  sed -n '2,7p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -eq 2 ]] || usage
readonly ACTION="$1" ENVIRONMENT="$2"

case "$ENVIRONMENT" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production) readonly PROJECT_ID="inferno-racing-prod" ;;
  *) usage ;;
esac
case "$ACTION" in
  make | check) ;;
  *) usage ;;
esac

# Every command names its project: the login's own default project is never used or changed.
g() { gcloud --quiet "$@"; }

readonly ROLE="projects/${PROJECT_ID}/roles/${ROLE_ID}"
PROJECT_NUMBER="$(g projects describe "$PROJECT_ID" --format='value(projectNumber)')"
readonly PROJECT_NUMBER
if [[ ! "$PROJECT_NUMBER" =~ ^[0-9]+$ ]]; then
  echo "${PROJECT_ID}: no project number" >&2
  exit 1
fi
readonly ACCOUNT="serviceAccount:${PROJECT_NUMBER}@cloudbuild.gserviceaccount.com"

# A read that failed stops the script, saying which. Each read is an assignment of its own, as
# one inside another command's words ("<<< $(...)", an argument) sets no exit status and would
# not stop it.
unread() {
  echo "${PROJECT_ID}: $1 could not be read" >&2
  exit 1
}

# The roles the account holds on the project, one a line; one granted under a condition is
# followed by " (under a condition)", so that it never matches the role itself. The whole policy
# is read and the account's lines are chosen here, between "|", which no role or member holds;
# the condition is read as "conditional" or nothing, never as its own text.
held() {
  local policy role member condition
  policy="$(g projects get-iam-policy "$PROJECT_ID" --flatten='bindings[].members' \
    --format='value[separator="|"](bindings.role,bindings.members,bindings.condition.yesno(yes=conditional,no=""))')" ||
    unread "the project's policy"
  while IFS='|' read -r role member condition; do
    if [[ "$member" == "$ACCOUNT" ]]; then
      if [[ -n "$condition" ]]; then
        printf '%s (under a condition)\n' "$role"
      else
        printf '%s\n' "$role"
      fi
    fi
  done <<< "$policy"
}

# holds ROLE ROLES: ROLES, one a line, has ROLE.
holds() { grep --quiet --line-regexp --fixed-strings -- "$1" <<< "$2"; }

# The custom role's state: "missing", "deleted", or its stage and its rights, "STAGE|RIGHTS".
role_state() {
  local listed described deleted stage rights
  listed="$(g iam roles list --project="$PROJECT_ID" --show-deleted --format='value[separator="|"](name,deleted)')" ||
    unread "the project's roles"
  if ! grep --quiet --fixed-strings -- "${ROLE}|" <<< "$listed"; then
    echo "missing"
    return
  fi
  described="$(g iam roles describe "$ROLE_ID" --project="$PROJECT_ID" \
    --format='value[separator="|"](deleted,stage,includedPermissions.list(separator=" "))')" ||
    unread "the role ${ROLE_ID}"
  IFS='|' read -r deleted stage rights <<< "$described"
  if [[ "${deleted,,}" == "true" ]]; then
    echo "deleted"
  else
    printf '%s|%s\n' "$stage" "$rights"
  fi
}

show() {
  local line
  echo "${PROJECT_ID}: the roles of ${ACCOUNT#serviceAccount:} on the project:"
  if [[ -z "$1" ]]; then
    echo "  none"
  else
    while IFS= read -r line; do
      echo "  $line"
    done <<< "$1"
  fi
}

case "$ACTION" in
  make)
    state="$(role_state)"
    case "$state" in
      missing)
        g iam roles create "$ROLE_ID" --project="$PROJECT_ID" --title="Starts a triggered build" \
          --description="The one right the old Cloud Build account keeps: a trigger starts its builds as it (infra/bootstrap/trigger_rights.sh)." \
          --permissions="$RIGHT" --stage=GA > /dev/null
        echo "${PROJECT_ID}: role ${ROLE_ID} made"
        ;;
      deleted)
        g iam roles undelete "$ROLE_ID" --project="$PROJECT_ID" > /dev/null
        g iam roles update "$ROLE_ID" --project="$PROJECT_ID" --permissions="$RIGHT" --stage=GA > /dev/null
        echo "${PROJECT_ID}: role ${ROLE_ID} was deleted; brought back, at stage GA with ${RIGHT} alone"
        ;;
      "GA|$RIGHT")
        echo "${PROJECT_ID}: role ${ROLE_ID} is at stage GA and holds ${RIGHT} alone"
        ;;
      *)
        # A role at any stage but GA is not taken as usable: a disabled one grants nothing.
        IFS='|' read -r stage rights <<< "$state"
        g iam roles update "$ROLE_ID" --project="$PROJECT_ID" --permissions="$RIGHT" --stage=GA > /dev/null
        echo "${PROJECT_ID}: role ${ROLE_ID} was at stage ${stage:-none} holding ${rights:-nothing}; it is at stage GA with ${RIGHT} alone now"
        ;;
    esac

    roles="$(held)"
    if holds "$ROLE" "$roles"; then
      echo "${PROJECT_ID}: the account holds ${ROLE_ID}"
    else
      g projects add-iam-policy-binding "$PROJECT_ID" --member="$ACCOUNT" --role="$ROLE" \
        --condition=None > /dev/null
      echo "${PROJECT_ID}: the account is given ${ROLE_ID}"
    fi

    # The broad role goes only once the policy shows the narrow one held.
    roles="$(held)"
    if ! holds "$ROLE" "$roles"; then
      echo "${PROJECT_ID}: the account does not hold ${ROLE_ID} without a condition: ${BROAD} is left in place" >&2
      exit 1
    fi
    if holds "$BROAD" "$roles"; then
      g projects remove-iam-policy-binding "$PROJECT_ID" --member="$ACCOUNT" --role="$BROAD" \
        --condition=None > /dev/null
      echo "${PROJECT_ID}: ${BROAD} taken away"
    else
      echo "${PROJECT_ID}: the account does not hold ${BROAD} without a condition"
    fi

    cat << EOF

A grant can take a few minutes to be honoured. If a run then fails to start (its first build, the
frame, never appears in Cloud Build's history), give the broad role back, say so in #602, and
start the run again:

  gcloud projects add-iam-policy-binding ${PROJECT_ID} --member=${ACCOUNT} --role=${BROAD} --condition=None

Read the account's roles at any time with: $0 check ${ENVIRONMENT}

EOF
    roles="$(held)"
    show "$roles"
    ;;

  check)
    failures=0
    loud() {
      printf '*** %s ***\n' "$1" >&2
      failures=$((failures + 1))
    }
    state="$(role_state)"
    case "$state" in
      missing) loud "${PROJECT_ID}: there is no role ${ROLE_ID} (run make)" ;;
      deleted) loud "${PROJECT_ID}: the role ${ROLE_ID} is deleted (run make)" ;;
      *)
        IFS='|' read -r stage rights <<< "$state"
        if [[ "$stage" != GA ]]; then
          loud "${PROJECT_ID}: the role ${ROLE_ID} is at stage ${stage:-none}, not GA: only GA is taken as usable, and a disabled role grants nothing (run make)"
        fi
        if [[ "$rights" != "$RIGHT" ]]; then
          loud "${PROJECT_ID}: the role ${ROLE_ID} holds other rights than ${RIGHT}: ${rights:-none} (run make)"
        fi
        ;;
    esac
    roles="$(held)"
    show "$roles"
    if holds "$ROLE" "$roles"; then
      :
    elif holds "$BROAD" "$roles"; then
      loud "${PROJECT_ID}: the account does not hold ${ROLE_ID} without a condition (run make)"
    else
      loud "${PROJECT_ID}: the account holds neither ${ROLE_ID} nor ${BROAD} without a condition: no triggered run is sure to start (run make)"
    fi
    while IFS= read -r role; do
      if [[ "$role" == *" (under a condition)" ]]; then
        loud "${PROJECT_ID}: the account holds ${role}, which it does not need (take it away: make leaves a grant under a condition)"
      elif [[ -n "$role" && "$role" != "$ROLE" ]]; then
        loud "${PROJECT_ID}: the account holds ${role}, which it does not need (run make, or take it away)"
      fi
    done <<< "$roles"
    if [[ $failures -gt 0 ]]; then
      echo "${PROJECT_ID}: CHECK FAILED (${failures})" >&2
      exit 1
    fi
    echo "${PROJECT_ID}: the account holds ${ROLE_ID} alone, without a condition, at stage GA with ${RIGHT} alone"
    ;;
esac
