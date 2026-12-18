#!/usr/bin/env bash
# A throwaway PostgreSQL for the tests that need a real one (the roles script, the migration
# runner): `just cloud-test` starts it, runs the tests and stops it. CI uses a container instead
# (build-cloud.yml); either way the tests find it by INFERNO_TEST_POSTGRES.
#
#   postgres.sh start    start it on 127.0.0.1:54518 and print the connection string
#   postgres.sh stop     stop it and delete its data
#
# It needs PostgreSQL 18's own programs (initdb, pg_ctl), from the PATH or where Debian and Ubuntu
# put them. It listens on the loopback address only and trusts every connection: it holds nothing.
set -euo pipefail

port=54518
data="$(cd "$(dirname "$0")" && pwd)/.postgres"

bin=""
for candidate in "$(dirname "$(command -v initdb 2>/dev/null || true)")" /usr/lib/postgresql/18/bin; do
  # The version read whole, not through a pipe into grep -q, whose early exit pipefail could take
  # for a failure (SC2337).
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
    if [ ! -d "$data" ]; then
      "$bin/initdb" -D "$data" -U postgres --auth=trust -E UTF8 --locale=C > /dev/null
    fi
    if ! "$bin/pg_ctl" -D "$data" status > /dev/null; then
      "$bin/pg_ctl" -D "$data" -l "$data/server.log" -w \
        -o "-p $port -c listen_addresses=127.0.0.1 -c unix_socket_directories='' -c max_connections=25" \
        start > /dev/null
    fi
    echo "Host=127.0.0.1;Port=$port;Username=postgres;Database=postgres"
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
