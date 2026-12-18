#!/usr/bin/env bash
# Tests owner_alerts.sh against a stand-in for gcloud: what it asks of Cloud Monitoring and Cloud
# Run, that the owner's address goes to Google in a file only the user can read and is never
# printed or put on a command line, that a second run makes no second channel, and that check
# fails loudly on each thing that would keep a mail from the owner. A stand-in proves what the
# script asks for, not that Google then does it, nor that a mail arrives.
#
#   infra/bootstrap/owner_alerts_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly ADDRESS="owner@example.com"
readonly OTHER_ADDRESS="someone.else@example.org"
readonly FAILED_POLICY="projects/p/alertPolicies/1"
readonly ABSENT_POLICY="projects/p/alertPolicies/2"
readonly CHANNEL="projects/p/notificationChannels/7"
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

# The commands the script and the stand-in need, and nothing else.
mkdir -p "$work/system" "$work/bin" "$work/state"
for tool in bash cat date grep head mktemp mv python3 rm sed sort; do
  ln -s "$(command -v "$tool")" "$work/system/$tool"
done

# gcloud, over the files of $STATE, each a line a thing, its fields between "|" as the script's
# formats ask: policies (name, label mails, display name, channels joined by ","), channels (name,
# type, label mails),
# executions (completion time and "failed" or "succeeded", as the script's format gives them; a
# running execution has no completion time). A create or update keeps a copy of the file it was given in
# content, its mode in content-mode and its path in content-path; a create fails, saying the
# address back as an error of Google's might, when $FAILS is "create". describe answers $ENABLED
# and $VERIFICATION.
cat > "$work/bin/gcloud" << 'STUB'
#!/usr/bin/env bash
echo "gcloud $*" >> "$CALLS"
file=""
for argument in "$@"; do
  if [[ "$argument" == --channel-content-from-file=* ]]; then
    file="${argument#*=}"
  fi
done
if [[ -n "$file" ]]; then
  cat "$file" > "$STATE/content"
  python3 -c 'import os, sys; print(oct(os.stat(sys.argv[1]).st_mode & 0o777))' "$file" > "$STATE/content-mode"
  echo "$file" > "$STATE/content-path"
fi
case "$1 $2 $3 $4" in
  "beta monitoring policies list")
    cat "$STATE/policies"
    ;;
  "beta monitoring policies update")
    added=""
    for argument in "$@"; do
      if [[ "$argument" == --add-notification-channels=* ]]; then
        added="${argument#*=}"
      fi
    done
    while IFS='|' read -r name label display channels; do
      if [[ "$name" == "$5" ]]; then
        channels="${channels:+$channels,}$added"
      fi
      printf '%s|%s|%s|%s\n' "$name" "$label" "$display" "$channels"
    done < "$STATE/policies" > "$STATE/policies.new"
    mv "$STATE/policies.new" "$STATE/policies"
    echo "$5"
    ;;
  "beta monitoring channels list") cat "$STATE/channels" ;;
  "beta monitoring channels create")
    if [[ "${FAILS:-}" == create ]]; then
      echo "ERROR: (gcloud.beta.monitoring.channels.create) INVALID_ARGUMENT: $(grep -o '[A-Za-z0-9._%+-]*@[A-Za-z0-9.-]*' "$STATE/content")" >&2
      exit 1
    fi
    echo "projects/p/notificationChannels/7|email|owner" >> "$STATE/channels"
    echo "projects/p/notificationChannels/7"
    ;;
  "beta monitoring channels update") echo "$5" ;;
  "beta monitoring channels describe")
    if [[ "$*" == *enabled* ]]; then
      printf '%s\t%s\n' "${ENABLED:-True}" "${VERIFICATION:-}"
    else
      printf '%s\n' "${VERIFICATION:-}"
    fi
    ;;
  "beta monitoring channels delete")
    grep -v -F -- "$5|" "$STATE/channels" > "$STATE/channels.new" || true
    mv "$STATE/channels.new" "$STATE/channels"
    while IFS='|' read -r name label display channels; do
      kept=""
      IFS=, read -r -a each <<< "$channels"
      for channel in "${each[@]}"; do
        [[ "$channel" == "$5" ]] || kept="${kept:+$kept,}$channel"
      done
      printf '%s|%s|%s|%s\n' "$name" "$label" "$display" "$kept"
    done < "$STATE/policies" > "$STATE/policies.new"
    mv "$STATE/policies.new" "$STATE/policies"
    ;;
  "run jobs executions list") cat "$STATE/executions" ;;
  *)
    echo "stand-in gcloud: not expected: $*" >&2
    exit 1
    ;;
esac
STUB
chmod +x "$work/bin/"*

# A time N hours ago, as Cloud Run writes a completion time.
ago() { date -u -d "-$1 hours" +%Y-%m-%dT%H:%M:%S.123456Z; }

# A project with both alerts, with the channels given ("" for none), and no owner's channel; the
# job last finished an hour ago ($last_finish), and an execution is running. Beside them, an alert
# and two channels that are not the script's: the off switch's, with its Pub/Sub channel, and an
# email channel with no label.
last_finish=""
readonly OTHERS_POLICY="projects/p/alertPolicies/9|||projects/p/notificationChannels/5"
readonly OTHERS_CHANNELS=$'projects/p/notificationChannels/5|pubsub|\nprojects/p/notificationChannels/6|email|'
fresh() {
  printf '%s|owner|The job runner failed|%s\n%s\n%s|owner|The job runner has not run|%s\n' \
    "$FAILED_POLICY" "${1:-}" "$OTHERS_POLICY" "$ABSENT_POLICY" "${2:-}" > "$work/state/policies"
  printf '%s\n' "$OTHERS_CHANNELS" > "$work/state/channels"
  last_finish="$(ago 1)"
  printf '%s\tsucceeded\n\tsucceeded\n%s\tsucceeded\n' "$(ago 2)" "$last_finish" > "$work/state/executions"
  rm -f "$work/state/content" "$work/state/content-mode" "$work/state/content-path"
}

# run ACTION ENVIRONMENT [INPUT]: the script, the input on its stdin, what it printed in $work/out.
run() {
  : > "$work/calls"
  local status=0
  printf '%s\n' "${3:-}" | CALLS="$work/calls" STATE="$work/state" PATH="$work/bin:$work/system" \
    "$HERE/owner_alerts.sh" "$1" "$2" > "$work/out" 2>&1 || status=$?
  return "$status"
}
# fails ...: run fails.
fails() { ! run "$@"; }

called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
holds() { grep --quiet --fixed-strings -- "$2" "$1"; }
not() { ! "$@"; }
count() { grep -c --fixed-strings -- "$1" "$work/calls" || true; }
channels() { grep -c -F '|email|owner' "$work/state/channels" || true; }
# Neither what it printed nor any command line holds the address.
unseen() { not grep --quiet --fixed-strings -- "$1" "$work/out" "$work/calls"; }
# The file the address was sent in was the user's alone, and is gone.
content_gone() { [[ "$(cat "$work/state/content-mode")" == 0o600 && ! -e "$(cat "$work/state/content-path")" ]]; }
owner_channel() { echo "$CHANNEL|email|owner" >> "$work/state/channels"; }

# --- make ---------------------------------------------------------------------------------------

fresh
expect "make makes the owner's channel" run make staging "$ADDRESS"
made_from_a_file() { [[ $(channels) -eq 1 ]] && called "beta monitoring channels create --project=inferno-racing-staging --channel-content-from-file="; }
expect "  one channel, from a file" made_from_a_file
expect "  the address goes to Google in the file" holds "$work/state/content" "\"email_address\": \"$ADDRESS\""
labelled_email() { holds "$work/state/content" '"userLabels": {"mails": "owner"}' && holds "$work/state/content" '"type": "email"'; }
expect "  as an email channel labelled for the script" labelled_email
expect "  the file was the user's alone, and is removed" content_gone
expect "  the address is neither printed nor on a command line" unseen "$ADDRESS"
both_given() {
  called "beta monitoring policies update $FAILED_POLICY --project=inferno-racing-staging --add-notification-channels=$CHANNEL" \
    && called "beta monitoring policies update $ABSENT_POLICY --project=inferno-racing-staging --add-notification-channels=$CHANNEL" \
    && not called "set-notification-channels"
}
expect "  each alert is given the channel, added to what it has" both_given
tells_the_owner() { said "needs no verification" && said "alerting-noreply@google.com" && said "owner_alerts.sh remove staging"; }
expect "  it says what the owner will see, and how to take the address out" tells_the_owner
others_untouched() {
  holds "$work/state/policies" "$OTHERS_POLICY" && not called "alertPolicies/9" && not called "notificationChannels/6"
}
expect "  an alert or an email channel without the label is not the script's" others_untouched

expect "make again, with another address, passes" run make staging "$OTHER_ADDRESS"
no_second() { [[ $(channels) -eq 1 && $(count "channels create") -eq 0 ]]; }
expect "  and makes no second channel" no_second
new_address() {
  called "beta monitoring channels update $CHANNEL --project=inferno-racing-staging --channel-content-from-file=" \
    && called "--fields=labels,enabled" && holds "$work/state/content" "\"email_address\": \"$OTHER_ADDRESS\""
}
expect "  the one channel is given the new address, and only that and its state" new_address
expect "  in a file that was the user's alone, and is removed" content_gone
no_alert_changed() { [[ $(count "policies update") -eq 0 ]]; }
expect "  no alert is changed: both have the channel already" no_alert_changed
expect "  neither address is printed or on a command line" unseen "$ADDRESS"
expect "  ... nor the other" unseen "$OTHER_ADDRESS"

fresh "projects/p/notificationChannels/3"
expect "make with a channel an alert had by hand passes" run make staging "$ADDRESS"
expect "  and keeps that channel beside the owner's" \
  holds "$work/state/policies" "$FAILED_POLICY|owner|The job runner failed|projects/p/notificationChannels/3,$CHANNEL"

fresh
: > "$work/state/policies"
expect "make without the alerts (the switch off) fails" fails make production "$ADDRESS"
asked_nothing() { said "the job runner's alerts are not there" && not said "address (sent" && [[ $(count "gcloud") -eq 1 ]]; }
expect "  before asking for the address, having asked Google for the list alone" asked_nothing

fresh
printf '%s|email|owner\n%s|email|owner\n' "$CHANNEL" "projects/p/notificationChannels/8" >> "$work/state/channels"
expect "make with two owner's channels fails" fails make staging "$ADDRESS"
changed_nothing() {
  said "more than one owner's channel" \
    && [[ $(count "channels create") -eq 0 && $(count "channels update") -eq 0 && $(count "policies update") -eq 0 ]]
}
expect "  and makes or changes nothing" changed_nothing

fresh
expect "make refuses what is not an address" fails make staging 'owner"@example.com'
sent_nothing() { [[ $(count "channels create") -eq 0 && ! -e "$work/state/content" ]]; }
expect "  and sends nothing" sent_nothing

fresh
create_fails() { FAILS=create fails make staging "$ADDRESS"; }
expect "a create that fails fails make" create_fails
masked_error() { said "INVALID_ARGUMENT: the owner's address" && unseen "$ADDRESS" && content_gone; }
expect "  and what Google said is shown without the address" masked_error

# --- check --------------------------------------------------------------------------------------

fresh "$CHANNEL" "$CHANNEL"
owner_channel
expect "check passes when both alerts mail the owner's channel" run check staging
says_last_finish() { said "the job last finished at $last_finish, and succeeded" && said "both alerts mail the owner"; }
expect "  and says when the job last finished, a running execution left out" says_last_finish

fresh "$CHANNEL" ""
owner_channel
expect "check fails when an alert carries no channel" fails check staging
expect "  loudly, naming it" said '*** inferno-racing-staging: "The job runner has not run" MAILS NO ONE: it carries no channel (run make) ***'

fresh "$CHANNEL" "projects/p/notificationChannels/3"
owner_channel
expect "check fails when an alert lacks the owner's channel" fails check staging
expect "  loudly" said '"The job runner has not run" does not mail the owner'

fresh "$CHANNEL" "$CHANNEL"
expect "check fails when there is no owner's channel" fails check staging
expect "  loudly" said "there is no owner's channel: the alerts mail no one"

fresh "$CHANNEL" "$CHANNEL"
owner_channel
turned_off() { ENABLED=False fails check staging; }
expect "check fails when the channel is turned off" turned_off
expect "  loudly" said "the owner's channel is turned off"
unverified() { VERIFICATION=UNVERIFIED fails check staging; }
expect "check fails when the channel is unverified" unverified
expect "  loudly" said "the owner's channel is unverified"

fresh "$CHANNEL" "$CHANNEL"
owner_channel
printf '\tsucceeded\n' > "$work/state/executions"
expect "check fails when the job has never finished" fails check staging
expect "  and says the absence alert cannot see it" said "the job has never finished: the absence alert cannot open until it has once"

fresh "$CHANNEL" "$CHANNEL"
owner_channel
printf '%s\tfailed\n' "$(ago 5)" > "$work/state/executions"
expect "check fails when the job last finished longer ago than the absence alert's window" fails check staging
says_late() { said ", and failed" && said "should be open"; }
expect "  and says so, and how it ended" says_late

fresh
: > "$work/state/policies"
expect "check fails without the alerts (the switch off)" fails check production
expect "  loudly" said "are not both there"

# --- remove -------------------------------------------------------------------------------------

fresh "$CHANNEL" "$CHANNEL"
owner_channel
expect "remove deletes the owner's channel" run remove staging
deleted() { called "beta monitoring channels delete $CHANNEL --project=inferno-racing-staging --force --quiet" && [[ $(channels) -eq 0 ]]; }
expect "  by its name, forced off every alert" deleted
expect "  after which check fails" fails check staging
expect "remove with no channel passes" run remove staging
deleted_nothing() { said "there is no owner's channel" && not called "channels delete"; }
expect "  and deletes nothing" deleted_nothing

expect "an unknown environment is refused" fails check desks
expect "an unknown action is refused" fails send staging

# --- OpenTofu neither holds nor reads the channel ---------------------------------------------------

ROOT="$(cd "$HERE/../.." && pwd)"
readonly ROOT
: > "$work/out"

# ignores_channels FILE: every alert declared in the file ignores its channels, and there are two.
ignores_channels() {
  local line in_policy="" policies=0 ignoring=0
  while IFS= read -r line; do
    if [[ "$line" =~ ^resource\ \"google_monitoring_alert_policy\" ]]; then
      policies=$((policies + 1))
      in_policy="yes"
    elif [[ "$line" =~ ^(resource|data|locals|module|output|variable) ]]; then
      in_policy=""
    elif [[ -n "$in_policy" && "$line" =~ ^[[:space:]]*ignore_changes[[:space:]]*=[[:space:]]*\[notification_channels\] ]]; then
      ignoring=$((ignoring + 1))
    fi
  done < "$1"
  [[ $policies -eq 2 && $ignoring -eq $policies ]]
}

# reads_a_channel FOLDER: an OpenTofu file under it reads a notification channel, whose address a
# data source would copy into the state.
reads_a_channel() {
  grep --recursive --quiet --extended-regexp --include='*.tf' --include='*.tftest.hcl' --exclude-dir=.terraform -- \
    '^[[:space:]]*(data|ephemeral)[[:space:]]+"google_monitoring_notification_channel"' "$1"
}

expect "both of the job runner's alerts ignore their channels" ignores_channels "$ROOT/infra/modules/platform/runner_alert.tf"
mkdir -p "$work/planted"
sed '0,/ignore_changes = \[notification_channels\]/s//ignore_changes = [documentation]/' \
  "$ROOT/infra/modules/platform/runner_alert.tf" > "$work/planted/runner_alert.tf"
expect "  one that does not is found" not ignores_channels "$work/planted/runner_alert.tf"
expect "no OpenTofu file reads a notification channel" not reads_a_channel "$ROOT/infra"
for planted in \
  'data "google_monitoring_notification_channel" "owner" {' \
  '  data "google_monitoring_notification_channel" "owner" {'; do
  printf '# a file\n%s\n}\n' "$planted" > "$work/planted/main.tf"
  expect "  a planted one is found: ${planted}" reads_a_channel "$work/planted"
done

if [[ $failures -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
