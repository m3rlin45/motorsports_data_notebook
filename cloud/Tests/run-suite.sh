#!/usr/bin/env bash
# The cloud tests at a desk (`just cloud-test`, which builds them first): CI's shards (run-shard.sh)
# side by side, each on a throwaway PostgreSQL of its own (postgres.sh) on a free port.
#
#   run-suite.sh            every shard
#   run-suite.sh FILTER     the tests a `dotnet test --filter` expression names, on one server
#
# As many shards run at once as the processors and the free memory allow, a container's limits
# included. Set INFERNO_TEST_JOBS to a number to say how many instead.
set -euo pipefail
cd "$(dirname "$0")/.."

shopt -s nullglob
assemblies=(Tests/bin/Debug/*/InfernoCloud.Tests.dll)
if (( ${#assemblies[@]} != 1 )); then
  echo "run-suite.sh: expected one compiled InfernoCloud.Tests.dll, found ${#assemblies[@]}: run just cloud-build" >&2
  exit 1
fi

# The first number in the first of the files that there is; nothing where a limit is "max" or no file is.
limit() {
  local file
  for file in "$@"; do
    if [ -r "$file" ]; then
      sed -n '1s/^\([0-9][0-9]*\).*/\1/p' "$file"
      return
    fi
  done
}

# One shard at once for each processor and for each half GB of memory.
jobs_here() {
  local jobs quota period memory used free
  jobs=$(nproc)
  # A container's limits: cgroup v2's files, then v1's (where a quota of -1 is none).
  quota=$(limit /sys/fs/cgroup/cpu.max /sys/fs/cgroup/cpu/cpu.cfs_quota_us)
  period=$(limit /sys/fs/cgroup/cpu/cpu.cfs_period_us)
  if [ -n "$quota" ] && (( quota / ${period:-100000} < jobs )); then jobs=$(( quota / ${period:-100000} )); fi
  free=$(( $(sed -n 's/^MemAvailable: *\([0-9]*\) kB$/\1/p' /proc/meminfo) / 1024 ))
  memory=$(limit /sys/fs/cgroup/memory.max /sys/fs/cgroup/memory/memory.limit_in_bytes)
  used=$(cat /sys/fs/cgroup/memory.stat /sys/fs/cgroup/memory/memory.stat 2> /dev/null | sed -n 's/^\(anon\|total_rss\) //p' || true)
  if [ -n "$memory" ] && (( (memory - ${used:-0}) / 1048576 < free )); then free=$(( (memory - ${used:-0}) / 1048576 )); fi
  if (( free / 512 < jobs )); then jobs=$(( free / 512 )); fi
  echo $(( jobs > 0 ? jobs : 1 ))
}

filter=${1:-}
count=$(bash Tests/run-shard.sh --count)
jobs=${INFERNO_TEST_JOBS:-$(jobs_here)}
if [[ ! $jobs =~ ^[1-9][0-9]*$ ]]; then
  echo "run-suite.sh: INFERNO_TEST_JOBS must be a number of shards, 1 or more" >&2
  exit 2
fi
if (( jobs > count )); then jobs=$count; fi

run="$(mktemp -d "${TMPDIR:-/tmp}/cloud-test.XXXXXX")"
finish() {
  trap '' INT TERM HUP
  exec 2> /dev/null # What is stopped halfway complains: the shell of its jobs, pg_ctl of its server.
  local job data
  for job in $(jobs -rp); do kill -KILL -- "-$job" || true; done
  wait || true
  for data in "$run"/postgres*/; do INFERNO_TEST_POSTGRES_DATA=${data%/} Tests/postgres.sh stop; done
  # A part's output is on the screen already.
  if [ -n "$filter" ]; then rm -rf "$run"; fi
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM HUP

# Runs a command with INFERNO_TEST_POSTGRES naming a server of its own, called by the name given.
on_a_server() {
  local name=$1 status=0
  shift
  export INFERNO_TEST_POSTGRES_DATA="$run/postgres-$name"
  INFERNO_TEST_POSTGRES="$(INFERNO_TEST_POSTGRES_PORT=free Tests/postgres.sh start)" || return
  export INFERNO_TEST_POSTGRES
  "$@" || status=$?
  cp "$INFERNO_TEST_POSTGRES_DATA/server.log" "$run/postgres-$name.log" || true
  Tests/postgres.sh stop
  return "$status"
}

# A group of processes for each job, so that finish can end a shard with all that it started.
set -m
no_tests_fail=(-- RunConfiguration.TreatNoTestsAsError=true)

if [ -n "$filter" ]; then
  on_a_server filter dotnet test "${assemblies[0]}" --filter "$filter" --logger 'console;verbosity=normal' "${no_tests_fail[@]}" &
  wait "$!"
  exit
fi

echo "Running $count shards, $jobs at once. Logs: $run"

for (( shard = 1; shard <= count; shard++ )); do
  while (( $(jobs -rp | wc -l) >= jobs )); do wait -n || true; done
  {
    status=0
    on_a_server "$shard" bash Tests/run-shard.sh "$shard" --assembly "${assemblies[0]}" \
      --logger 'console;verbosity=normal' "${no_tests_fail[@]}" || status=$?
    echo "$status" > "$run/shard-$shard.status"
  } > "$run/shard-$shard.log" 2>&1 &
done
wait

failed=0
for (( shard = 1; shard <= count; shard++ )); do
  log="$run/shard-$shard.log"
  status="$(cat "$run/shard-$shard.status" 2> /dev/null || echo unknown)"
  if [ "$status" = 0 ] && grep -q '^Total tests: [1-9]' "$log"; then continue; fi
  failed=$(( failed + 1 ))
  echo
  echo "Shard $shard failed (exit $status): $log"
  # Each failed test with its message; or the log's end, where no test failed but the shard did.
  if grep -q '^  Failed ' "$log"; then
    sed -n '/^  Failed /,/^  Stack Trace:/{/^  Stack Trace:/!p}' "$log"
  else
    tail -n 20 "$log"
  fi
done

echo
awk -v shards="$count" -v failed="$failed" -v seconds="$SECONDS" '
  /^Total tests: [0-9]+$/ { total += $3 }
  /^ +(Passed|Failed|Skipped): [0-9]+$/ { sum[$1] += $2 }
  END {
    printf "%d tests: %d passed, %d failed, %d skipped. %d of %d shards passed, in %d seconds.\n",
      total, sum["Passed:"], sum["Failed:"], sum["Skipped:"], shards - failed, shards, seconds
  }' "$run"/shard-*.log
echo "Logs: $run"
(( failed == 0 ))
