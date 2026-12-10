#!/usr/bin/env bash
# Tests support_reader.sh against stand-ins for gcloud, the Cloud SQL Auth Proxy and psql: what
# it asks of each, that it never prints the reader's address, and that the proxy it starts is
# stopped when it ends. Stand-ins prove what the script asks for, not that Cloud SQL then does it.
#
#   infra/bootstrap/support_reader_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly ADDRESS="owner@example.com"
# What the stand-in gcloud hands out as its database login token, from a file, so that no other
# process of the run has it in its environment.
readonly STAND_IN_LOGIN_TOKEN="ya29.stand-in-login-token"
failures=0

expect() {
  local what="$1"
  shift
  if "$@"; then
    echo "ok    $what"
  else
    echo "FAIL  $what"
    sed 's/^/        /' "$work/out"
    failures=$((failures + 1))
  fi
}

# The commands the script and the stand-ins need, and nothing else: so that a tool this machine
# has (psql, say) can be taken away by leaving its stand-in out.
mkdir -p "$work/system" "$work/bin"
for tool in bash cat grep mktemp python3 rm sed seq sleep; do
  ln -s "$(command -v "$tool")" "$work/system/$tool"
done

# gcloud: signed in as $ACCOUNT; the instance's users are those listed in $work/users, a name and
# a type to a line, tab between, as `--format='value(name,type)'` gives them (a built-in user has
# no type); a create or delete says the address back, as gcloud does, and fails if $FAILS names
# the subcommand; the login token command answers what $TOKEN_FILE holds, and with $NO_TOKEN
# "fails" it fails, or with "empty" answers nothing. It hands out no other token.
cat > "$work/bin/gcloud" <<'STUB'
#!/usr/bin/env bash
echo "gcloud $*" >> "$CALLS"
if [[ "$1 $2" == "sql generate-login-token" ]]; then
  case "${NO_TOKEN:-}" in
    fails)
      echo "ERROR: (gcloud.sql.generate-login-token) You do not currently have an active account selected." >&2
      exit 1
      ;;
    empty) ;;
    *) cat "$TOKEN_FILE" ;;
  esac
  exit 0
fi
case "$1 $2 $3" in
  "config get-value account") [[ -n "${ACCOUNT:-}" ]] && echo "$ACCOUNT" || echo "(unset)" ;;
  "sql users list") cat "$USERS" ;;
  "sql users create" | "sql users delete")
    if [[ "${FAILS:-}" == "$3" ]]; then
      echo "ERROR: (gcloud.sql.users.$3) could not $3 [$4]" >&2
      exit 1
    fi
    echo "Done: [$4]" >&2
    ;;
esac
STUB

# The proxy: writes its environment to $work/proxy-environment, listens on the port it is given
# until it is stopped, and says so in $work/proxy; with $PROXY_FAILS it says the address it was
# given, and ends at once.
cat > "$work/bin/cloud-sql-proxy" <<'STUB'
#!/usr/bin/env bash
echo "cloud-sql-proxy $*" >> "$CALLS"
export -p > "$PROXY_ENVIRONMENT"
if [[ -n "${PROXY_FAILS:-}" ]]; then
  echo "failed to connect as $PROXY_FAILS: not authorized"
  exit 1
fi
while [[ "$1" != --port ]]; do shift; done
echo "started" > "$PROXY_STATE"
python3 -c '
import socket, sys, time
listener = socket.socket()
listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
listener.bind(("127.0.0.1", int(sys.argv[1])))
listener.listen()
time.sleep(600)
' "$2" &
listener=$!
trap 'kill "$listener"; echo stopped > "$PROXY_STATE"; exit 0' TERM
wait
STUB

# psql: what it was asked, its environment in $work/psql-environment, and a line that names the
# user, as an error of the server's might; with $PSQL_SHOWS_PASSWORD it also prints its password,
# as a file that reads its environment could.
cat > "$work/bin/psql" <<'STUB'
#!/usr/bin/env bash
echo "psql $*" >> "$CALLS"
export -p > "$PSQL_ENVIRONMENT"
echo "connected as ${1##*user=}"
[[ -z "${PSQL_SHOWS_PASSWORD:-}" ]] || echo "password: ${PGPASSWORD:-none}"
STUB
chmod +x "$work/bin/"*
echo "$STAND_IN_LOGIN_TOKEN" > "$work/token"

# run ACTION ENVIRONMENT [ARGUMENT]: the script, with what it printed in $work/out.
run() {
  : > "$work/calls"
  : > "$work/proxy-environment"
  : > "$work/psql-environment"
  echo "missing" > "$work/proxy"
  CALLS="$work/calls" USERS="$work/users" TOKEN_FILE="$work/token" PROXY_STATE="$work/proxy" PATH="$work/bin:$work/system" \
    PROXY_ENVIRONMENT="$work/proxy-environment" PSQL_ENVIRONMENT="$work/psql-environment" \
    "$HERE/support_reader.sh" "$@" > "$work/out" 2>&1
}

called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
# holds FILE TEXT: the file holds the text.
holds() { grep --quiet --fixed-strings -- "$2" "$1"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
not() { ! "$@"; }

# users [NAME TYPE]...: the instance's users, our web server's login always among them, as a
# Cloud SQL user of a service account is named.
readonly SERVER="server@inferno-racing-staging.iam"
users() {
  printf '%s\tCLOUD_IAM_SERVICE_ACCOUNT\n' "$SERVER" > "$work/users"
  while [[ $# -gt 0 ]]; do
    printf '%s\t%s\n' "$1" "$2" >> "$work/users"
    shift 2
  done
}

users
export ACCOUNT="$ADDRESS"

expect "make: makes an IAM user of the signed-in account on main" run make staging
expect "make: as a Cloud SQL IAM user" \
  called "gcloud sql users create $ADDRESS --instance=main --project=inferno-racing-staging --type=cloud_iam_user"
expect "make: says it is made" said "inferno-racing-staging: the reader's login is made"
expect "make: never prints the address" not said "$ADDRESS"

users "$ADDRESS" CLOUD_IAM_USER
expect "make again: passes" run make production
expect "make again: looks on production's instance" called "gcloud sql users list --instance=main --project=inferno-racing-prod"
expect "make again: makes nothing" not called "sql users create"
expect "make again: says the login exists" said "the reader's login exists"

users "$ADDRESS" ""
expect "make: a built-in user of that name stops the run" not run make staging
expect "make: says so, with its type" said "a user of that name exists and is not a person's login (BUILT_IN): nothing is made"
expect "make: and makes nothing" not called "sql users create"
expect "make: without the address" not said "$ADDRESS"
users "$ADDRESS" CLOUD_IAM_SERVICE_ACCOUNT
expect "make: a service account's user of that name stops the run" not run make staging
expect "make: says so" said "is not a person's login (CLOUD_IAM_SERVICE_ACCOUNT): nothing is made"
users

expect "make ADDRESS: makes the address given" run make staging other@example.com
expect "make ADDRESS: of that address" called "gcloud sql users create other@example.com "
expect "make ADDRESS: never prints it" not said "other@example.com"

expect "make: a service account is refused" not run make staging robot@project.iam.gserviceaccount.com
expect "make: a service account is not made" not called "sql users create"
expect "make: a login of ours, by its Cloud SQL name, is refused" not run make staging "$SERVER"
expect "make: and is not made" not called "sql users create"
expect "make: before anything is asked of the instance" not called "sql users list"
ACCOUNT="" expect "make: with nobody signed in and no address, refused" not run make staging
expect "make: and nothing made" not called "sql users create"

FAILS=create expect "make: a refusal of gcloud's fails the run" not run make staging
expect "make: what gcloud said is shown" said "could not create [the reader's address]"
expect "make: without the address" not said "$ADDRESS"

users "$ADDRESS" CLOUD_IAM_USER
expect "remove: removes the user" run remove staging
expect "remove: by deleting the IAM user on main" \
  called "gcloud sql users delete $ADDRESS --instance=main --project=inferno-racing-staging --quiet"
expect "remove: says it is removed, without the address" said "the reader's login is removed"
expect "remove: never prints the address" not said "$ADDRESS"
FAILS=delete expect "remove: a refusal of gcloud's fails the run" not run remove staging
expect "remove: without the address" not said "$ADDRESS"
users
expect "remove: with no such user, deletes nothing" run remove staging
expect "remove: and calls no delete" not called "sql users delete"

expect "remove: our web server's login, by its Cloud SQL name, is refused" not run remove staging "$SERVER"
expect "remove: and is not deleted" not called "sql users delete"
expect "remove: says it is not a person's" said "not a person's Google address"
expect "remove: a service account's address is refused" not run remove staging robot@project.iam.gserviceaccount.com
expect "remove: and no service account is deleted" not called "sql users delete"
users "$ADDRESS" CLOUD_IAM_SERVICE_ACCOUNT
expect "remove: a user of that name that is not a person's login is refused" not run remove staging
expect "remove: says so, with its type" said "the user of that name is not a person's login (CLOUD_IAM_SERVICE_ACCOUNT): nothing is removed"
expect "remove: and that user is not deleted" not called "sql users delete"
expect "remove: without the address" not said "$ADDRESS"
users "$ADDRESS" ""
expect "remove: a built-in user of that name is refused" not run remove staging
expect "remove: says it is built in" said "(BUILT_IN): nothing is removed"
expect "remove: and the built-in user is not deleted" not called "sql users delete"
users

echo "select 1;" > "$work/check.sql"
expect "sql FILE: runs" run sql staging "$work/check.sql"
expect "sql FILE: starts the proxy on gcloud's own login on main" \
  called "cloud-sql-proxy --gcloud-auth --address 127.0.0.1 --port 254"
expect "sql FILE: without the proxy's own sign-in to the database" not called "--auto-iam-authn"
expect "sql FILE: for staging's instance" called "inferno-racing-staging:asia-northeast1:main"
expect "sql FILE: psql signs in to inferno as the account, through the proxy" \
  grep --quiet --extended-regexp -- "^psql host=127\.0\.0\.1 port=254[0-9]{2} dbname=inferno user=$ADDRESS sslmode=disable --no-psqlrc --file=$work/check.sql$" "$work/calls"
expect "sql FILE: what psql printed is shown without the address" said "connected as the reader's address"
expect "sql FILE: never prints the address" not said "$ADDRESS"
expect "sql FILE: the proxy is stopped" grep --quiet --line-regexp stopped "$work/proxy"
expect "sql FILE: asks gcloud for a database login token" called "gcloud sql generate-login-token"
expect "sql FILE: and for no other token" not called "gcloud auth"
expect "sql FILE: the proxy ran, so its environment was seen" holds "$work/proxy-environment" "PATH"
expect "sql FILE: the proxy's environment has no token" not holds "$work/proxy-environment" "$STAND_IN_LOGIN_TOKEN"
expect "sql FILE: nor a variable of the proxy's" not holds "$work/proxy-environment" "CSQL_PROXY_"
expect "sql FILE: nor a password" not holds "$work/proxy-environment" "PGPASSWORD"
expect "sql FILE: psql has the token as its password, in its environment" \
  holds "$work/psql-environment" "PGPASSWORD=\"$STAND_IN_LOGIN_TOKEN\""
expect "sql FILE: and a connection timeout of 20 s" holds "$work/psql-environment" "PGCONNECT_TIMEOUT=\"20\""
expect "sql FILE: the token is on no command line" not holds "$work/calls" "$STAND_IN_LOGIN_TOKEN"
expect "sql FILE: never prints the token" not said "$STAND_IN_LOGIN_TOKEN"
PSQL_SHOWS_PASSWORD=yes expect "sql FILE: a file that prints the password, runs" run sql staging "$work/check.sql"
expect "sql FILE: what it printed is shown without the token" said "password: a token"
expect "sql FILE: and never with it" not said "$STAND_IN_LOGIN_TOKEN"
# A caller's shell that exports variables of the script's names, or a password of its own, carries
# nothing to the proxy, and psql's password is the token.
PGPASSWORD="the caller's password" LOGIN_TOKEN="the caller's token" \
  expect "sql FILE: with PGPASSWORD and LOGIN_TOKEN exported by the caller, runs" run sql staging "$work/check.sql"
expect "sql FILE: the proxy ran, so its environment was seen (exported)" holds "$work/proxy-environment" "PATH"
expect "sql FILE: and the proxy's environment has no password" not holds "$work/proxy-environment" "PGPASSWORD"
expect "sql FILE: nor the token's variable" not holds "$work/proxy-environment" "LOGIN_TOKEN"
expect "sql FILE: nor the token" not holds "$work/proxy-environment" "$STAND_IN_LOGIN_TOKEN"
expect "sql FILE: psql's password is the token, not the caller's" \
  holds "$work/psql-environment" "PGPASSWORD=\"$STAND_IN_LOGIN_TOKEN\""
expect "sql FILE: and psql has no token's variable" not holds "$work/psql-environment" "LOGIN_TOKEN"

expect "sql: a session" run sql staging
expect "sql: psql with no file" grep --quiet --extended-regexp -- "^psql host=127\.0\.0\.1 port=254[0-9]{2} dbname=inferno user=$ADDRESS sslmode=disable$" "$work/calls"
expect "sql: psql has the token as its password" holds "$work/psql-environment" "PGPASSWORD=\"$STAND_IN_LOGIN_TOKEN\""
expect "sql: and a connection timeout of 20 s" holds "$work/psql-environment" "PGCONNECT_TIMEOUT=\"20\""
expect "sql: the token is on no command line" not holds "$work/calls" "$STAND_IN_LOGIN_TOKEN"
expect "sql: the proxy is stopped" grep --quiet --line-regexp stopped "$work/proxy"

PROXY_FAILS="$ADDRESS" expect "sql: a proxy that stops fails the run" not run sql staging
expect "sql: says the proxy stopped" said "the Cloud SQL Auth Proxy stopped"
expect "sql: and what it said, without the address" said "failed to connect as the reader's address: not authorized"
expect "sql: a failure never prints the token" not said "$STAND_IN_LOGIN_TOKEN"
expect "sql: psql is not run" not called "psql "

for missing in fails empty; do
  NO_TOKEN="$missing" expect "sql: with no token (gcloud ${missing}), fails" not run sql staging
  expect "sql: says gcloud gave no token (${missing})" said "gcloud gave no token: sign in with gcloud auth login"
  expect "sql: and starts no proxy (${missing})" not called "cloud-sql-proxy"
  expect "sql: nor psql (${missing})" not called "psql "
done

mv "$work/bin/psql" "$work/psql"
expect "sql: without psql, fails" not run sql staging
expect "sql: says psql is not installed" said "psql is not installed"
expect "sql: and starts no proxy" not called "cloud-sql-proxy"
mv "$work/psql" "$work/bin/psql"
mv "$work/bin/cloud-sql-proxy" "$work/proxy-stand-in"
expect "sql: without the proxy, fails" not run sql staging
expect "sql: says the proxy is not installed" said "cloud-sql-proxy is not installed"
mv "$work/proxy-stand-in" "$work/bin/cloud-sql-proxy"

expect "sql: a file that is not there is refused" not run sql staging "$work/nothing.sql"
expect "sql: before a proxy is started" not called "cloud-sql-proxy"
expect "an environment that is not one is refused" not run make elsewhere
expect "an action that is not one is refused" not run grant staging

if [[ "$failures" -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
