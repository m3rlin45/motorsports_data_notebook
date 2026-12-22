#!/usr/bin/env bash
# Puts the mail key into Secret Manager (#434, slice 5): the owner's step by hand, after making a
# key in Resend with sending access only, restricted to the environment's sending domain
# (cloud/Service/Deployment.cs), and in staging before proving it (infra/bootstrap/prove_mail.sh).
#
#   infra/bootstrap/mail_key.sh staging|production [--check]
#
# Run at a terminal on the owner's machine under the owner's Google login. It reads the key from
# standard input with no echo, never from an argument or a file, and writes it nowhere but to
# gcloud's standard input; it checks the key's form first (re_ and then ASCII letters, digits and
# underscores, at most 256 characters in all, as cloud/SignIn/ResendMail.cs holds it); it adds the
# key as a new version of the secret resend-api-key (whose container OpenTofu declares, with no
# version, infra/modules/platform/sign_in.tf), then disables every version that was enabled before
# the add, and prints nothing of the key. The program reads the latest version at its first send,
# and again when Resend refuses the key it holds, so a new key is taken up with no deploy.
#
# It then lists the versions until the one added is shown as the latest and the only one enabled,
# a few times at most. --check makes that check alone, at any time: it asks for no key, changes
# nothing, and reads the versions' numbers and states, never what they hold.
#
# In production the key can be put in ahead of production's switch: the secret's container is
# there with the switch off (`mail_key` in infra/envs/production/main.tf), from the first release
# that applies it; before that the versions cannot be listed and nothing is added. Nothing reads
# production's key, and nothing can prove it, until the switch is turned on: the sign-in service's
# grant on the secret, where a program is told it is, and the proof all come with the switch
# (prove_mail.sh refuses production until then).

set -euo pipefail

readonly SECRET="resend-api-key"
readonly LONGEST=256
readonly LOOKS=6
readonly SECONDS_BETWEEN=5

usage() {
  sed -n '6p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -eq 1 || ( $# -eq 2 && "$2" == "--check" ) ]] || usage
case "$1" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production) readonly PROJECT_ID="inferno-racing-prod" ;;
  *) usage ;;
esac
readonly CHECK="infra/bootstrap/mail_key.sh $1 --check"

# Sets latest and enabled from the versions' numbers and states. gcloud prints a state in capitals
# or not. It fails on any line it cannot read, so that is never taken for no version enabled.
read_versions() {
  local listed version state rest
  latest=""
  enabled=""
  if ! listed="$(gcloud secrets versions list "$SECRET" --project="$PROJECT_ID" --format='value(name.basename(),state)')"; then
    problem="its versions could not be listed"
    return 1
  fi
  while read -r version state rest; do
    [[ -n "$version" ]] || continue
    state="${state,,}"
    if [[ ! "$version" =~ ^[0-9]+$ || ! "$state" =~ ^(enabled|disabled|destroyed)$ || -n "$rest" ]]; then
      problem="the list of its versions could not be read: ${listed}"
      return 1
    fi
    if [[ "$version" -gt "${latest:-0}" ]]; then latest="$version"; fi
    if [[ "$state" == enabled ]]; then enabled="${enabled:+$enabled }$version"; fi
  done <<< "$listed"
  problem="the latest version is not the only one enabled (latest: ${latest:-none}; enabled: ${enabled:-none})"
}

if [[ $# -eq 2 ]]; then
  if ! read_versions || [[ -z "$latest" || "$enabled" != "$latest" ]]; then
    echo "${PROJECT_ID}: ${SECRET}: ${problem}." >&2
    exit 1
  fi
  echo "${PROJECT_ID}: ${SECRET}: version ${latest} is the latest and the only one enabled."
  exit 0
fi

key=""
if [[ -t 0 ]]; then
  printf 'The Resend key for %s (sending access only, restricted to its sending domain; it is not shown): ' "$1" >&2
  IFS= read -r -s key || true
  echo >&2
else
  IFS= read -r key || true
fi

if [[ ! "$key" =~ ^re_[A-Za-z0-9_]+$ || ${#key} -gt $LONGEST ]]; then
  echo "refused: what was given is not of the form a Resend key has (re_ and then ASCII letters, digits and underscores, at most ${LONGEST} characters). Nothing is asked." >&2
  exit 1
fi

# The versions enabled before the add: these, and never the one added, are disabled after it.
if ! read_versions; then
  echo "${PROJECT_ID}: ${SECRET}: ${problem}. Nothing was added." >&2
  exit 1
fi
before="$enabled"

if ! added="$(printf '%s' "$key" | gcloud secrets versions add "$SECRET" --project="$PROJECT_ID" --data-file=- --quiet --format='value(name.basename())')"; then
  unset key
  echo "${PROJECT_ID}: ${SECRET}: the key was not added; nothing was disabled." >&2
  exit 1
fi
unset key

# Ends the run once the key is in: it must not be put in again to find out how it went.
stop_after_add() {
  echo "${PROJECT_ID}: ${SECRET}: $1" >&2
  echo "The key was added${added:+ as version $added}: do not upload it again. Check it, which changes nothing: ${CHECK}" >&2
  echo "It should name ${added:+version $added, }the version just added. Disable any other version still enabled by hand." >&2
  exit 1
}

if [[ ! "$added" =~ ^[0-9]+$ ]]; then
  added=""
  stop_after_add "the number of the version added could not be read; nothing was disabled."
fi
echo "${PROJECT_ID}: ${SECRET}: the key was added as version ${added}."

for version in $before; do
  if ! gcloud secrets versions disable "$version" --secret="$SECRET" --project="$PROJECT_ID" --quiet > /dev/null 2>&1; then
    stop_after_add "version ${version}, enabled before, could not be disabled."
  fi
  echo "${PROJECT_ID}: ${SECRET}: disabled version ${version}, enabled before."
done

# A listing can lag behind the add and the disables.
for ((look = 1; ; look++)); do
  if read_versions && [[ "$latest" == "$added" && "$enabled" == "$added" ]]; then
    break
  fi
  if [[ "$look" -ge "$LOOKS" ]]; then
    stop_after_add "not confirmed after ${LOOKS} looks: ${problem}."
  fi
  echo "${PROJECT_ID}: ${SECRET}: not confirmed yet; looking again in ${SECONDS_BETWEEN} s." >&2
  sleep "$SECONDS_BETWEEN"
done

case "$1" in
  staging) echo "${PROJECT_ID}: ${SECRET}: version ${added} is the one enabled. Prove it: infra/bootstrap/prove_mail.sh staging ADDRESS" ;;
  production) echo "${PROJECT_ID}: ${SECRET}: version ${added} is the one enabled. Nothing reads it until production's switch is turned on, and its proof waits for the switch." ;;
esac
