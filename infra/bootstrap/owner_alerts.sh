#!/usr/bin/env bash
# Makes, checks or removes the owner's mail for the job runner's alerts (#433, ruling 111). Run from
# the operator's machine under the owner's Google login:
#
#   infra/bootstrap/owner_alerts.sh make   staging|production
#   infra/bootstrap/owner_alerts.sh check  staging|production
#   infra/bootstrap/owner_alerts.sh remove staging|production
#
# The alerts are declared in OpenTofu with no channel (infra/modules/platform/runner_alert.tf); the
# channel is an email channel of Cloud Monitoring, "The owner", that this script makes and adds to
# them. The owner's address is asked for, sent to Google in a file only this user can read (never
# on a command line), and written nowhere else: this script never prints it, and the repository,
# the plan and the state never hold it. The alerts and the channel are found by the label
# mails=owner.
#
# "make" asks for the address and makes the channel, or, when there is one, puts the new address
# in it: run again, with the same address or another, it makes no second channel. It then adds the
# channel to each alert that does not have it, leaving any other channel an alert has.
# "check" fails, loudly, when an alert is missing, mails no one or lacks the channel, when the
# channel is off or unverified, and when the job has not finished within the absence alert's
# window; it says when the job last finished. "remove" deletes the channel, and with it the
# address, from Google Cloud and from every alert; check then fails until make is run again.

set -euo pipefail

readonly REGION="asia-northeast1"
readonly JOB="jobs"
readonly FAILED="The job runner failed"
readonly ABSENT="The job runner has not run"
readonly CHANNEL_NAME="The owner"
# The absence alert's window (runner_alert.tf), in seconds.
readonly WINDOW=12600

usage() {
  sed -n '2,7p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -eq 2 ]] || usage
readonly ACTION="$1" ENVIRONMENT="$2"

case "$ENVIRONMENT" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production) readonly PROJECT_ID="inferno-racing-prod" ;;
  *) usage ;;
esac

ADDRESS=""
# A text with the address taken out, so that what a tool said can be shown.
masked() {
  local text="$1"
  if [[ -n "$ADDRESS" ]]; then
    text="${text//"$ADDRESS"/the owner\'s address}"
  fi
  printf '%s\n' "$text"
}

# Runs gcloud and prints what it printed on stdout; what it says on stderr is shown only if it
# fails, and then without the address.
said=""
run_gcloud() {
  local errors status=0 out
  errors="$(mktemp)"
  out="$(gcloud "$@" 2> "$errors")" || status=$?
  if [[ $status -ne 0 ]]; then
    masked "$(cat "$errors")" >&2
    rm -f "$errors"
    return "$status"
  fi
  rm -f "$errors"
  said="$out"
}

FAILURES=0
loud() {
  printf '*** %s ***\n' "$1" >&2
  FAILURES=$((FAILURES + 1))
}

# The job runner's alerts, those labelled mails=owner: "NAME<tab>DISPLAY NAME<tab>CHANNELS" a line,
# the channels joined by ",". Every alert is listed and chosen here, by its label, rather than by a
# filter of gcloud's. Fields are read between "|", which no name holds: a tab would let an empty
# field vanish.
policies() {
  local policy label display channels
  run_gcloud beta monitoring policies list --project="$PROJECT_ID" \
    --format='value[separator="|"](name,userLabels.mails,displayName,notificationChannels.list())' || exit 1
  while IFS='|' read -r policy label display channels; do
    if [[ -n "$policy" && "$label" == owner ]]; then
      printf '%s\t%s\t%s\n' "$policy" "$display" "$channels"
    fi
  done <<< "$said"
}

# The owner's channel's name, or nothing: the email channel labelled mails=owner, chosen here from
# every channel. More than one stops the script.
channel() {
  local found="" name type label
  run_gcloud beta monitoring channels list --project="$PROJECT_ID" \
    --format='value[separator="|"](name,type,userLabels.mails)' || exit 1
  while IFS='|' read -r name type label; do
    if [[ -n "$name" && "$type" == email && "$label" == owner ]]; then
      found+="$name"$'\n'
    fi
  done <<< "$said"
  found="${found%$'\n'}"
  if [[ $(grep -c . <<< "$found") -gt 1 ]]; then
    echo "${PROJECT_ID}: more than one owner's channel (label mails=owner); delete all but one in the console:" >&2
    printf '%s\n' "$found" >&2
    exit 1
  fi
  printf '%s' "$found"
}

# Stops unless both alerts are there: with the switch off (production today) or before the first
# apply there is nothing to mail about.
both_alerts() {
  local display failed="" absent=""
  while IFS=$'\t' read -r _ display _; do
    [[ "$display" == "$FAILED" ]] && failed="yes"
    [[ "$display" == "$ABSENT" ]] && absent="yes"
  done <<< "$1"
  [[ -n "$failed" && -n "$absent" ]]
}

case "$ACTION" in
  make)
    list="$(policies)"
    if ! both_alerts "$list"; then
      echo "${PROJECT_ID}: the job runner's alerts are not there (the switch is off, or OpenTofu has not been applied): nothing is made" >&2
      exit 1
    fi
    existing="$(channel)"

    read -r -p "The owner's address (sent to Google and written nowhere else): " ADDRESS
    # An address of these characters alone, which also keeps the file below plain JSON.
    if [[ ! "$ADDRESS" =~ ^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}$ ]]; then
      ADDRESS=""
      echo "that is not an address of the form name@domain: nothing is made" >&2
      exit 1
    fi

    umask 077
    content="$(mktemp)"
    trap 'rm -f "$content"' EXIT
    if [[ -z "$existing" ]]; then
      printf '{"type": "email", "displayName": "%s", "description": "Mail to the owner from the job runner'"'"'s alerts (infra/bootstrap/owner_alerts.sh)", "labels": {"email_address": "%s"}, "userLabels": {"mails": "owner"}, "enabled": true}\n' \
        "$CHANNEL_NAME" "$ADDRESS" > "$content"
      run_gcloud beta monitoring channels create --project="$PROJECT_ID" \
        --channel-content-from-file="$content" --format='value(name)'
      name="$said"
      echo "${PROJECT_ID}: the owner's channel is made"
    else
      printf '{"labels": {"email_address": "%s"}, "enabled": true}\n' "$ADDRESS" > "$content"
      run_gcloud beta monitoring channels update "$existing" --project="$PROJECT_ID" \
        --channel-content-from-file="$content" --fields=labels,enabled --format='value(name)'
      name="$existing"
      echo "${PROJECT_ID}: the owner's channel was there; it has the address just given"
    fi
    rm -f "$content"

    while IFS=$'\t' read -r policy display channels; do
      [[ -n "$policy" ]] || continue
      if [[ ",$channels," == *",$name,"* ]]; then
        echo "${PROJECT_ID}: \"$display\" mails the owner already"
      else
        run_gcloud beta monitoring policies update "$policy" --project="$PROJECT_ID" \
          --add-notification-channels="$name" --format='value(name)'
        echo "${PROJECT_ID}: \"$display\" now mails the owner"
      fi
    done <<< "$list"

    run_gcloud beta monitoring channels describe "$name" --project="$PROJECT_ID" \
      --format='value(verificationStatus)'
    status="$said"
    cat << EOF

What the owner will see: nothing now. An email channel of Cloud Monitoring needs no verification
(this one's verification status: ${status:-none, which is "not needed"}): Google sends no mail to
confirm the address and there is nothing to click. The first mail comes when an alert opens, from
alerting-noreply@google.com; an address that is a group's must let the group take mail from it.

Adding the channel changed both alerts, and an alert on absence sees nothing until the job has
finished once after a change: run "$0 check $ENVIRONMENT" after the next hour's run, and after
any apply that changes infra/modules/platform/runner_alert.tf.
To take the address out of Google Cloud: $0 remove $ENVIRONMENT
EOF
    ;;

  check)
    list="$(policies)"
    if ! both_alerts "$list"; then
      loud "${PROJECT_ID}: the job runner's alerts \"$FAILED\" and \"$ABSENT\" are not both there"
    fi
    name="$(channel)"
    if [[ -z "$name" ]]; then
      loud "${PROJECT_ID}: there is no owner's channel: the alerts mail no one (run make)"
    else
      run_gcloud beta monitoring channels describe "$name" --project="$PROJECT_ID" \
        --format='value(enabled,verificationStatus)'
      IFS=$'\t' read -r enabled verification <<< "$said"
      if [[ "${enabled,,}" != "true" ]]; then
        loud "${PROJECT_ID}: the owner's channel is turned off: the alerts mail no one"
      fi
      if [[ "$verification" == "UNVERIFIED" ]]; then
        loud "${PROJECT_ID}: the owner's channel is unverified, and Google sends nothing to it"
      fi
    fi
    while IFS=$'\t' read -r policy display channels; do
      [[ -n "$policy" ]] || continue
      if [[ -z "$channels" ]]; then
        loud "${PROJECT_ID}: \"$display\" MAILS NO ONE: it carries no channel (run make)"
      elif [[ -n "$name" && ",$channels," != *",$name,"* ]]; then
        loud "${PROJECT_ID}: \"$display\" does not mail the owner: the owner's channel is not on it (run make)"
      else
        echo "${PROJECT_ID}: \"$display\" mails the owner"
      fi
    done <<< "$list"

    # When the job last finished, which the absence alert cannot see before it has once (README).
    if run_gcloud run jobs executions list --job="$JOB" --region="$REGION" --project="$PROJECT_ID" \
      --limit=50 --format='value(status.completionTime,status.failedCount.yesno(yes=failed,no=succeeded))'; then
      last="$(grep -v $'^\t' <<< "$said" | grep . | sort -r | head -n 1 || true)"
      if [[ -z "$last" ]]; then
        loud "${PROJECT_ID}: the job has never finished: the absence alert cannot open until it has once"
      else
        IFS=$'\t' read -r finished result <<< "$last"
        echo "${PROJECT_ID}: the job last finished at $finished, and $result"
        age=$(($(date -u +%s) - $(date -u -d "$finished" +%s)))
        if [[ $age -gt $WINDOW ]]; then
          loud "${PROJECT_ID}: the job has not finished for $((age / 60)) minutes: \"$ABSENT\" should be open"
        fi
      fi
    else
      loud "${PROJECT_ID}: the job's executions could not be read"
    fi

    if [[ $FAILURES -gt 0 ]]; then
      echo "${PROJECT_ID}: CHECK FAILED ($FAILURES)" >&2
      exit 1
    fi
    echo "${PROJECT_ID}: both alerts mail the owner"
    ;;

  remove)
    name="$(channel)"
    if [[ -z "$name" ]]; then
      echo "${PROJECT_ID}: there is no owner's channel"
      exit 0
    fi
    # --force takes the channel off every alert that has it.
    run_gcloud beta monitoring channels delete "$name" --project="$PROJECT_ID" --force --quiet
    echo "${PROJECT_ID}: the owner's channel, and its address, are deleted; the alerts mail no one until make is run again"
    ;;

  *) usage ;;
esac
