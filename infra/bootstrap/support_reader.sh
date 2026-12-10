#!/usr/bin/env bash
# Makes or removes the support reader's login on an environment's main database, or opens a
# session as it (#434 B9). Run from the operator's machine under the owner's Google login:
#
#   infra/bootstrap/support_reader.sh make   staging|production [ADDRESS]
#   infra/bootstrap/support_reader.sh remove staging|production [ADDRESS]
#   infra/bootstrap/support_reader.sh sql    staging|production [FILE]
#
# The reader's login is a Cloud SQL database user of type IAM user on the instance "main", named
# by a person's Google address: by default the account gcloud is signed in as. The address is
# never written in the repository, and this script never prints it.
#
# The login is made with nothing of its own: it connects by Cloud SQL's role for people, which the
# guard lets connect, and reaches nothing until the next deploy's guard gives it the support role,
# while it is the one person's login on the instance. Made between deploys, that deploy's guard
# reports the change as made by hand and stops once, and the run after passes. Holding no right of
# its own, it can be removed at any time.
#
# "sql" signs in as the account gcloud is signed in as, through the Cloud SQL Auth Proxy on a free
# local port, and runs psql: a session, or the FILE given. The proxy is stopped when psql ends.
# It signs in with gcloud's own login and needs no Application Default Credentials: the proxy
# reaches the instance on that login (--gcloud-auth), and the database takes gcloud's database
# login token as psql's password, which psql alone is given, in its environment (never on a
# command line, which other users of the machine can read), and which is never printed. The token
# lasts an hour, which is an entry's length: a longer session means running "sql" again. The
# proxy's own sign-in to the database (--auto-iam-authn, given gcloud's tokens) was tried and
# every connection timed out (cloud-sql-proxy 2.18.2, 2026-12-10). In a session, `set role
# support_role` and then `select guard.support_enter(TEAM, 'REASON')`; the team's rows are
# readable from the next transaction, for an hour.

set -euo pipefail

readonly REGION="asia-northeast1"
readonly INSTANCE="main"
readonly DATABASE="inferno"

usage() {
  sed -n '2,7p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -ge 2 && $# -le 3 ]] || usage
readonly ACTION="$1" ENVIRONMENT="$2" ARGUMENT="${3:-}"

case "$ENVIRONMENT" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production) readonly PROJECT_ID="inferno-racing-prod" ;;
  *) usage ;;
esac

# A text with the address and the token taken out, so that what a tool said can be shown. The
# token's variable and psql's password are unset first: one of the same name exported by the
# caller's shell would keep that mark, and pass a password on to the proxy.
unset LOGIN_TOKEN PGPASSWORD
ADDRESS=""
LOGIN_TOKEN=""
masked() {
  local text="$1"
  if [[ -n "$ADDRESS" ]]; then
    text="${text//"$ADDRESS"/the reader\'s address}"
  fi
  if [[ -n "$LOGIN_TOKEN" ]]; then
    text="${text//"$LOGIN_TOKEN"/a token}"
  fi
  printf '%s\n' "$text"
}

# The address of the account gcloud is signed in as, or the one given; a person's, not a service
# account's. Our own logins are Cloud SQL users named by their service account's address less
# ".gserviceaccount.com", so a name ending in ".iam" is one of them and never the reader's.
address() {
  local given="$1" address
  if [[ -n "$given" ]]; then
    address="$given"
  else
    address="$(gcloud config get-value account 2> /dev/null || true)"
  fi
  if [[ -z "$address" || "$address" == "(unset)" ]]; then
    echo "no address: gcloud is signed in as nobody, and none was given" >&2
    exit 1
  fi
  if [[ "$address" != *@* || "$address" == *.gserviceaccount.com || "$address" == *.iam ]]; then
    echo "not a person's Google address: the reader's login is a person's" >&2
    exit 1
  fi
  printf '%s\n' "$address"
}

# Runs gcloud; what it says is shown only if it fails, and then without the address.
quietly() {
  local said
  if ! said="$(gcloud "$@" 2>&1)"; then
    masked "$said" >&2
    return 1
  fi
}

# The type of the instance's user of the address (CLOUD_IAM_USER for a person's login; a user
# with no type is a built-in one), or nothing when there is none.
kind() {
  local users name type
  if ! users="$(gcloud sql users list --instance="$INSTANCE" --project="$PROJECT_ID" --format='value(name,type)' 2>&1)"; then
    masked "$users" >&2
    exit 1
  fi
  while IFS=$'\t' read -r name type; do
    if [[ "$name" == "$ADDRESS" ]]; then
      printf '%s\n' "${type:-BUILT_IN}"
      return
    fi
  done <<< "$users"
}

case "$ACTION" in
  make)
    ADDRESS="$(address "$ARGUMENT")"
    found="$(kind)"
    case "$found" in
      "") ;;
      CLOUD_IAM_USER)
        echo "${PROJECT_ID}: the reader's login exists"
        exit 0
        ;;
      *)
        echo "${PROJECT_ID}: a user of that name exists and is not a person's login (${found}): nothing is made" >&2
        exit 1
        ;;
    esac
    quietly sql users create "$ADDRESS" --instance="$INSTANCE" --project="$PROJECT_ID" --type=cloud_iam_user
    echo "${PROJECT_ID}: the reader's login is made; the next deploy's guard gives it the support role"
    ;;

  remove)
    ADDRESS="$(address "$ARGUMENT")"
    found="$(kind)"
    case "$found" in
      "")
        echo "${PROJECT_ID}: there is no reader's login of that address"
        exit 0
        ;;
      CLOUD_IAM_USER) ;;
      *)
        echo "${PROJECT_ID}: the user of that name is not a person's login (${found}): nothing is removed" >&2
        exit 1
        ;;
    esac
    quietly sql users delete "$ADDRESS" --instance="$INSTANCE" --project="$PROJECT_ID" --quiet
    echo "${PROJECT_ID}: the reader's login is removed"
    ;;

  sql)
    for tool in cloud-sql-proxy psql; do
      if ! command -v "$tool" > /dev/null; then
        echo "${tool} is not installed: sql needs the Cloud SQL Auth Proxy (cloud-sql-proxy) and psql" >&2
        exit 1
      fi
    done
    if [[ -n "$ARGUMENT" && ! -r "$ARGUMENT" ]]; then
      echo "no such file: ${ARGUMENT}" >&2
      exit 1
    fi
    ADDRESS="$(address "")"

    # gcloud's own login as a database login token, good for an hour: psql's password.
    LOGIN_TOKEN="$(gcloud sql generate-login-token 2> /dev/null)" || LOGIN_TOKEN=""
    if [[ -z "$LOGIN_TOKEN" ]]; then
      echo "gcloud gave no token: sign in with gcloud auth login" >&2
      exit 1
    fi

    # A local port nothing listens on, below every system's range for outgoing connections (a
    # port there may be held by one, which a listener cannot then take).
    port=""
    for candidate in $(seq 25432 25499); do
      if ! (exec 3<> "/dev/tcp/127.0.0.1/${candidate}") 2> /dev/null; then
        port="$candidate"
        break
      fi
    done
    [[ -n "$port" ]] || { echo "no free local port between 25432 and 25499" >&2; exit 1; }

    log="$(mktemp)"
    # The proxy on gcloud's own login; the database's sign-in is psql's, below.
    cloud-sql-proxy --gcloud-auth --address 127.0.0.1 --port "$port" "${PROJECT_ID}:${REGION}:${INSTANCE}" > "$log" 2>&1 &
    proxy=$!
    trap 'kill "$proxy" 2> /dev/null || true; wait "$proxy" 2> /dev/null || true; rm -f "$log"' EXIT

    # Ready when the port takes a connection; given up if the proxy ends or 30 s pass.
    for _ in $(seq 1 60); do
      if (exec 3<> "/dev/tcp/127.0.0.1/${port}") 2> /dev/null; then
        break
      fi
      if ! kill -0 "$proxy" 2> /dev/null; then
        echo "the Cloud SQL Auth Proxy stopped:" >&2
        masked "$(cat "$log")" >&2
        exit 1
      fi
      sleep 0.5
    done
    if ! (exec 3<> "/dev/tcp/127.0.0.1/${port}") 2> /dev/null; then
      echo "the Cloud SQL Auth Proxy did not start in 30 s:" >&2
      masked "$(cat "$log")" >&2
      exit 1
    fi

    # The token is psql's password, in psql's environment alone (a variable set for one command is
    # not exported); a connection the server does not answer ends after 20 s, with a message.
    connection="host=127.0.0.1 port=${port} dbname=${DATABASE} user=${ADDRESS} sslmode=disable"
    if [[ -z "$ARGUMENT" ]]; then
      PGPASSWORD="$LOGIN_TOKEN" PGCONNECT_TIMEOUT=20 psql "$connection"
    else
      # What a file prints is meant to be kept, so it is shown without the address or the token.
      status=0
      said="$(PGPASSWORD="$LOGIN_TOKEN" PGCONNECT_TIMEOUT=20 psql "$connection" --no-psqlrc --file="$ARGUMENT" 2>&1)" || status=$?
      masked "$said"
      exit "$status"
    fi
    ;;

  *) usage ;;
esac
