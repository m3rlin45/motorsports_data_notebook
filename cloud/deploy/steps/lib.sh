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

IMAGE="asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server"
PARSER_IMAGE="asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/parser"

RUN_DIR="/workspace/run"

if [ -e "$RUN_DIR/superseded" ]; then
  echo "superseded: $(cat "$RUN_DIR/superseded")"
  exit 0
fi

# Read OpenTofu's service or site list. Capture it before looping so a missing list fails the step.
read_list() {
  if [ ! -s "$RUN_DIR/$1" ]; then
    echo "the infra step left no list of $1 in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/$1"
}

database() {
  if [ ! -e "$RUN_DIR/database" ]; then
    echo "the infra step left no word of a database in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/database"
}

commands() {
  if [ ! -e "$RUN_DIR/commands" ]; then
    echo "the infra step left no word of the operator's commands in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/commands"
}

scheduled() {
  if [ ! -e "$RUN_DIR/scheduled" ]; then
    echo "the infra step left no word of the scheduled jobs in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/scheduled"
}

iap() {
  if [ ! -e "$RUN_DIR/iap" ]; then
    echo "the infra step left no word of the services behind IAP in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/iap"
}

private() {
  if [ ! -e "$RUN_DIR/private" ]; then
    echo "the infra step left no word of the private services in $RUN_DIR" >&2
    return 1
  fi
  cat "$RUN_DIR/private"
}

# The parser is an image of its own, and knows no database.
image_of() {
  case "$1" in
    parser) cat "$RUN_DIR/image.parser" ;;
    *) cat "$RUN_DIR/image" ;;
  esac
}

database_of() {
  case "$1" in
    parser) ;;
    *) database ;;
  esac
}

#   authorization SERVICE URL SERVICE_URL
# Return a header file for a service behind IAP or a private one, or no header for other services.
# IAP's managed client takes a self-signed JWT for URL/*, with a 15-minute lifetime. Cloud Run takes
# an identity token for the service's own address, whichever revision is asked. Keep either off the
# command line and out of logs.
authorization() {
  behind="$(iap)"
  hidden="$(private)"
  case " $behind $hidden " in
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
  case " $hidden " in
    *" $1 "*)
      if ! token="$(gcloud auth print-identity-token --impersonate-service-account="$account" \
        --audiences="$3" --include-email --quiet 2>/dev/null)"; then
        echo "$1: the pipeline's account could not get a token for Cloud Run" >&2
        return 1
      fi
      printf 'Authorization: Bearer %s\n' "$token" > "$RUN_DIR/authorization.$1"
      echo "$RUN_DIR/authorization.$1"
      return 0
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

settings_of() {
  if [ ! -e "$RUN_DIR/settings" ]; then
    echo "the infra step left no word of the services' settings in $RUN_DIR" >&2
    return 1
  fi
  tr ' ' '\n' < "$RUN_DIR/settings" | while read -r entry || [ -n "$entry" ]; do
    case "$entry" in
      "$1="*) echo "${entry#*=}" ;;
    esac
  done
}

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
    parser) echo "motorsports_data_notebook.cloud_etl.serve" ;;
    worker) echo "worker/InfernoCloud.Worker.dll" ;;
    # Temporary staging proof of the mail key restrictions.
    prove-mail) echo "signin/InfernoCloud.SignIn.dll,prove-mail" ;;
    *)
      echo "the image has no command for '$1'" >&2
      return 1
      ;;
  esac
}

serves() {
  signed_in=""
  if [ -n "$(database_of "$2")" ]; then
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

  # Give Cloud Logging time to receive the execution's final output.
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
