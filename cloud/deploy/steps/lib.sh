# shellcheck shell=sh disable=SC2034
# Sourced by every step of a run (cloud/deploy/<environment>.yaml). Plain POSIX sh: the
# OpenTofu image has no bash.
#
# A step is given ENVIRONMENT and COMMIT by the pipeline and runs at the repository's root.

set -eu

: "${ENVIRONMENT:?}" "${COMMIT:?}"

REGION="asia-northeast1"

case "$ENVIRONMENT" in
  staging) PROJECT_ID="inferno-racing-staging" ;;
  production) PROJECT_ID="inferno-racing-prod" ;;
  *)
    echo "unknown environment '$ENVIRONMENT'"
    exit 1
    ;;
esac

# The images are in staging's repository, whichever environment runs them: an image is built
# once, by staging's run, and production takes the one staging ran (#449 A2). One image holds
# every service (#434 B10); its name is from when there was one.
IMAGE="asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server"

# Where one step leaves what a later one reads. /workspace is shared by a run's steps.
RUN_DIR="/workspace/run"

# A run for a commit older than the one serving does nothing (see order.sh): each later step
# ends here, and the run passes.
if [ -e "$RUN_DIR/superseded" ]; then
  echo "superseded: $(cat "$RUN_DIR/superseded")"
  exit 0
fi

# read_list NAME: what this environment has of NAME, as the infra step wrote it from OpenTofu's
# outputs: `services` (the Cloud Run services, in the order a run takes them) or `sites` (the
# Hosting sites, each as <the service it is in front of>=<site id>). Words separated by spaces.
# An environment held back from a piece (production's switch, #434 B10) does not list it, and
# that is all a step knows of the switch. Take it into a variable before looping over it, so
# that a run with no list stops there:
#   services="$(read_list services)"
read_list() {
  if [ ! -s "$RUN_DIR/$1" ]; then
    echo "the infra step left no list of $1 in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/$1"
}

# database: the environment's database, as OpenTofu names its instance, or nothing where the
# environment has none (production, until its switch is on). The infra step wrote it; a run of
# which that step left nothing stops here.
database() {
  if [ ! -e "$RUN_DIR/database" ]; then
    echo "the infra step left no word of a database in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/database"
}

# commands: the operator's commands this environment has (#434 B9), as the infra step wrote them
# from OpenTofu's `commands` output: Cloud Run jobs, separated by spaces, or nothing where the
# environment has none (production, until its switch is on). A run of which that step left
# nothing stops here, and is not read as "none".
commands() {
  if [ ! -e "$RUN_DIR/commands" ]; then
    echo "the infra step left no word of the operator's commands in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/commands"
}

# scheduled: the jobs this environment starts on a schedule (#434 B8), as the infra step wrote them
# from OpenTofu's `scheduled` output: Cloud Run jobs, separated by spaces, or nothing where the
# environment has none (production, until its switch is on). A run of which that step left nothing
# stops here, and is not read as "none".
scheduled() {
  if [ ! -e "$RUN_DIR/scheduled" ]; then
    echo "the infra step left no word of the scheduled jobs in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/scheduled"
}

# iap: the services this environment has behind Identity-Aware Proxy (the master tool), as the infra
# step wrote them from OpenTofu's `iap` output, separated by spaces, or nothing. A run of which that
# step left nothing stops here, and is not read as "none".
iap() {
  if [ ! -e "$RUN_DIR/iap" ]; then
    echo "the infra step left no word of the services behind IAP in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/iap"
}

# authorization SERVICE URL: for a service behind IAP, a file holding the header a request to URL
# needs to pass it, printed by its path; for any other service nothing, which is no header. The
# header carries a JWT the pipeline's own account signs (gcloud iam service-accounts sign-jwt), its
# audience URL's every path, good for 15 minutes: with Google's managed OAuth client IAP takes no
# identity token of a service account's, and takes this (infra/modules/platform/master.tf). The
# token is in the file alone, never on a command line or in the log; remove the file when done.
authorization() {
  # Taken into a variable first: a run with no word of IAP stops here.
  behind="$(iap)"
  case " $behind " in
    *" $1 "*) ;;
    *) return 0 ;;
  esac
  account="$(gcloud config get-value account 2>/dev/null)"
  case "$account" in
    *@*.iam.gserviceaccount.com) ;;
    *)
      echo "$1: the run is signed in as no service account, so it cannot sign its way through IAP" >&2
      return 1
      ;;
  esac
  now="$(date +%s)"
  printf '{"iss":"%s","sub":"%s","aud":"%s/*","iat":%s,"exp":%s}' \
    "$account" "$account" "$2" "$now" "$((now + 900))" > "$RUN_DIR/claims.$1"
  if ! gcloud iam service-accounts sign-jwt "$RUN_DIR/claims.$1" "$RUN_DIR/jwt.$1" \
    --iam-account="$account" --quiet > /dev/null 2>&1; then
    rm -f "$RUN_DIR/claims.$1" "$RUN_DIR/jwt.$1"
    echo "$1: the pipeline's account could not sign a token for IAP" >&2
    return 1
  fi
  printf 'Authorization: Bearer %s\n' "$(cat "$RUN_DIR/jwt.$1")" > "$RUN_DIR/authorization.$1"
  rm -f "$RUN_DIR/claims.$1" "$RUN_DIR/jwt.$1"
  echo "$RUN_DIR/authorization.$1"
}

# settings_of SERVICE: what that service's revisions are told of the database and of the
# environment, as gcloud takes environment variables (NAME=value,NAME=value), or nothing where the
# environment has no database. The infra step wrote it, from OpenTofu's `settings` output.
settings_of() {
  if [ ! -e "$RUN_DIR/settings" ]; then
    echo "the infra step left no word of the services' settings in $RUN_DIR" >&2
    return 1
  fi
  # One word for each service, separated by spaces (the last has no line end after it).
  tr ' ' '\n' < "$RUN_DIR/settings" | while read -r entry || [ -n "$entry" ]; do
    case "$entry" in
      "$1="*) echo "${entry#*=}" ;;
    esac
  done
}

# command_of NAME: what the image is started with to be that service or that job
# (cloud/Dockerfile), its words separated by commas, as gcloud takes them. The deploy step sets
# it on every revision, run_job on a step's job, the commands step on an operator's command and
# the scheduled step on a scheduled job, with the image. An operator's command is given its own
# arguments after these when it is run (infra/bootstrap/make_team.sh, support_person.sh,
# break_glass.sh, delete_team.sh, prove_mail.sh).
command_of() {
  case "$1" in
    server) echo "server/InfernoCloud.Server.dll" ;;
    signin) echo "signin/InfernoCloud.SignIn.dll" ;;
    guard) echo "schema/InfernoCloud.Schema.dll,guard" ;;
    migrate) echo "schema/InfernoCloud.Schema.dll,migrate" ;;
    make-team) echo "signin/InfernoCloud.SignIn.dll,make-team" ;;
    support-person) echo "signin/InfernoCloud.SignIn.dll,support-person" ;;
    operator-action) echo "signin/InfernoCloud.SignIn.dll,operator-action" ;;
    jobs) echo "jobs/InfernoCloud.Jobs.dll,run" ;;
    break-glass) echo "signin/InfernoCloud.SignIn.dll,break-glass" ;;
    master) echo "master/InfernoCloud.Master.dll" ;;
    master-enrol) echo "master/InfernoCloud.Master.dll,enrol" ;;
    delete-team) echo "signin/InfernoCloud.SignIn.dll,delete-team" ;;
    # TEMPORARY (#434, slice 5): proves mail in staging; goes once mail is proved there.
    prove-mail) echo "signin/InfernoCloud.SignIn.dll,prove-mail" ;;
    *)
      echo "the image has no command for '$1'" >&2
      return 1
      ;;
  esac
}

# serves URL SERVICE [HEADER]: whether URL/health answers as that service and, where the environment
# has a database, as signed in to it; HEADER is a file of authorization's, for
# a service behind IAP. Every service of the image answers the same commit; its name is what tells
# one from another. (With no run around it, as in CI's check of the image, there is no database to
# ask of.)
serves() {
  signed_in=""
  if [ -s "$RUN_DIR/database" ]; then
    signed_in=',"database":"ok"'
  fi
  test "$(curl --silent --fail --max-time 30 ${3:+--header "@$3"} "$1/health")" = "{\"status\":\"ok\",\"service\":\"$2\"$signed_in}"
}

# run_job JOB: one of the run's steps on the database (#434 B10): the job is given this run's
# image and its command, started, and waited for. The step fails unless the job's one task
# succeeded, which it reads from the execution itself. What the job printed is copied here, so
# that the build's log says what a failed step found. SETTINGS (NAME=value,...), if given, are told
# to this execution alone, over what OpenTofu gave the job: the rehearsal's database (rehearse.sh).
# In an environment with no database there is no job, and the step passes having done nothing.
#   run_job JOB [SETTINGS]
run_job() {
  # Taken into a variable first: a run with no word of a database stops here, and is not read
  # as "no database".
  instance="$(database)"
  if [ -z "$instance" ]; then
    echo "$1: this environment has no database; nothing to do"
    return 0
  fi

  gcloud run jobs update "$1" --project="$PROJECT_ID" --region="$REGION" --quiet \
    --image="$(cat "$RUN_DIR/image")" --args="$(command_of "$1")"
  execution="$(gcloud run jobs execute "$1" --project="$PROJECT_ID" --region="$REGION" --async \
    ${2:+"--update-env-vars=$2"} --format='value(metadata.name)')"
  if [ -z "$execution" ]; then
    echo "$1: no execution was started"
    return 1
  fi
  echo "$1: execution $execution"

  # The job's own limit is ten minutes (OpenTofu); this gives up a little after it.
  deadline=$(($(date +%s) + 780))
  while :; do
    counts="$(gcloud run jobs executions describe "$execution" --project="$PROJECT_ID" --region="$REGION" \
      --format='value(status.succeededCount,status.failedCount,status.cancelledCount)' \
      | awk -F'\t' '{ print $1 + 0, $2 + 0, $3 + 0 }')"
    case "$counts" in
      "0 0 0" | "") ;;
      *) break ;;
    esac
    if [ "$(date +%s)" -ge "$deadline" ]; then
      echo "$1: execution $execution has not ended"
      return 1
    fi
    sleep 5
  done

  # The log reaches Cloud Logging a little after the job ends.
  sleep 10
  gcloud logging read --project="$PROJECT_ID" --order=asc --limit=500 --format='value(textPayload)' \
    "resource.type=\"cloud_run_job\" AND resource.labels.job_name=\"$1\" AND labels.\"run.googleapis.com/execution_name\"=\"$execution\"" \
    | sed "s/^/$1: /" || true

  if [ "$counts" != "1 0 0" ]; then
    echo "$1: execution $execution failed (succeeded, failed, cancelled: $counts)"
    return 1
  fi
  echo "$1: execution $execution succeeded"
}

# version_of URL [HEADER]: the commit a server answers at URL/version, or nothing; HEADER as serves.
version_of() {
  curl --silent --fail --max-time 30 ${2:+--header "@$2"} "$1/version" 2>/dev/null \
    | sed -n 's/^{"commit":"\([0-9a-f]\{40\}\)"}$/\1/p'
}

# wait_for_version URL SECONDS [HEADER]: until URL/version answers this run's commit; HEADER as serves.
wait_for_version() {
  deadline=$(($(date +%s) + $2))
  while :; do
    answered="$(version_of "$1" "${3:-}" || true)"
    if [ "$answered" = "$COMMIT" ]; then
      echo "$1/version answers $COMMIT"
      return 0
    fi
    if [ "$(date +%s)" -ge "$deadline" ]; then
      echo "$1/version answers '${answered}', not $COMMIT, after $2 s"
      return 1
    fi
    sleep 3
  done
}
