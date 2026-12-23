#!/usr/bin/env bash
# A throwaway PostgreSQL for the tests that need a real one (the roles script, the migration
# runner): `just cloud-test` starts one for each shard (run-suite.sh) and stops it. CI uses containers
# instead (build-cloud.yml); either way the tests find it by INFERNO_TEST_POSTGRES.
#
#   postgres.sh start    start it on 127.0.0.1 and print the connection string
#   postgres.sh stop     stop it and delete its data
#
# Set INFERNO_TEST_POSTGRES_PORT to use a different port from the default, 24518, or
# INFERNO_TEST_POSTGRES_DATA to an absolute path to keep its data there and listen on a socket in it alone.
# The default is below 32768, where Linux's range for outgoing connections starts, so that none takes it.
# It needs PostgreSQL 18's own programs (initdb, pg_ctl), from the PATH or where Debian and Ubuntu
# put them. It listens on the loopback address only and trusts every connection: it holds nothing.
set -euo pipefail

data="${INFERNO_TEST_POSTGRES_DATA:-$(cd "$(dirname "$0")" && pwd)/.postgres}"
host=127.0.0.1 address=127.0.0.1 socket=""
if [ -n "${INFERNO_TEST_POSTGRES_DATA:-}" ]; then host=$data address="" socket=$data; fi

bin=""
for candidate in "$(dirname "$(command -v initdb 2>/dev/null || true)")" /usr/lib/postgresql/18/bin; do
  if [ -x "$candidate/initdb" ] && [[ "$("$candidate/initdb" --version)" == *" 18."* ]]; then
    bin=$candidate
    break
  fi
done
if [ -z "$bin" ]; then
  echo "postgres.sh: PostgreSQL 18's initdb is not on the PATH nor in /usr/lib/postgresql/18/bin" >&2
  exit 1
fi

case "${1:-}" in
  start)
    port=${INFERNO_TEST_POSTGRES_PORT:-24518}
    if [[ ! $port =~ ^[1-9][0-9]{0,4}$ ]] || (( port > 65535 )); then
      echo "postgres.sh: INFERNO_TEST_POSTGRES_PORT must be a decimal port from 1 to 65535" >&2
      exit 2
    fi
    if [ ! -d "$data" ]; then
      "$bin/initdb" -D "$data" -U postgres --auth=trust -E UTF8 --locale=C > /dev/null
    fi
    if "$bin/pg_ctl" -D "$data" status > /dev/null; then
      running_port="$(sed -n '4p' "$data/postmaster.pid")"
      if [ "$running_port" != "$port" ]; then
        echo "postgres.sh: this checkout's PostgreSQL is already running on port $running_port. Use that port or stop it before starting it on port $port." >&2
        exit 1
      fi
    else
      "$bin/pg_ctl" -D "$data" -l "$data/server.log" -w \
        -o "-p $port -c listen_addresses='$address' -c unix_socket_directories='$socket' -c max_connections=25 -c fsync=off" \
        start > /dev/null || { cat "$data/server.log" >&2; exit 1; }
    fi
    echo "Host=$host;Port=$port;Username=postgres;Database=postgres"
    ;;
  stop)
    if [ -d "$data" ]; then
      "$bin/pg_ctl" -D "$data" -m fast -w stop > /dev/null || true
      rm -rf "$data"
    fi
    ;;
  *)
    echo "usage: postgres.sh start|stop" >&2
    exit 2
    ;;
esac
