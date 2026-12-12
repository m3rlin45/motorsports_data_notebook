#!/usr/bin/env bash
# Puts the mail key into Secret Manager (#434, slice 5): the owner's step by hand, after making a
# key in Resend with sending access only, restricted to the environment's sending domain
# (cloud/Service/Deployment.cs), and in staging before proving it (infra/bootstrap/prove_mail.sh).
#
#   infra/bootstrap/mail_key.sh staging|production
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
# In production the key can be put in ahead of production's switch: the secret's container is
# there with the switch off (`mail_key` in infra/envs/production/main.tf), from the first release
# that applies it; before that the versions cannot be listed and nothing is added. Nothing reads
# production's key, and nothing can prove it, until the switch is turned on: the sign-in service's
# grant on the secret, where a program is told it is, and the proof all come with the switch
# (prove_mail.sh refuses production until then).

set -euo pipefail

readonly SECRET="resend-api-key"
# The longest key taken, as cloud/SignIn/ResendMail.cs takes it.
readonly LONGEST=256

usage() {
  sed -n '6p' "$0" | sed 's/^# \{0,1\}//'
  exit 2
}

[[ $# -eq 1 ]] || usage
case "$1" in
  staging) readonly PROJECT_ID="inferno-racing-staging" ;;
  production) readonly PROJECT_ID="inferno-racing-prod" ;;
  *) usage ;;
esac

# The key, from standard input with no echo where it is a terminal (a pipe is read as it is). The
# prompt goes to the error stream, so that nothing of this reaches the output.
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
if ! listed="$(gcloud secrets versions list "$SECRET" --project="$PROJECT_ID" --format='value(name.basename(),state)' 2>&1)"; then
  echo "${PROJECT_ID}: ${SECRET}: its versions could not be listed; nothing was added:" >&2
  printf '%s\n' "$listed" >&2
  exit 1
fi
before="$(awk -F'\t' '$2 == "ENABLED" { print $1 }' <<< "$listed")"

# printf is the shell's own, so the key is in no process's arguments; gcloud reads it from its
# standard input (--data-file=-), with no line end after it.
if ! said="$(printf '%s' "$key" | gcloud secrets versions add "$SECRET" --project="$PROJECT_ID" --data-file=- --quiet 2>&1)"; then
  unset key
  echo "${PROJECT_ID}: ${SECRET}: the key was not added; nothing was disabled:" >&2
  printf '%s\n' "$said" >&2
  exit 1
fi
unset key
echo "${PROJECT_ID}: ${SECRET}: the key was added as a new version."

for version in $before; do
  if ! gcloud secrets versions disable "$version" --secret="$SECRET" --project="$PROJECT_ID" --quiet > /dev/null 2>&1; then
    echo "${PROJECT_ID}: ${SECRET}: version ${version}, enabled before, could not be disabled: disable it by hand." >&2
    exit 1
  fi
  echo "${PROJECT_ID}: ${SECRET}: disabled version ${version}, enabled before."
done

# What is enabled now must be one version, not one of those before.
now="$(gcloud secrets versions list "$SECRET" --project="$PROJECT_ID" --format='value(name.basename(),state)' | awk -F'\t' '$2 == "ENABLED" { print $1 }')"
if [[ "$(wc -l <<< "$now")" -ne 1 || -z "$now" ]] || grep --quiet --line-regexp --fixed-strings -- "$now" <<< "$before"; then
  echo "${PROJECT_ID}: ${SECRET}: the enabled versions are not the one added alone (enabled: $(echo "$now" | tr '\n' ' ')): look at it in the console." >&2
  exit 1
fi
case "$1" in
  staging) echo "${PROJECT_ID}: ${SECRET}: version ${now} is the one enabled. Prove it: infra/bootstrap/prove_mail.sh staging ADDRESS" ;;
  production) echo "${PROJECT_ID}: ${SECRET}: version ${now} is the one enabled. Nothing reads it until production's switch is turned on, and its proof waits for the switch." ;;
esac
