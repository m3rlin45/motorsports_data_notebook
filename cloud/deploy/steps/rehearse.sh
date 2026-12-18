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
# The database's name is written here and nowhere else, and is never the real one's: it is
# dropped before it is made (one left by a run that was stopped) and after, whatever happened.
. cloud/deploy/steps/lib.sh
set -o pipefail

readonly REHEARSAL="rehearsal"

instance="$(database)"
if [[ -z "$instance" ]]; then
  echo "this environment has no database; nothing to rehearse"
  exit 0
fi
# OpenTofu's name for the instance is its connection name, project:region:instance.
readonly INSTANCE="${instance##*:}"

# drop: the rehearsal's database gone, if it is there. A connection of the jobs that the server
# still counts keeps it from being dropped for a moment, so it is asked again.
drop() {
  local tries=0 names
  while names="$(gcloud sql databases list --instance="$INSTANCE" --project="$PROJECT_ID" --format='value(name)')" &&
    grep --quiet --line-regexp --fixed-strings -- "$REHEARSAL" <<< "$names"; do
    if gcloud sql databases delete "$REHEARSAL" --instance="$INSTANCE" --project="$PROJECT_ID" --quiet; then
      echo "rehearsal: database $REHEARSAL dropped"
      return 0
    fi
    tries=$((tries + 1))
    if [[ $tries -ge 6 ]]; then
      echo "rehearsal: database $REHEARSAL could not be dropped; the next run drops it"
      return 1
    fi
    sleep 10
  done
}

drop
trap 'drop || true' EXIT
gcloud sql databases create "$REHEARSAL" --instance="$INSTANCE" --project="$PROJECT_ID" --quiet
echo "rehearsal: database $REHEARSAL made, empty"

run_job guard "DATABASE_NAME=$REHEARSAL"
run_job migrate "DATABASE_NAME=$REHEARSAL"
echo "rehearsal: this commit's guard and migrate passed on an empty database"
