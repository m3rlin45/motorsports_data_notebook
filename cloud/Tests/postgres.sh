#!/usr/bin/env bash
# A throwaway PostgreSQL for the tests that need a real one (the roles script, the migration
# runner): `just cloud-test` starts one for each of its shards (run-suite.sh) and stops it. CI uses
# containers instead (build-cloud.yml); either way the tests find it by INFERNO_TEST_POSTGRES.
#
#   postgres.sh start    start it on 127.0.0.1 and print the connection string
#   postgres.sh stop     stop it and delete its data
#
# Set INFERNO_TEST_POSTGRES_PORT to use a different port from the default, 54518, or to `free` to take
# one that nothing listens on. Set INFERNO_TEST_POSTGRES_DATA to keep its data in another directory than
# this checkout's cloud/Tests/.postgres, which is how more than one of them run beside each other.
# It needs PostgreSQL 18's own programs (initdb, pg_ctl), from the PATH or where Debian and Ubuntu
# put them. It listens on the loopback address only and trusts every connection: it holds nothing.
set -euo pipefail

data="${INFERNO_TEST_POSTGRES_DATA:-$(cd "$(dirname "$0")" && pwd)/.postgres}"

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

start_on() {
  "$bin/pg_ctl" -D "$data" -l "$data/server.log" -w \
    -o "-p $1 -c listen_addresses=127.0.0.1 -c unix_socket_directories='' -c max_connections=25 -c fsync=off" \
    start > /dev/null
}

case "${1:-}" in
  start)
    port=${INFERNO_TEST_POSTGRES_PORT:-54518}
    if [[ $port != free ]] && { [[ ! $port =~ ^[1-9][0-9]{0,4}$ ]] || (( port > 65535 )); }; then
      echo "postgres.sh: INFERNO_TEST_POSTGRES_PORT must be a decimal port from 1 to 65535, or free" >&2
      exit 2
    fi
    if [ ! -d "$data" ]; then
      "$bin/initdb" -D "$data" -U postgres --auth=trust -E UTF8 --locale=C > /dev/null
    fi
    if "$bin/pg_ctl" -D "$data" status > /dev/null; then
      running_port="$(sed -n '4p' "$data/postmaster.pid")"
      if [ "$port" = free ]; then
        port=$running_port
      elif [ "$running_port" != "$port" ]; then
        echo "postgres.sh: this checkout's PostgreSQL is already running on port $running_port. Use that port or stop it before starting it on port $port." >&2
        exit 1
      fi
    elif [ "$port" != free ]; then
      start_on "$port"
    else
      # PostgreSQL itself finds out whether a port is free, by taking it: a look beforehand could be
      # out of date by the time it starts. The range is under the ports Linux gives to connections.
      for (( attempt = 1; ; attempt++ )); do
        port=$(( 25000 + RANDOM % 7000 ))
        rm -f "$data/server.log"
        if start_on "$port" 2> /dev/null; then break; fi
        if (( attempt == 20 )) || ! grep -q "Address already in use" "$data/server.log"; then
          echo "postgres.sh: PostgreSQL did not start:" >&2
          cat "$data/server.log" >&2
          exit 1
        fi
      done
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
