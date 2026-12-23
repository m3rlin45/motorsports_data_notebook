#!/usr/bin/env bash
# Every cloud test (`just cloud-test`, which builds them first): CI's shards (run-shard.sh) side by side,
# each on a throwaway PostgreSQL of its own (postgres.sh). INFERNO_TEST_JOBS says how many run at once.
set -euo pipefail
cd "$(dirname "$0")/.."

# One shard, as xargs calls this script for each below.
if [ -n "${1:-}" ]; then
  exec > "$run/$1.log" 2>&1
  export INFERNO_TEST_POSTGRES_DATA="$run/$1"
  trap 'Tests/postgres.sh stop' EXIT
  INFERNO_TEST_POSTGRES="$(Tests/postgres.sh start)"
  export INFERNO_TEST_POSTGRES
  bash Tests/run-shard.sh "$1" --assembly Tests/bin/Debug/*/InfernoCloud.Tests.dll \
    --logger 'console;verbosity=normal' -- RunConfiguration.TreatNoTestsAsError=true
  exit
fi

# Under /tmp, because a socket's path has room for about a hundred characters.
run="$(mktemp -d /tmp/cloud-test.XXXXXX)"
export run
status=0
seq "$(bash Tests/run-shard.sh --count)" |
  xargs -P "${INFERNO_TEST_JOBS:-$(nproc)}" -I{} Tests/run-suite.sh {} || status=$?

# Of each failed shard, the failed tests with their messages, or the log's end where no test failed.
for log in "$run"/*.log; do
  if grep -q '^Test Run Successful' "$log"; then continue; fi
  echo "$log:"
  if grep -q '^  Failed ' "$log"; then
    sed -n '/^  Failed /,/^  Stack Trace:/{/^  Stack Trace:/!p}' "$log"
  else
    tail -n 20 "$log"
  fi
done
awk -v run="$run" '
  /^Total tests: [0-9]+$/ { total += $3 }
  /^ +(Passed|Failed): [0-9]+$/ { sum[$1] += $2 }
  END { printf "%d tests, %d passed, %d failed. Logs: %s\n", total, sum["Passed:"], sum["Failed:"], run }
' "$run"/*.log
exit "$status"
