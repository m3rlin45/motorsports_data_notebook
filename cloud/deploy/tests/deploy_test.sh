#!/usr/bin/env bash
# Runs the deploy's steps and its issue script against stand-ins for gcloud, curl and gh, for the
# behaviours a healthy pipeline never shows (#449, "Done when"): a revision that fails its check
# gets no traffic and no release tag, and a second failure is a comment on the issue that is open;
# and for what a run does in an environment that has several services and sites, or is held back
# from some (#434 B10).
# Stand-ins prove what the scripts ask for, not that Google Cloud or GitHub then does it.
#
#   cloud/deploy/tests/deploy_test.sh

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
readonly ROOT
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly COMMIT_A="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
readonly COMMIT_B="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
failures=0

expect() {
  local what="$1"
  shift
  if "$@"; then
    echo "ok    $what"
  else
    echo "FAIL  $what"
    failures=$((failures + 1))
  fi
}

expect_not() {
  local what="$1"
  shift
  if "$@"; then
    echo "FAIL  $what"
    failures=$((failures + 1))
  else
    echo "ok    $what"
  fi
}

mkdir -p "$work/src/cloud/deploy" "$work/src/infra/envs/staging" \
  "$work/src/infra/envs/staging-vault" "$work/src/infra/envs/production" "$work/bin"
cp -R "$ROOT/cloud/deploy/steps" "$work/src/cloud/deploy/steps"
cp "$ROOT/cloud/deploy/staging.yaml" "$ROOT/cloud/deploy/production.yaml" "$work/src/cloud/deploy/"
cp -R "$ROOT/cloud/firebase.json" "$ROOT/cloud/web" "$ROOT/cloud/signin_web" "$work/src/cloud/"
sed --in-place "s#/workspace#$work/workspace#g" "$work/src/cloud/deploy/steps/lib.sh"

cat > "$work/bin/gcloud" <<'STUB'
#!/usr/bin/env bash
echo "gcloud $*" >> "$CALLS"
if [[ "$1 $2 $3" == "projects describe inferno-racing-staging-vault" ]]; then
  echo 456
fi
if [[ "$1 $2 $3 $4" == "beta monitoring channels list" ]]; then
  [[ -z "${VAULT_CHANNELS_FAIL:-}" ]] || exit 1
  printf '%s\n' "$VAULT_CHANNELS"
fi
if [[ "$1 $2 $3" == "run services describe" ]]; then
  printf 'candidate\t%s-00007\thttps://candidate.%s.example\thttps://%s.example\n' "$4" "$4" "$4"
fi
# A job: its execution's name, then how its one task ended (succeeded, failed, cancelled), and
# what it printed.
if [[ "$1 $2 $3" == "run jobs execute" ]]; then
  echo "$4-x7k2p"
fi
if [[ "$1 $2 $3 $4" == "run jobs executions describe" ]]; then
  if [[ "$5" == "${JOB_FAILS:-}-x7k2p" ]]; then printf '\t1\t\n'; else printf '1\t\t\n'; fi
fi
if [[ "$1 $2" == "logging read" ]]; then
  echo "what the job printed"
fi
# The instance's databases, one a line in $DATABASES; a delete is refused $DELETE_REFUSALS times
# first (a connection the server still counts); a list fails from the $LIST_FAILS_FROM-th on.
if [[ "$1 $2 $3" == "sql databases list" ]]; then
  lists=$(($(cat "$DATABASES.lists" 2>/dev/null || echo 0) + 1))
  echo "$lists" > "$DATABASES.lists"
  if [[ -n "${LIST_FAILS_FROM:-}" && "$lists" -ge "$LIST_FAILS_FROM" ]]; then
    echo "ERROR: (gcloud.sql.databases.list) HTTPError 503: the service is unavailable" >&2
    exit 1
  fi
  cat "$DATABASES"
fi
if [[ "$1 $2 $3" == "sql databases create" ]]; then
  echo "$4" >> "$DATABASES"
fi
if [[ "$1 $2 $3" == "sql databases delete" ]]; then
  refused="$(cat "$DATABASES.refused" 2>/dev/null || echo 0)"
  if [[ "$refused" -lt "${DELETE_REFUSALS:-0}" ]]; then
    echo $((refused + 1)) > "$DATABASES.refused"
    exit 1
  fi
  grep -v -x -F -- "$4" "$DATABASES" > "$DATABASES.new" || true
  mv "$DATABASES.new" "$DATABASES"
fi
# The pipeline's account, and a JWT it signs: the claims are written to the calls, the token is
# "stand-in-jwt", and with $SIGN_FAILS set it signs nothing.
if [[ "$1 $2 $3" == "config get-value account" ]]; then
  echo "${ACCOUNT-pipeline@inferno-racing-staging.iam.gserviceaccount.com}"
fi
if [[ "$1 $2 $3" == "iam service-accounts sign-jwt" ]]; then
  [[ -z "${SIGN_FAILS:-}" ]] || exit 1
  echo "claims $(cat "$4")" >> "$CALLS"
  echo -n "stand-in-jwt" > "$5"
fi
STUB
cat > "$work/bin/curl" <<'STUB'
#!/usr/bin/env bash
url="${*: -1}"
# The master tool is behind IAP: asked with a header file that holds the stand-in JWT it answers
# as itself (with $SIGNED_IN, as the other services); asked with none, a request that writes out
# its code is answered $UNASKED (IAP's 401 by default), redirected to $UNASKED_TO, and with IAP's
# header where $UNASKED_IAP is set (into the file of --dump-header); any other fails.
if [[ "$url" == *master* ]]; then
  authorized=""
  dumped=""
  previous=""
  for argument in "$@"; do
    if [[ "$previous" == --header && "$argument" == @* ]] && grep --quiet "^Authorization: Bearer stand-in-jwt$" "${argument#@}"; then
      authorized=yes
    fi
    if [[ "$previous" == --dump-header ]]; then dumped="$argument"; fi
    previous="$argument"
  done
  if [[ -z "$authorized" ]]; then
    if [[ "$*" == *--write-out* ]]; then
      if [[ -n "$dumped" ]]; then
        printf 'HTTP/2 %s\r\n' "${UNASKED:-401}" > "$dumped"
        if [[ -n "${UNASKED_IAP:-}" ]]; then printf 'x-goog-iap-generated-response: true\r\n' >> "$dumped"; fi
      fi
      printf '%s %s' "${UNASKED:-401}" "${UNASKED_TO:-}"
      exit 0
    fi
    exit 22
  fi
  case "$url" in
    */version) printf '{"commit":"%s"}' "$SERVING" ;;
    */health) [[ "$*" == *--write-out* ]] || printf '{"status":"ok","service":"master"%s}' "${SIGNED_IN:-}" ;;
  esac
  exit 0
fi
case "$url" in
  */version)
    if [[ -n "${STALE_AT:-}" && "$url" == *"$STALE_AT"* ]]; then
      printf '{"commit":"%s"}' "$STALE"
    else
      printf '{"commit":"%s"}' "$SERVING"
    fi
    ;;
  */health)
    service=server
    if [[ "$url" == *signin* || "$url" == *-auth.* ]]; then service=signin; fi
    if [[ -n "${WRONG_AT:-}" && "$url" == *"$WRONG_AT"* ]]; then service=server; fi
    [[ "$*" == *--write-out* ]] || printf '{"status":"ok","service":"%s"%s}' "$service" "${SIGNED_IN:-}"
    ;;
  */token) printf '{"access_token":"stand-in"}' ;;
  */releases\?pageSize=1)
    echo "curl $url" >> "$CALLS"
    if [[ "$url" == */sites/"${DISABLED:-}"/releases* ]]; then
      printf '{"releases":[{"type":"SITE_DISABLE"}]}'
    else
      printf '{"releases":[{"type":"DEPLOY"}]}'
    fi
    ;;
  https://inferno-racing-*.web.app/*)
    if [[ -n "${PASSED_ON:-}" && "$url" == *"/$PASSED_ON" ]]; then exit 22; fi
    folder=cloud/web
    if [[ "$url" == *-auth.* ]]; then folder=cloud/signin_web; fi
    page="${url#https://*.web.app/}"
    cat "$folder/${page:-index}.html"
    ;;
esac
STUB
cat > "$work/bin/tofu" <<'STUB'
#!/usr/bin/env bash
echo "tofu $*" >> "$CALLS"
echo "tofu root=${PWD##*/} channel=${TF_VAR_notification_channel:-} monitoring=${TF_VAR_enable_monitoring:-} $*" >> "$CALLS"
if [[ "${PWD##*/}" == staging-vault ]]; then
  if [[ "$1" == apply && -n "${VAULT_APPLY_FAIL:-}" ]]; then exit 1; fi
  if [[ "$1" == plan ]]; then exit "${VAULT_PLAN_RESULT:-0}"; fi
fi
case "$*" in
  "output -raw services") echo -n "server signin" ;;
  "output -raw sites") echo -n "server=site-a signin=site-b" ;;
  "output -raw database") echo -n "project:region:main" ;;
  "output -raw settings") echo -n "server=DATABASE_USER=server@project.iam,INFERNO_ENVIRONMENT=staging,INFERNO_RAW_BUCKET= signin=DATABASE_USER=signin@project.iam,INFERNO_ENVIRONMENT=staging,INFERNO_RAW_BUCKET=,INFERNO_SECURITY_LEDGER=project-ledger" ;;
  "output -raw commands") echo -n "break-glass make-team operator-action prove-mail support-person" ;;
  "output -raw scheduled") echo -n "jobs security-ledger" ;;
  "output -raw iap") echo -n "master" ;;
esac
STUB
cat > "$work/bin/npx" <<'STUB'
#!/usr/bin/env bash
echo "npx $*" >> "$CALLS"
echo "firebaserc $(tr -d ' \n' < .firebaserc)" >> "$CALLS"
STUB
cat > "$work/bin/date" <<'STUB'
#!/usr/bin/env bash
now="$(cat "$CLOCK" 2>/dev/null || echo 0)"
echo $((now + 60)) > "$CLOCK"
echo "$now"
STUB
printf '#!/usr/bin/env bash\n' > "$work/bin/sleep"
cat > "$work/bin/gh" <<'STUB'
#!/usr/bin/env bash
if [[ "$1 $2" == "issue list" ]]; then
  echo "${OPEN_ISSUE:-}"
else
  echo "gh $*" >> "$CALLS"
fi
STUB
chmod +x "$work/bin/"*
export CALLS="$work/calls" CLOCK="$work/clock" DATABASES="$work/databases"

step() {
  local interpreter=bash
  case "$1" in infra|settled|vault-channel) interpreter='sh' ;; esac
  (cd "$work/src" && PATH="$work/bin:$PATH" COMMIT="$COMMIT_A" \
    "$interpreter" "cloud/deploy/steps/$1.sh") > "$work/out" 2>&1
}
called() { grep --quiet --fixed-strings -- "$1" "$CALLS" 2>/dev/null; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }

readonly VAULT_CHANNEL="projects/inferno-racing-staging-vault/notificationChannels/123"

readonly SETTINGS_SERVER="DATABASE_INSTANCE=inferno-racing-staging:asia-northeast1:main,DATABASE_NAME=inferno,DATABASE_USER=server@inferno-racing-staging.iam,INFERNO_ENVIRONMENT=staging,INFERNO_RAW_BUCKET="
readonly SETTINGS_SIGNIN="DATABASE_INSTANCE=inferno-racing-staging:asia-northeast1:main,DATABASE_NAME=inferno,DATABASE_USER=signin@inferno-racing-staging.iam,INFERNO_ENVIRONMENT=staging,INFERNO_RAW_BUCKET=,MAIL_KEY_SECRET=projects/inferno-racing-staging/secrets/resend-api-key"

fresh() {
  rm -rf "$work/workspace" "$CALLS" "$CLOCK" "$work/src/cloud/.firebaserc"
  mkdir -p "$work/workspace/run"
  export ENVIRONMENT="$1"
  unset STALE_AT STALE DISABLED WRONG_AT JOB_FAILS SIGNED_IN PASSED_ON DELETE_REFUSALS UNASKED UNASKED_TO UNASKED_IAP SIGN_FAILS ACCOUNT LIST_FAILS_FROM BUILD_ID
  unset VAULT_CHANNELS_FAIL VAULT_APPLY_FAIL VAULT_PLAN_RESULT
  unset TF_VAR_notification_channel TF_VAR_enable_monitoring
  export VAULT_CHANNELS="$VAULT_CHANNEL|email|Vault owner|True|"
  echo inferno > "$DATABASES"
  rm -f "$DATABASES.refused" "$DATABASES.lists"
  case "$1" in
    staging)
      echo -n "inferno-racing-staging:asia-northeast1:main" > "$work/workspace/run/database"
      echo -n "server=$SETTINGS_SERVER signin=$SETTINGS_SIGNIN" > "$work/workspace/run/settings"
      export SIGNED_IN=',"database":"ok"'
      echo -n "server signin" > "$work/workspace/run/services"
      echo -n "server=inferno-racing-staging signin=inferno-racing-staging-auth" > "$work/workspace/run/sites"
      echo -n "break-glass make-team operator-action prove-mail support-person" > "$work/workspace/run/commands"
      echo -n "jobs security-ledger" > "$work/workspace/run/scheduled"
      echo -n "" > "$work/workspace/run/iap"
      echo "signin-00007 https://candidate.signin.example https://signin.example" > "$work/workspace/run/revision.signin"
      ;;
    production)
      echo -n "" > "$work/workspace/run/database"
      echo -n "" > "$work/workspace/run/settings"
      echo -n "server" > "$work/workspace/run/services"
      echo -n "server=inferno-racing-prod" > "$work/workspace/run/sites"
      echo -n "" > "$work/workspace/run/commands"
      echo -n "" > "$work/workspace/run/scheduled"
      echo -n "" > "$work/workspace/run/iap"
      ;;
  esac
  echo "server-00007 https://candidate.server.example https://server.example" > "$work/workspace/run/revision.server"
  echo "asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server@sha256:1234" > "$work/workspace/run/image"
}

readonly SETTINGS_MASTER="DATABASE_INSTANCE=inferno-racing-staging:asia-northeast1:main,DATABASE_NAME=inferno,DATABASE_USER=master@inferno-racing-staging.iam,INFERNO_ENVIRONMENT=staging"
with_master() {
  echo -n "server signin master" > "$work/workspace/run/services"
  echo -n "server=$SETTINGS_SERVER signin=$SETTINGS_SIGNIN master=$SETTINGS_MASTER" > "$work/workspace/run/settings"
  echo -n "master" > "$work/workspace/run/iap"
  echo "master-00007 https://candidate.master.example https://master.example" > "$work/workspace/run/revision.master"
}


fresh staging
export SERVING="$COMMIT_B"
expect_not "check fails when the new revisions answer another commit" step check
expect_not "  and it asks Google Cloud for nothing: the traffic is where it was" called "gcloud"

fresh staging
export SERVING="$COMMIT_A" STALE_AT="candidate.signin" STALE="$COMMIT_B"
expect_not "check fails when one service of two answers another commit" step check
expect "  having passed the other" said "https://candidate.server.example/health answers as server"
expect_not "  and it asks Google Cloud for nothing: no service's traffic has moved" called "gcloud"

fresh staging
export SERVING="$COMMIT_A"
expect "check passes when every new revision answers this commit" step check
expect "  the web server's" said "https://candidate.server.example/version answers $COMMIT_A"
expect "  and the sign-in service's" said "https://candidate.signin.example/version answers $COMMIT_A"
expect "  each as its own service" said "https://candidate.signin.example/health answers as signin"
expect_not "  and still moves no traffic itself" called "update-traffic"

fresh staging
export SERVING="$COMMIT_A" WRONG_AT="candidate.signin"
expect_not "check fails when a revision was started as another service" step check
expect "  saying which" said "https://candidate.signin.example/health does not answer as signin"
expect_not "  and it asks Google Cloud for nothing: no service's traffic has moved" called "gcloud"

fresh staging
export SERVING="$COMMIT_A"
unset SIGNED_IN
expect_not "check fails when a revision has not signed in to the environment's database" step check
expect "  saying which" said "https://candidate.server.example/health does not answer as server"
expect_not "  and it asks Google Cloud for nothing: no service's traffic has moved" called "gcloud"

fresh production
export SERVING="$COMMIT_A"
expect "check passes in production, where no service has a database to sign in to" step check


fresh staging
with_master
export SERVING="$COMMIT_A"
expect "check passes with the master tool behind IAP" step check
expect "  having found that IAP refuses it a request with no token" said "master: asked with no token: 401"
expect "  by IAP's 401" said "master: the refusal is IAP's (401)"
expect "  having asked it through IAP, with a JWT the pipeline signs for that address" called 'claims {"iss":"pipeline@inferno-racing-staging.iam.gserviceaccount.com","sub":"pipeline@inferno-racing-staging.iam.gserviceaccount.com","aud":"https://candidate.master.example/*"'
expect "  as the pipeline's own account" called "iam service-accounts sign-jwt"
expect "  answering this commit" said "https://candidate.master.example/version answers $COMMIT_A"
expect "  as the master tool, signed in to the database" said "https://candidate.master.example/health answers as master"
expect "  the others as before, with theirs" said "https://candidate.signin.example/health answers as signin"
expect_not "  never printing the token" said "stand-in-jwt"
expect_not "  nor leaving it behind" test -e "$work/workspace/run/authorization.master"
expect_not "  and moves no traffic itself" called "update-traffic"

fresh staging
with_master
export SERVING="$COMMIT_A" UNASKED=200
expect_not "check fails when the master tool answers a request with no token" step check
expect "  saying that IAP does not hold it" said "https://candidate.master.example/health is not refused by IAP when asked with no token: IAP does not hold it"
expect_not "  and moves no traffic" called "update-traffic"
expect_not "  leaving no answer's headers behind" test -e "$work/workspace/run/unasked.master"

fresh staging
with_master
export SERVING="$COMMIT_A" UNASKED=403
expect_not "check fails when only Cloud Run's invoker check refuses a request with no token" step check
expect "  saying that IAP does not hold it" said "https://candidate.master.example/health is not refused by IAP when asked with no token: IAP does not hold it"
expect_not "  and moves no traffic" called "update-traffic"

fresh staging
with_master
export SERVING="$COMMIT_A" UNASKED=403 UNASKED_IAP=1
expect "check passes when the refusal of a request with no token carries IAP's header" step check
expect "  saying so" said "master: the refusal is IAP's (its header)"
expect_not "  leaving no answer's headers behind" test -e "$work/workspace/run/unasked.master"

fresh staging
with_master
export SERVING="$COMMIT_A" UNASKED=302 UNASKED_TO="https://accounts.google.com/o/oauth2/v2/auth?client_id=stand-in"
expect "check passes when IAP sends a request with no token to Google's sign-in" step check
expect "  saying so" said "master: the refusal is IAP's (to Google's sign-in)"

fresh staging
with_master
export SERVING="$COMMIT_A" UNASKED=302 UNASKED_TO="https://elsewhere.example/sign-in"
expect_not "check fails when a request with no token is sent anywhere but Google's sign-in" step check

fresh staging
with_master
export SERVING="$COMMIT_A" SIGN_FAILS=1
expect_not "check fails when the pipeline cannot sign a token for IAP" step check
expect "  saying so" said "master: the pipeline's account could not sign a token for IAP"

fresh staging
with_master
export SERVING="$COMMIT_A" ACCOUNT=""
expect_not "check fails when the run is signed in as no service account" step check
expect "  saying so" said "master: the run is signed in as no service account"
expect_not "  and signs nothing" called "sign-jwt"

fresh staging
with_master
rm "$work/workspace/run/iap"
export SERVING="$COMMIT_A"
expect_not "check fails when the infra step left no word of the services behind IAP" step check
expect_not "  and asks nothing of any service's address" said "answers"


fresh staging
rm "$work/workspace/run/services" "$work/workspace/run/sites" "$work/workspace/run/database" "$work/workspace/run/settings" "$work/workspace/run/commands" "$work/workspace/run/scheduled" "$work/workspace/run/iap"
expect "vault-channel finds the staging owner's email channel" step vault-channel
expect "  querying only staging's vault" called "beta monitoring channels list --project=inferno-racing-staging-vault"
expect "  keeping only the opaque channel ID" test "$(cat "$work/workspace/run/vault-channel")" = "$VAULT_CHANNEL"
expect "infra applies the vault and environment infrastructure" step infra
expect "  the vault in its own root, with the monitoring default and the discovered channel" called "tofu root=staging-vault channel=$VAULT_CHANNEL monitoring= apply -input=false -no-color -auto-approve -lock-timeout=120s"
expect "  the ordinary environment separately" called "tofu root=staging channel= monitoring= apply -input=false -no-color -auto-approve -lock-timeout=120s"
expect "  with no approval" called "tofu apply -input=false -no-color -auto-approve -lock-timeout=120s"
expect "  and leaves the later steps its services, as OpenTofu gives them" test "$(cat "$work/workspace/run/services")" = "server signin"
expect "  and its sites" test "$(cat "$work/workspace/run/sites")" = "server=site-a signin=site-b"
expect "  and its database" test "$(cat "$work/workspace/run/database")" = "project:region:main"
expect "  and what its services are told of it" test "$(cat "$work/workspace/run/settings")" = "server=DATABASE_USER=server@project.iam,INFERNO_ENVIRONMENT=staging,INFERNO_RAW_BUCKET= signin=DATABASE_USER=signin@project.iam,INFERNO_ENVIRONMENT=staging,INFERNO_RAW_BUCKET=,INFERNO_SECURITY_LEDGER=project-ledger"
expect "  and its operator's commands" test "$(cat "$work/workspace/run/commands")" = "break-glass make-team operator-action prove-mail support-person"
expect "  and its scheduled jobs" test "$(cat "$work/workspace/run/scheduled")" = "jobs security-ledger"
expect "  and its services behind IAP" test "$(cat "$work/workspace/run/iap")" = "master"


fresh staging
export VAULT_CHANNELS="$VAULT_CHANNEL|email|Vault owner|true|VERIFIED"
expect "vault-channel accepts an explicitly verified email" step vault-channel

fresh staging
export VAULT_CHANNELS="$VAULT_CHANNEL|email|Vault owner|true|VERIFICATION_STATUS_UNSPECIFIED"
expect "vault-channel accepts an email for which verification is unnecessary" step vault-channel

fresh staging
export VAULT_CHANNELS="projects/456/notificationChannels/123|email|Vault owner|True|VERIFIED"
expect "vault-channel accepts the API's equivalent project-number resource name" step vault-channel
expect "  normalizing it to the named staging project" test "$(cat "$work/workspace/run/vault-channel")" = "$VAULT_CHANNEL"

for bad_channel in "" \
  "$VAULT_CHANNEL|email|Other|True|" \
  "$VAULT_CHANNEL|email|Vault owner|False|" \
  "$VAULT_CHANNEL|email|Vault owner|True|VERIFIED|False|UNVERIFIED" \
  "$VAULT_CHANNEL|email|Vault owner|True|UNVERIFIED" \
  "$VAULT_CHANNEL|sms|Vault owner|True|VERIFIED" \
  "projects/inferno-racing-vault/notificationChannels/123|email|Vault owner|True|VERIFIED" \
  "projects/789/notificationChannels/123|email|Vault owner|True|VERIFIED" \
  "$VAULT_CHANNEL|email|Vault owner|True|"$'\n'"${VAULT_CHANNEL}2|email|Vault owner|True|"; do
  fresh staging
  export VAULT_CHANNELS="$bad_channel"
  # A stale channel file from a failed retry must disappear.
  printf '%s\n' "$VAULT_CHANNEL" > "$work/workspace/run/vault-channel"
  expect_not "vault-channel rejects a missing, disabled, ambiguous or invalid owner's channel" step vault-channel
  expect_not "  leaving no channel for apply" test -e "$work/workspace/run/vault-channel"
  expect_not "  and infra refuses without touching OpenTofu" step infra
  expect_not "  no backend initialized" called "tofu init"
done

fresh staging
export VAULT_CHANNELS_FAIL=1
expect_not "vault-channel fails when monitoring channels cannot be listed" step vault-channel
expect_not "  leaving no channel" test -e "$work/workspace/run/vault-channel"

fresh staging
export TF_VAR_notification_channel="projects/inferno-racing-vault/notificationChannels/123"
export TF_VAR_enable_monitoring=false
expect_not "infra refuses an inherited channel without discovery" step infra
expect_not "settled refuses an inherited channel without discovery" step settled
expect_not "  without initializing any backend" called "tofu init"
expect "vault-channel finds the channel despite inherited settings" step vault-channel
expect "infra uses the discovered channel and the monitoring default" step infra
expect "  applying the vault with its own channel and default" called "tofu root=staging-vault channel=$VAULT_CHANNEL monitoring= apply"
expect "settled uses the same channel and monitoring default" step settled
expect "  planning the vault with its own channel and default" called "tofu root=staging-vault channel=$VAULT_CHANNEL monitoring= plan"

fresh staging
expect "vault-channel finds the channel before a vault apply" step vault-channel
export VAULT_APPLY_FAIL=1
expect_not "infra fails when the staging vault cannot be applied" step infra
expect_not "  without applying the main staging project" called "tofu root=staging channel= monitoring= apply"

fresh staging
expect "vault-channel finds the channel before the second plan" step vault-channel
expect "settled checks both staging roots" step settled
expect "  the vault plan uses the same notification channel" called "tofu root=staging-vault channel=$VAULT_CHANNEL monitoring= plan -input=false -no-color -lock-timeout=120s -detailed-exitcode"
expect "  and the ordinary staging plan" called "tofu root=staging channel= monitoring= plan -input=false -no-color -lock-timeout=120s -detailed-exitcode"

for result in 1 2; do
  fresh staging
  expect "vault-channel finds the channel before a failed second plan" step vault-channel
  export VAULT_PLAN_RESULT="$result"
  expect_not "settled refuses errors or drift in the staging vault plan" step settled
done

fresh production
expect_not "vault-channel cannot run in production" step vault-channel
expect_not "  asking Google for nothing" called "gcloud"
expect "infra applies production independently" step infra
expect "settled checks production independently" step settled
expect_not "  without touching staging's vault" called "tofu root=staging-vault"
expect_not "  without touching production's vault" called "tofu root=vault"

fresh staging
touch "$work/workspace/run/superseded"
expect "vault-channel exits successfully for a superseded staging run" step vault-channel
expect_not "  without reading the channel" called "gcloud"
expect "infra exits successfully for a superseded staging run" step infra
expect_not "  without applying the vault" called "tofu apply"

steps="$(sed -n 's/^  - id: //p' "$ROOT/cloud/deploy/staging.yaml" | tr '\n' ' ')"
expect "staging's run reads the channel after ordering and before infrastructure" grep --quiet " order vault-channel infra " <<< " $steps "
steps="$(sed -n 's/^  - id: //p' "$ROOT/cloud/deploy/production.yaml" | tr '\n' ' ')"
expect_not "production's run never reads a vault channel" grep --quiet " vault-channel " <<< " $steps "

readonly IMAGE_REF="asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server@sha256:1234"

for job in guard migrate; do
  fresh staging
  expect "$job runs in staging" step "$job"
  expect "  the job given this run's image and its own command" called "run jobs update $job --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=schema/InfernoCloud.Schema.dll,$job"
  expect "  and started" called "run jobs execute $job --project=inferno-racing-staging --region=asia-northeast1 --async"
  expect "  its result read from the execution itself" called "run jobs executions describe $job-x7k2p"
  expect "  what it printed copied into the run's log" said "$job: what the job printed"
  expect "  and it passes because the job's task succeeded" said "$job: execution $job-x7k2p succeeded"

  fresh staging
  export JOB_FAILS="$job"
  expect_not "$job fails when the job's task failed" step "$job"
  expect "  saying so, after what the job printed" said "$job: execution $job-x7k2p failed (succeeded, failed, cancelled: 0 1 0)"

  fresh production
  expect "$job passes in production, which has no database" step "$job"
  expect "  saying that there was nothing to do" said "$job: this environment has no database; nothing to do"
  expect_not "  and asking Google Cloud for nothing" called "gcloud"

  fresh staging
  rm "$work/workspace/run/database"
  expect_not "$job fails when the infra step left no word of a database" step "$job"
  expect_not "  and asks Google Cloud for nothing" called "gcloud"
done

for environment in staging production; do
  steps="$(sed -n 's/^  - id: //p' "$ROOT/cloud/deploy/$environment.yaml" | tr '\n' ' ')"
  expect "$environment's run takes guard, then migrate, then deploys" grep --quiet " guard migrate deploy " <<< " $steps"
done


line_of() { grep --line-number --fixed-strings -- "$1" "$CALLS" | head -n 1 | cut -d: -f1; }
databases_are() { [[ "$(tr '\n' ' ' < "$DATABASES")" == "$1" ]]; }
never_the_real_one() { ! grep --quiet -e "sql databases create inferno " -e "sql databases delete inferno " "$CALLS"; }
nothing_made() { [[ ! -e "$CALLS" ]] || ! grep --quiet "sql databases create" "$CALLS"; }

readonly BUILD="0F2C7D1E-5a6b-4c3d-9e8f-7a6b5c4d3e2f"
readonly OURS="rehearsal_100000_0f2c7d1e_5a6b_4c3d_9e8f_7a6b5c4d3e2f"
LIFETIME="$(sed -n 's/^timeout: \([0-9]*\)s$/\1/p' "$ROOT/cloud/deploy/staging.yaml")"
readonly LIFETIME
rehearsal() {
  fresh staging
  echo 100000 > "$CLOCK"
  export BUILD_ID="$BUILD"
}

rehearsal
expect "rehearse runs in staging" step rehearse
expect "  making an empty database on the run's instance, named for the run" called "sql databases create $OURS --instance=main --project=inferno-racing-staging --quiet"
expect "  guard on it, the run's own job told that database for this execution alone" called "run jobs execute guard --project=inferno-racing-staging --region=asia-northeast1 --async --update-env-vars=DATABASE_NAME=$OURS"
expect "  and migrate likewise" called "run jobs execute migrate --project=inferno-racing-staging --region=asia-northeast1 --async --update-env-vars=DATABASE_NAME=$OURS"
rehearsal_order() {
  local made guard migrate dropped
  made="$(line_of "sql databases create $OURS")"
  guard="$(line_of "run jobs execute guard")"
  migrate="$(line_of "run jobs execute migrate")"
  dropped="$(line_of "sql databases delete $OURS")"
  [[ -n "$made" && -n "$guard" && -n "$migrate" && -n "$dropped" ]] && ((made < guard && guard < migrate && migrate < dropped))
}
expect "  in that order, and then dropping it" rehearsal_order
expect "  leaving the instance with the real database alone" databases_are "inferno "
expect "  never making or dropping the real one" never_the_real_one
expect_not "  and changing no job's own settings" grep --quiet "run jobs update .*DATABASE_NAME" "$CALLS"
expect "  saying it passed" said "rehearsal: this commit's guard and migrate passed on an empty database"
expect "staging's run gives the step its build's id" grep --quiet -x -F -- "      - BUILD_ID=\$BUILD_ID" "$ROOT/cloud/deploy/staging.yaml"

over="rehearsal_$((100000 - LIFETIME - 1))_over"
edge="rehearsal_$((100000 - LIFETIME))_edge"
going="rehearsal_99940_going"
rehearsal
printf '%s\n' "$over" "$edge" "$going" rehearsal_notime_x rehearsal rehearsals >> "$DATABASES"
expect "rehearse runs beside other runs' databases" step rehearse
first_dropped() { (($(line_of "sql databases delete $1 ") < $(line_of "sql databases create $OURS"))); }
expect "  dropping the one whose run is over before it makes its own" first_dropped "$over"
expect "  and the first form's, whenever it is there" first_dropped rehearsal
expect "  leaving every other, its own dropped after" databases_are "inferno $edge $going rehearsal_notime_x rehearsals "
expect "  saying why it left the one that may still be going" said "rehearsal: $going may be another run's, still going; left"
expect "  and the one whose name says nothing of when" said "rehearsal: rehearsal_notime_x says nothing of when it was made; left"
expect "  never the real one" never_the_real_one

rehearsal
echo "$over" >> "$DATABASES"
export DELETE_REFUSALS=6
expect "rehearse goes on when a leftover cannot be dropped" step rehearse
expect "  saying it is left" said "rehearsal: the leftover $over is left; a later run drops it"
expect "  and drops its own" databases_are "inferno $over "

for job in guard migrate; do
  rehearsal
  export JOB_FAILS="$job"
  expect_not "rehearse fails when $job fails on the empty database" step rehearse
  expect "  and still drops it" databases_are "inferno "
  expect "  never the real one" never_the_real_one
done

rehearsal
export DELETE_REFUSALS=2
expect "rehearse asks again when the drop is refused for a moment" step rehearse
expect "  and the database goes" databases_are "inferno "

rehearsal
export LIST_FAILS_FROM=1
expect_not "rehearse fails when the databases cannot be listed before it begins" step rehearse
expect "  saying so" said "rehearsal: the instance's databases could not be listed"
expect "  having made nothing" nothing_made

rehearsal
export LIST_FAILS_FROM=2
expect "rehearse passes when only its own drop cannot list the databases" step rehearse
expect "  saying so" said "rehearsal: the instance's databases could not be listed"
expect "  and that its database is left for a later run" said "rehearsal: database $OURS is left; a later run drops it once this run is over"
expect "  which it is" databases_are "inferno $OURS "

for wrong in "" "-_/"; do
  rehearsal
  export BUILD_ID="$wrong"
  expect_not "rehearse fails on the build id '$wrong', which names no run" step rehearse
  expect "  having made nothing" nothing_made
done

rehearsal
odd="Ab/C d;--x'$(printf 'y%.0s' {1..80})"
export BUILD_ID="$odd"
expect "rehearse runs on a build id of any characters and length" step rehearse
made_name() { sed -n 's/^gcloud sql databases create \([^ ]*\) .*/\1/p' "$CALLS"; }
expect "  naming its database in lowercase letters, digits and underscores, 63 at most" \
  test "$(made_name)" = "rehearsal_100000_ab_c_d___x_$(printf 'y%.0s' {1..35})"
expect "  and dropping it" databases_are "inferno "

rehearsal
echo -n "server=DATABASE_NAME=rehearsal_x signin=DATABASE_NAME=rehearsal_x" > "$work/workspace/run/settings"
printf '%s\n' rehearsal_x "$over" > "$DATABASES"
expect_not "rehearse fails where the real database's name begins rehearsal_" step rehearse
expect "  having made nothing" nothing_made
expect_not "  nor dropped anything" called "sql databases delete"

rehearsal
echo -n "server=DATABASE_NAME=rehearsal signin=DATABASE_NAME=rehearsal" > "$work/workspace/run/settings"
printf '%s\n' rehearsal "$over" > "$DATABASES"
expect_not "rehearse fails where the real database's name is the first form's, rehearsal" step rehearse
expect "  having made nothing" nothing_made
expect_not "  nor dropped anything" called "sql databases delete"

rehearsal
cp "$work/src/cloud/deploy/staging.yaml" "$work/staging.yaml"
sed --in-place '/^timeout: /d' "$work/src/cloud/deploy/staging.yaml"
echo "$over" >> "$DATABASES"
expect_not "rehearse fails where the pipeline's file gives no timeout" step rehearse
expect "  having made nothing" nothing_made
expect_not "  nor dropped a leftover" called "sql databases delete"
mv "$work/staging.yaml" "$work/src/cloud/deploy/staging.yaml"

fresh production
expect "rehearse passes in production, which has no database" step rehearse
expect "  saying so" said "this environment has no database; nothing to rehearse"
expect_not "  and asking Google Cloud for nothing" called "gcloud"

steps="$(sed -n 's/^  - id: //p' "$ROOT/cloud/deploy/staging.yaml" | tr '\n' ' ')"
expect "staging's run rehearses, marks the image and ends with the acceptance run" grep --quiet " rehearse mark acceptance $" <<< " $steps"
steps="$(sed -n 's/^  - id: //p' "$ROOT/cloud/deploy/production.yaml" | tr '\n' ' ')"
expect_not "production's run does not rehearse" grep --quiet " rehearse " <<< " $steps "


fresh staging
expect "deploy runs in staging" step deploy
expect "  the web server, from the image, by its command, with no traffic, with the database's socket, its own login and the environment's name" called "run deploy server --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=server/InfernoCloud.Server.dll --no-traffic --tag=candidate --set-cloudsql-instances=inferno-racing-staging:asia-northeast1:main --update-env-vars=$SETTINGS_SERVER"
expect "  the sign-in service, from the same image, by its own command, told where the mail key is kept too" called "run deploy signin --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=signin/InfernoCloud.SignIn.dll --no-traffic --tag=candidate --set-cloudsql-instances=inferno-racing-staging:asia-northeast1:main --update-env-vars=$SETTINGS_SIGNIN"
expect "  and leaves each revision where the later steps read it" grep --quiet "^signin-00007 https://candidate.signin.example https://signin.example$" "$work/workspace/run/revision.signin"

fresh staging
with_master
expect "deploy runs in staging with the master tool" step deploy
expect "  the master tool, from the same image, by its own command, with the database's socket, its own login and the environment's name" called "run deploy master --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=master/InfernoCloud.Master.dll --no-traffic --tag=candidate --set-cloudsql-instances=inferno-racing-staging:asia-northeast1:main --update-env-vars=$SETTINGS_MASTER"
expect "  the web server as before" called "run deploy server --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=server/InfernoCloud.Server.dll --no-traffic --tag=candidate --set-cloudsql-instances=inferno-racing-staging:asia-northeast1:main --update-env-vars=$SETTINGS_SERVER"

fresh production
expect "deploy runs in production, which is held back" step deploy
expect "  the web server" called "run deploy server --project=inferno-racing-prod --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=server/InfernoCloud.Server.dll --no-traffic --tag=candidate"
expect_not "  told of no database" called "cloudsql-instances"
expect_not "  nor given a login" called "update-env-vars"
expect_not "  and asks nothing of a sign-in service" called "signin"

fresh staging
echo -n "server other" > "$work/workspace/run/services"
expect_not "deploy fails on a service the image has no command for" step deploy
expect_not "  without deploying it" called "run deploy other"

fresh staging
echo -n "server=$SETTINGS_SERVER" > "$work/workspace/run/settings"
expect_not "deploy fails on a service with no settings for the environment's database" step deploy
expect "  saying which" said "signin has no settings for the environment's database"
expect_not "  without deploying it" called "run deploy signin"

fresh staging
rm "$work/workspace/run/settings"
expect_not "deploy fails when the infra step left no word of the services' settings" step deploy
expect_not "  and asks Google Cloud for nothing" called "gcloud"

fresh staging
rm "$work/workspace/run/services"
expect_not "a step fails when the infra step left no list of services" step deploy
expect_not "  and asks Google Cloud for nothing" called "gcloud"


fresh staging
expect "traffic moves all of it to the checked revisions" step traffic
expect "  the web server's, by name" called "update-traffic server --project=inferno-racing-staging --region=asia-northeast1 --quiet --to-revisions=server-00007=100"
expect "  and the sign-in service's" called "update-traffic signin --project=inferno-racing-staging --region=asia-northeast1 --quiet --to-revisions=signin-00007=100"
expect_not "  and does not mark the image: a later step can still fail" called "tags add"

fresh staging
with_master
export SERVING="$COMMIT_A"
expect "traffic moves the master tool's too" step traffic
expect "  by name" called "update-traffic master --project=inferno-racing-staging --region=asia-northeast1 --quiet --to-revisions=master-00007=100"
expect "  and waits for its address to answer this commit, through IAP" said "https://master.example/version answers $COMMIT_A"
expect "  with a JWT for that address" called '"aud":"https://master.example/*"'
expect_not "  leaving no token behind" test -e "$work/workspace/run/authorization.master"

fresh production
expect "traffic runs in production" step traffic
expect "  for the web server" called "update-traffic server --project=inferno-racing-prod"
expect_not "  and for nothing else" called "signin"


fresh staging
expect "commands runs in staging" step commands
expect "  giving make-team this run's image and its command, from the sign-in service's program" called "run jobs update make-team --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=signin/InfernoCloud.SignIn.dll,make-team"
expect "  and prove-mail (TEMPORARY) the same, with its own command" called "run jobs update prove-mail --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=signin/InfernoCloud.SignIn.dll,prove-mail"
expect "  and support-person the same, with its own command" called "run jobs update support-person --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=signin/InfernoCloud.SignIn.dll,support-person"
expect "  and break-glass the same, with its own command" called "run jobs update break-glass --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=signin/InfernoCloud.SignIn.dll,break-glass"
expect "  and operator-action the same, with its own command" called "run jobs update operator-action --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=signin/InfernoCloud.SignIn.dll,operator-action"
expect_not "  and starting nothing" called "run jobs execute"

fresh production
expect "commands passes in production, which has none" step commands
expect "  saying that there was nothing to do" said "this environment has no operator's commands; nothing to do"
expect_not "  and asking Google Cloud for nothing" called "gcloud"

fresh staging
rm "$work/workspace/run/commands"
expect_not "commands fails when the infra step left no word of the operator's commands" step commands
expect_not "  and asks Google Cloud for nothing" called "gcloud"

fresh staging
echo -n "make-team other" > "$work/workspace/run/commands"
expect_not "commands fails on a command the image has no command for" step commands
expect_not "  without updating it" called "run jobs update other"

for environment in staging production; do
  steps="$(sed -n 's/^  - id: //p' "$ROOT/cloud/deploy/$environment.yaml" | tr '\n' ' ')"
  expect "$environment's run gives the commands their image once the traffic has moved" grep --quiet " traffic commands " <<< " $steps"
  expect "$environment's run gives the scheduled jobs theirs after that, past the migrate step" grep --quiet " migrate .* traffic commands scheduled " <<< " $steps"
done


fresh staging
expect "scheduled runs in staging" step scheduled
expect "  giving the job runner this run's image and its command" called "run jobs update jobs --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=jobs/InfernoCloud.Jobs.dll,run"
expect "  giving the security ledger retry job this run's image" called "run jobs update security-ledger --project=inferno-racing-staging --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=signin/InfernoCloud.SignIn.dll,security-ledger"
expect_not "  and starting nothing" called "run jobs execute"

fresh production
expect "scheduled passes in production, which has none" step scheduled
expect "  saying that there was nothing to do" said "this environment has no scheduled jobs; nothing to do"
expect_not "  and asking Google Cloud for nothing" called "gcloud"

fresh staging
rm "$work/workspace/run/scheduled"
expect_not "scheduled fails when the infra step left no word of the scheduled jobs" step scheduled
expect_not "  and asks Google Cloud for nothing" called "gcloud"

fresh staging
echo -n "jobs other" > "$work/workspace/run/scheduled"
expect_not "scheduled fails on a job the image has no command for" step scheduled
expect_not "  without updating it" called "run jobs update other"

fresh staging
echo "$COMMIT_B is serving" > "$work/workspace/run/superseded"
expect "a superseded run's scheduled step passes" step scheduled
expect_not "  and updates no job" called "gcloud"

fresh staging
expect "mark tags the image as the one staging ran" step mark
expect "  with staging-<commit>" called "tags add --quiet asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server:$COMMIT_A asia-northeast1-docker.pkg.dev/inferno-racing-staging/images/server:staging-$COMMIT_A"

fresh staging
echo "$COMMIT_B is serving" > "$work/workspace/run/superseded"
expect "a superseded run's mark passes" step mark
expect_not "  and tags nothing" called "gcloud"

expect_not "production's run marks nothing and has no acceptance run" grep --quiet "mark.sh\|acceptance" "$ROOT/cloud/deploy/production.yaml"


fresh staging
expect "hosting runs in staging" step hosting
expect "  releasing both sites in one release" called "deploy --only hosting:server,hosting:signin --project inferno-racing-staging --non-interactive"
expect "  each target meaning staging's site" called 'firebaserc {"targets":{"inferno-racing-staging":{"hosting":{"server":["inferno-racing-staging"],"signin":["inferno-racing-staging-auth"]}}}}'
expect "  and finds the main site's page" said "https://inferno-racing-staging.web.app/ shows the page (<title>Inferno Racing</title>)"
expect "  and the page a sign-in returns to" said "https://inferno-racing-staging.web.app/signed-in shows the page (<title>Signing in: Inferno Racing</title>)"
expect "  and the page an invitation's link opens" said "https://inferno-racing-staging.web.app/invited shows the page (<title>Opening your invitation: Inferno Racing</title>)"
expect "  and the sign-in host's" said "https://inferno-racing-staging-auth.web.app/ shows the page (<title>Sign in: Inferno Racing</title>)"
expect "  and its invitation page, at its address without .html" said "https://inferno-racing-staging-auth.web.app/invitation shows the page (<title>Your invitation: Inferno Racing</title>)"
expect "  and its Team page" said "https://inferno-racing-staging-auth.web.app/team shows the page (<title>Team: Inferno Racing</title>)"
expect "  each site reaching its own service" said "https://inferno-racing-staging-auth.web.app reaches signin"

fresh production
expect "hosting runs in production, which is held back" step hosting
expect "  releasing the main site alone" called "deploy --only hosting:server --project inferno-racing-prod --non-interactive"
expect "  the one target meaning production's site" called 'firebaserc {"targets":{"inferno-racing-prod":{"hosting":{"server":["inferno-racing-prod"]}}}}'
expect_not "  and asks nothing of a sign-in host" called "auth"
expect "  and finds the home page, which production serves with no API behind it" said "https://inferno-racing-prod.web.app/ shows the page (<title>Inferno Racing</title>)"
expect "  and the page a sign-in returns to" said "https://inferno-racing-prod.web.app/signed-in shows the page (<title>Signing in: Inferno Racing</title>)"
expect "  and the page an invitation's link opens" said "https://inferno-racing-prod.web.app/invited shows the page (<title>Opening your invitation: Inferno Racing</title>)"

fresh staging
export DISABLED="inferno-racing-staging-auth"
expect_not "hosting fails while the off switch has one site disabled" step hosting
expect "  saying which" said "the off switch has disabled inferno-racing-staging-auth"
expect_not "  and releases no site: a deploy does not turn one back on" called "npx"

fresh staging
export STALE_AT="inferno-racing-staging-auth.web.app" STALE="$COMMIT_B"
expect_not "hosting fails when one site does not reach this commit's service" step hosting

fresh staging
export WRONG_AT="inferno-racing-staging-auth.web.app"
expect_not "hosting fails when a site's rule reaches another service" step hosting
expect "  saying which" said "https://inferno-racing-staging-auth.web.app/health does not answer as signin"

fresh staging
export PASSED_ON="invitation"
expect_not "hosting fails when a page is passed on to the service rather than served" step hosting
expect_not "  and says it is shown" said "/invitation shows the page"

targets="$(node --print 'JSON.parse(require("fs").readFileSync(process.argv[1], "utf8")).hosting.map((entry) => entry.target + "=" + entry.rewrites[0].run.serviceId + ":" + entry.public).join(" ")' "$ROOT/cloud/firebase.json")"
expect "firebase.json's targets are the services, each in front of its own" test "$targets" = "server=server:web signin=signin:signin_web"


report() {
  rm -f "$CALLS"
  PATH="$work/bin:$PATH" GITHUB_REPOSITORY=owner/repository GITHUB_REPOSITORY_OWNER=owner \
    GITHUB_SERVER_URL=https://github.example GITHUB_RUN_ID=123 \
    bash "$ROOT/cloud/deploy/github/report.sh" staging "$COMMIT_A" "$1" check https://console.example/build \
    > "$work/out" 2>&1
}

export OPEN_ISSUE=""
expect "a first failure runs" report failed
expect "  and opens the issue, assigned to the owner" called "gh issue create --repo owner/repository --title Cloud deploy failing: staging"
expect "  (assignee and label)" called "--assignee owner --label cloud"
expect "  naming the step that failed" called "Failed at: \`check\`"

export OPEN_ISSUE="7"
expect "a second failure runs" report failed
expect "  and is a comment on the open issue" called "gh issue comment 7 --repo owner/repository"
expect_not "  not a second issue" called "issue create"

expect "a pass with the issue open runs" report passed
expect "  and closes it" called "gh issue close 7 --repo owner/repository"

export OPEN_ISSUE=""
expect "a pass with no issue open runs" report passed
expect_not "  and does nothing" test -s "$CALLS"


# The seconds of an environment's own timeout, of the wait run.sh gives its pipeline, and of the
# production workflow's job.
build_timeout() { sed -n 's/^timeout: \([0-9]*\)s$/\1/p' "$ROOT/cloud/deploy/$1.yaml"; }
pipeline_wait() { sed -n "s/^  $1) readonly PIPELINE_WAIT=\([0-9]*\) ;;$/\1/p" "$ROOT/cloud/deploy/github/run.sh"; }
job_limit() { sed -n 's/^    timeout-minutes: \([0-9]*\)$/\1/p' "$ROOT/.github/workflows/cloud-deploy-production.yml"; }

waits_for() {
  local timeout wait
  timeout="$(build_timeout "$1")"
  wait="$(pipeline_wait "$1")"
  [[ -n "$timeout" && -n "$wait" && "$wait" -eq $((timeout + 600)) ]]
}
expect "staging's workflow waits for its run's whole timeout and ten minutes more" waits_for staging
expect "production's likewise" waits_for production
production_has_an_hour() { [[ "$(build_timeout production)" -ge 3600 ]]; }
expect "  and production's run has an hour, for the switch's first apply (#644)" production_has_an_hour
job_outlasts() {
  local minutes
  minutes="$(job_limit)"
  [[ -n "$minutes" && $((minutes * 60)) -gt $((300 + 900 + 300 + $(pipeline_wait production))) ]]
}
expect "  and its workflow's job outlasts both waits" job_outlasts


production_with_the_switch_on() {
  local settings_server="DATABASE_INSTANCE=inferno-racing-prod:asia-northeast1:main,DATABASE_NAME=inferno,DATABASE_USER=server@inferno-racing-prod.iam,INFERNO_ENVIRONMENT=production"
  local settings_signin="DATABASE_INSTANCE=inferno-racing-prod:asia-northeast1:main,DATABASE_NAME=inferno,DATABASE_USER=signin@inferno-racing-prod.iam,INFERNO_ENVIRONMENT=production,MAIL_KEY_SECRET=projects/inferno-racing-prod/secrets/resend-api-key"
  local settings_master="DATABASE_INSTANCE=inferno-racing-prod:asia-northeast1:main,DATABASE_NAME=inferno,DATABASE_USER=master@inferno-racing-prod.iam,INFERNO_ENVIRONMENT=production,OPERATOR_ACTION_JOB=projects/inferno-racing-prod/locations/asia-northeast1/jobs/operator-action"
  local signin_commands="break-glass make-team operator-action prove-mail support-person"
  local production_steps="fetch order infra resolve guard migrate deploy check traffic commands scheduled hosting settled"
  local steps job command

  switched_on() {
    fresh production
    echo -n "inferno-racing-prod:asia-northeast1:main" > "$work/workspace/run/database"
    echo -n "server=$settings_server signin=$settings_signin master=$settings_master" > "$work/workspace/run/settings"
    echo -n "server signin master" > "$work/workspace/run/services"
    echo -n "server=inferno-racing-prod signin=inferno-racing-prod-auth" > "$work/workspace/run/sites"
    echo -n "$signin_commands" > "$work/workspace/run/commands"
    echo -n "jobs security-ledger" > "$work/workspace/run/scheduled"
    echo -n "master" > "$work/workspace/run/iap"
    export SERVING="$COMMIT_A" SIGNED_IN=',"database":"ok"' ACCOUNT="pipeline@inferno-racing-prod.iam.gserviceaccount.com"
  }

  steps="$(sed -n 's/^  - id: //p' "$ROOT/cloud/deploy/production.yaml" | tr '\n' ' ')"
  expect "switch on: production's run takes its steps, in this order" test "$steps" = "$production_steps "

  switched_on
  for job in guard migrate; do
    expect "switch on: $job runs in production" step "$job"
    expect "  the job in production's project given the image staging ran and its own command" called "run jobs update $job --project=inferno-racing-prod --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=schema/InfernoCloud.Schema.dll,$job"
    expect "  and started there" called "run jobs execute $job --project=inferno-racing-prod --region=asia-northeast1 --async"
    expect "  and it passes because the job's task succeeded" said "$job: execution $job-x7k2p succeeded"
  done

  expect "switch on: deploy runs in production" step deploy
  expect "  the web server, with production's database, its own login and the environment's name" called "run deploy server --project=inferno-racing-prod --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=server/InfernoCloud.Server.dll --no-traffic --tag=candidate --set-cloudsql-instances=inferno-racing-prod:asia-northeast1:main --update-env-vars=$settings_server"
  expect "  the sign-in service, told where production's mail key is kept too" called "run deploy signin --project=inferno-racing-prod --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=signin/InfernoCloud.SignIn.dll --no-traffic --tag=candidate --set-cloudsql-instances=inferno-racing-prod:asia-northeast1:main --update-env-vars=$settings_signin"
  expect "  the master tool, with production's database and its own login" called "run deploy master --project=inferno-racing-prod --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=master/InfernoCloud.Master.dll --no-traffic --tag=candidate --set-cloudsql-instances=inferno-racing-prod:asia-northeast1:main --update-env-vars=$settings_master"

  expect "switch on: check passes when all three revisions answer this commit, signed in to the database" step check
  expect "  the sign-in service answers as itself" said "https://candidate.signin.example/health answers as signin"
  expect "  IAP refuses an unauthenticated request to the master tool" said "master: the refusal is IAP's (401)"
  expect "  the production pipeline signs a token for the master tool's candidate address" called 'claims {"iss":"pipeline@inferno-racing-prod.iam.gserviceaccount.com","sub":"pipeline@inferno-racing-prod.iam.gserviceaccount.com","aud":"https://candidate.master.example/*"'
  expect "  the master tool answers as itself through IAP" said "https://candidate.master.example/health answers as master"
  expect_not "  and moves no traffic itself" called "update-traffic"

  expect "switch on: traffic moves all of it to the checked revisions" step traffic
  expect "  the web server's" called "update-traffic server --project=inferno-racing-prod --region=asia-northeast1 --quiet --to-revisions=server-00007=100"
  expect "  the sign-in service's" called "update-traffic signin --project=inferno-racing-prod --region=asia-northeast1 --quiet --to-revisions=signin-00007=100"
  expect "  the master tool's" called "update-traffic master --project=inferno-racing-prod --region=asia-northeast1 --quiet --to-revisions=master-00007=100"
  expect "  and waits for the master tool to answer this commit through IAP" said "https://master.example/version answers $COMMIT_A"

  expect "switch on: commands runs in production" step commands
  for command in $signin_commands; do
    expect "  giving $command this run's image, in production's project" called "run jobs update $command --project=inferno-racing-prod --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=signin/InfernoCloud.SignIn.dll,$command"
    expect_not "  and leaving $command for the operator to start" called "run jobs execute $command"
  done

  expect "switch on: scheduled runs in production" step scheduled
  expect "  giving the job runner this run's image and its command, in production's project" called "run jobs update jobs --project=inferno-racing-prod --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=jobs/InfernoCloud.Jobs.dll,run"
  expect "  giving the security ledger retry job this run's image, in production" called "run jobs update security-ledger --project=inferno-racing-prod --region=asia-northeast1 --quiet --image=$IMAGE_REF --args=signin/InfernoCloud.SignIn.dll,security-ledger"
  expect_not "  and not starting it" called "run jobs execute jobs"

  expect "switch on: hosting runs in production" step hosting
  expect "  releasing both sites in one release" called "deploy --only hosting:server,hosting:signin --project inferno-racing-prod --non-interactive"
  expect "  each target meaning production's site" called 'firebaserc {"targets":{"inferno-racing-prod":{"hosting":{"server":["inferno-racing-prod"],"signin":["inferno-racing-prod-auth"]}}}}'
  expect "  the sign-in site reaching its own service, signed in" said "https://inferno-racing-prod-auth.web.app reaches signin"
  expect "  and showing its page" said "https://inferno-racing-prod-auth.web.app/ shows the page (<title>Sign in: Inferno Racing</title>)"

  expect_not "switch on: no step asks anything of staging's project" grep --quiet -e "--project=inferno-racing-staging" -e "--project inferno-racing-staging" "$CALLS"
  expect_not "  and nothing tags an image" called "tags add"

  switched_on
  unset SIGNED_IN
  step deploy
  expect_not "switch on: check fails when a revision has not signed in to production's database" step check
  expect_not "  and no service's traffic has moved" called "update-traffic"

  switched_on
  export UNASKED=403
  step deploy
  expect_not "switch on: check fails when the master tool's refusal comes from Cloud Run alone" step check
  expect "  it reports that IAP does not hold the master tool's candidate revision" said "https://candidate.master.example/health is not refused by IAP when asked with no token"
  expect_not "  and no service's traffic has moved" called "update-traffic"
}

production_with_the_switch_on

[[ "$failures" -eq 0 ]] || { echo "$failures failed"; exit 1; }
echo "the steps and the issue script ask for what they should"
