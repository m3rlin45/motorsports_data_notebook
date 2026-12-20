#!/usr/bin/env bash
# Rehearses this commit's database steps from empty (#645; staging only): production's run that
# turns its switch on runs `guard` and `migrate` on a database with nothing in it, every file
# from 0001 and the policy script in one go, while staging's database grew a file or two at a time.
# So each staging run makes an empty database beside the real one on the same instance, through
# Cloud SQL's API as OpenTofu made the real one, runs the run's own `guard` and `migrate` jobs
# on it (the same image and logins, told another database for that execution alone), and drops
# it. A commit whose rehearsal fails is not marked, so it cannot be released.
#
# What it does not rehearse: making the roles from nothing. Roles, their memberships and the
# logins' limits belong to the instance, which staging's real database shares; the rehearsal
# makes what lives in a database (schemas, who may connect, every table, grant, policy and
# function) and runs the catalog test over it. cloud/Tests/PolicyTests.cs holds that a rehearsal
# beside the real database, then dropped, leaves the real one's next deploy nothing to change.
#
# Each run's database is its own, named for the run: rehearsal_<when this step began, in seconds
# since 1970>_<the build's id, in lowercase letters, digits and underscores>, at most PostgreSQL's
# 63 characters. Every name begins rehearsal_, which the real database's may not, so neither
# the making nor the dropping here can reach the real one, whatever the build's id holds.
. cloud/deploy/steps/lib.sh
set -o pipefail

readonly PREFIX="rehearsal_"
# The one name the first form of this step gave every run's database. No run makes it now, so one
# that is there was left by a run of that form that was stopped, and goes.
readonly FIRST_FORM="rehearsal"

instance="$(database)"
if [[ -z "$instance" ]]; then
  echo "this environment has no database; nothing to rehearse"
  exit 0
fi
# OpenTofu's name for the instance is its connection name, project:region:instance.
readonly INSTANCE="${instance##*:}"

real="$(settings_of server | tr ',' '\n' | sed -n 's/^DATABASE_NAME=//p')"
if [[ -z "$real" || "$real" == "$PREFIX"* || "$real" == "$FIRST_FORM" ]]; then
  echo "rehearsal: the real database's name ('$real') is missing, is $FIRST_FORM or begins $PREFIX; nothing is made or dropped"
  exit 1
fi

# The longest a run lives: its pipeline's timeout, as this commit's file has it. A database whose
# name says it was made longer ago than that is one whose run is over (made after its build
# began, which ended by then), and is a leftover.
lifetime="$(sed -n 's/^timeout: \([0-9][0-9]*\)s$/\1/p' "cloud/deploy/$ENVIRONMENT.yaml")"
if [[ -z "$lifetime" ]]; then
  echo "rehearsal: cloud/deploy/$ENVIRONMENT.yaml gives no timeout, so no leftover's run is known to be over"
  exit 1
fi

id="$(printf '%s' "${BUILD_ID:-}" | tr '[:upper:]' '[:lower:]' | tr -c 'a-z0-9' '_')"
if [[ ! "$id" =~ [a-z0-9] ]]; then
  echo "rehearsal: the build's id ('${BUILD_ID:-}') names no run; nothing is made"
  exit 1
fi
began="$(date +%s)"
REHEARSAL="${PREFIX}${began}_${id}"
readonly REHEARSAL="${REHEARSAL:0:63}"

# names: the instance's databases, one a line; fails, saying so, when they cannot be listed.
names() {
  if ! gcloud sql databases list --instance="$INSTANCE" --project="$PROJECT_ID" --format='value(name)'; then
    echo "rehearsal: the instance's databases could not be listed" >&2
    return 1
  fi
}

# drop NAME: that rehearsal's database gone, if it is there. A connection of the jobs that the
# server still counts keeps it from being dropped for a moment, so it is asked again. Fails when
# the databases cannot be listed, as when it cannot be dropped: either way it may be left.
drop() {
  local name="$1" tries=0 listed
  while :; do
    listed="$(names)" || return 1
    grep --quiet --line-regexp --fixed-strings -- "$name" <<<"$listed" || return 0
    if gcloud sql databases delete "$name" --instance="$INSTANCE" --project="$PROJECT_ID" --quiet; then
      echo "rehearsal: database $name dropped"
      return 0
    fi
    tries=$((tries + 1))
    if [[ $tries -ge 6 ]]; then
      echo "rehearsal: database $name could not be dropped"
      return 1
    fi
    sleep 10
  done
}

# The leftovers of runs that are over: a run stopped before its own drop, or one whose drop failed.
# One whose run may still be going (made within the lifetime), or whose name says nothing of
# when, is left alone; which runs are going now is not asked.
listed="$(names)"
for name in $listed; do
  if [[ "$name" == "$FIRST_FORM" ]]; then
    drop "$name" || echo "rehearsal: the leftover $name is left; a later run drops it"
    continue
  fi
  [[ "$name" == "$PREFIX"* && "$name" != "$REHEARSAL" ]] || continue
  made="${name#"$PREFIX"}"
  made="${made%%_*}"
  if [[ ! "$made" =~ ^[0-9]+$ ]]; then
    echo "rehearsal: $name says nothing of when it was made; left"
  elif ((began - 10#$made <= lifetime)); then
    echo "rehearsal: $name may be another run's, still going; left"
  else
    drop "$name" || echo "rehearsal: the leftover $name is left; a later run drops it"
  fi
done

trap 'drop "$REHEARSAL" || echo "rehearsal: database $REHEARSAL is left; a later run drops it once this run is over"' EXIT
gcloud sql databases create "$REHEARSAL" --instance="$INSTANCE" --project="$PROJECT_ID" --quiet
echo "rehearsal: database $REHEARSAL made, empty"

run_job guard "DATABASE_NAME=$REHEARSAL"
run_job migrate "DATABASE_NAME=$REHEARSAL"
echo "rehearsal: this commit's guard and migrate passed on an empty database"
