#!/usr/bin/env bash
# Tests master_enrol.sh against a stand-in for gcloud: what it asks of the job, that the job is
# given the token's SHA-256 alone and the link printed holds the token that hashes to it, that the
# link is printed only once the job says the enrolment is made, that each environment uses its
# own project and origin, and that invalid arguments are refused before anything is asked.
# Stand-ins prove what the script asks for, not that Cloud Run then does it.
#
#   infra/bootstrap/master_enrol_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
ROOT="$(cd "$HERE/../.." && pwd)"
readonly ROOT
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly SEPARATOR=$'\x1f'
readonly MADE="master-enrol: enrolment made for the operator Ada Operator: open the link within 15 minutes"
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

mkdir -p "$work/system" "$work/bin"
for tool in awk base64 bash cat cut grep head mktemp rm sed sha256sum tr; do
  ln -s "$(command -v "$tool")" "$work/system/$tool"
done

cat > "$work/bin/gcloud" <<'STUB'
#!/usr/bin/env bash
printf 'gcloud %s\n' "$*" >> "$CALLS"
case "$1 $2 $3" in
  "run jobs execute")
    if [[ -n "${EXECUTE_FAILS:-}" ]]; then
      echo "ERROR: (gcloud.run.jobs.execute) PERMISSION_DENIED: cannot run" >&2
      exit 1
    fi
    echo "Creating execution..." >&2
    echo "master-enrol-x7k2p"
    ;;
  "run jobs executions")
    case "${OUTCOME:-succeeded}" in
      succeeded) printf '1\t\t\n' ;;
      failed) printf '\t1\t\n' ;;
      running) printf '\t\t\n' ;;
    esac
    ;;
esac
if [[ "$1 $2" == "logging read" ]]; then
  cat "$LOG"
fi
STUB
cat > "$work/bin/date" <<'STUB'
#!/usr/bin/env bash
now="$(cat "$CLOCK" 2>/dev/null || echo 0)"
echo $((now + 60)) > "$CLOCK"
echo "$now"
STUB
printf '#!/usr/bin/env bash\n' > "$work/bin/sleep"
chmod +x "$work/bin/"*

run() {
  : > "$work/calls"
  rm -f "$work/clock"
  CALLS="$work/calls" LOG="$work/log" CLOCK="$work/clock" PATH="$work/bin:$work/system" \
    "$HERE/master_enrol.sh" "$@" > "$work/out" 2>&1
}

called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
not() { ! "$@"; }

origin_pattern='https://master-[0-9]*\.asia-northeast1\.run\.app'
staging_origin="$(sed -n '/static Deployment Staging /,/^        );/p' "$ROOT/cloud/Service/Deployment.cs" | grep --only-matching "$origin_pattern")"
production_origin="$(sed -n '/static Deployment Production /,/^        );/p' "$ROOT/cloud/Service/Deployment.cs" | grep --only-matching "$origin_pattern")"
readonly staging_origin production_origin

link() { grep --extended-regexp "^https://.*/#enrol=" "$work/out" || true; }
token() { link | sed 's/.*#enrol=//'; }
hash_of() { printf '%s=' "$1" | tr -- '-_' '+/' | base64 --decode | sha256sum | cut -d ' ' -f 1; }

printf '%s\n' "$MADE" > "$work/log"
expect "staging: runs" run staging "Ada Operator"
expect "staging: executes the job master-enrol on staging's project, not waiting on it" \
  called "gcloud run jobs execute master-enrol --project=inferno-racing-staging --region=asia-northeast1 --async --format=value(metadata.name) --args="
expect "staging: prints the job's line" said "$MADE"
expect "staging: prints one link, to the master tool's own address" test "$(link | wc -l)" -eq 1
expect "staging: the link is the master tool's, as cloud/Service/Deployment.cs has it" grep --quiet --fixed-strings "$staging_origin/#enrol=" "$work/out"
token="$(token)"
expect "staging: the token is 32 bytes in base64url" grep --quiet --extended-regexp '^[A-Za-z0-9_-]{43}$' <<< "$token"
expect "staging: the job is given the name and the token's SHA-256, after its command" \
  called "--args=^${SEPARATOR}^master/InfernoCloud.Master.dll${SEPARATOR}enrol${SEPARATOR}Ada Operator${SEPARATOR}$(hash_of "$token")"
expect "staging: the job is never given the token" not called "$token"
expect "staging: and nothing after the hash" not called "$(hash_of "$token")${SEPARATOR}"
first="$token"

expect "a second run: runs" run staging "Ada Operator"
expect "a second run: makes a token of its own" test "$(token)" != "$first"

command_of="$(cd "$ROOT" && ENVIRONMENT=staging COMMIT=test bash -c '. cloud/deploy/steps/lib.sh && command_of master-enrol')"
expect "the job's command is lib.sh's command_of master-enrol" \
  called "--args=^${SEPARATOR}^${command_of//,/$SEPARATOR}${SEPARATOR}Ada Operator"

expect "replace: runs" run staging "Ada Operator" replace
expect "replace: the job is told to replace the keys, last" called "$(hash_of "$(token)")${SEPARATOR}replace"

printf '%s\n' "master-enrol: refused: the operator Ada Operator has 2 key(s); a further key is added in the master tool under a touch of one, and both lost are replaced with 'replace'. Nothing is made." > "$work/log"
OUTCOME=failed expect "a refusal of the job's: fails" not run staging "Ada Operator"
expect "a refusal: prints the job's refusal" said "master-enrol: refused: the operator Ada Operator has 2 key(s)"
expect "a refusal: prints no link" test -z "$(link)"
expect "a refusal: says the execution did not succeed" said "execution master-enrol-x7k2p did not succeed"

printf '%s\n' "$MADE" > "$work/log"
EXECUTE_FAILS=yes expect "a job that cannot be started: fails" not run staging "Ada Operator"
expect "a job that cannot be started: says what gcloud said" said "PERMISSION_DENIED"
expect "a job that cannot be started: prints no link" test -z "$(link)"
expect "a job that cannot be started: waits on nothing" not called "executions describe"

OUTCOME=running expect "an execution that does not end: fails" not run staging "Ada Operator"
expect "an execution that does not end: prints no link" test -z "$(link)"

expect "production: runs" run production "Ada Operator"
expect "production: executes the job master-enrol on production's project" \
  called "gcloud run jobs execute master-enrol --project=inferno-racing-prod --region=asia-northeast1 --async --format=value(metadata.name) --args="
expect "production: never reaches staging's project" not called "inferno-racing-staging"
expect "production: prints one link" test "$(link | wc -l)" -eq 1
expect "production: the link is the master tool's, as cloud/Service/Deployment.cs has it" \
  grep --quiet --fixed-strings "$production_origin/#enrol=" "$work/out"
token="$(token)"
expect "production: the job is given the token's SHA-256" \
  called "--args=^${SEPARATOR}^master/InfernoCloud.Master.dll${SEPARATOR}enrol${SEPARATOR}Ada Operator${SEPARATOR}$(hash_of "$token")"
expect "production: the job is never given the token" not called "$token"

expect "a name that is an address: refused" not run staging "ada@example.com"
expect "a name that is an address: asks nothing of Google Cloud" not called "gcloud"
expect "a name with a control character: refused" not run staging "Ada${SEPARATOR}Operator"
expect "a line break in a name: refused" not run staging $'Ada\nOperator'
expect "a line break in a name: asks nothing of Google Cloud" not called "gcloud"

expect "a third word but replace: refused" not run staging "Ada Operator" Replace
expect "a third word but replace: shows the usage" said "infra/bootstrap/master_enrol.sh staging|production"
expect "one argument: refused" not run staging
expect "one argument: asks nothing of Google Cloud" not called "gcloud"
expect "an environment that is not one: refused" not run elsewhere "Ada Operator"

if [[ "$failures" -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
