#!/bin/sh
# The owner sets up an email channel in the staging vault before the first apply.
# Keep the address out of the build log, OpenTofu plan and state. Only the opaque
# channel resource name is passed to the vault apply and the second plan.
. cloud/deploy/steps/lib.sh

if [ "$ENVIRONMENT" != staging ]; then
  echo "the vault-channel step is only for staging" >&2
  exit 1
fi

rm -f "$RUN_DIR/vault-channel"
project=inferno-racing-staging-vault
number="$(gcloud projects describe "$project" --format='value(projectNumber)')"
case "$number" in
  ""|*[!0-9]*)
    echo "could not determine the staging vault's project number" >&2
    exit 1
    ;;
esac
channels="$(gcloud beta monitoring channels list --project="$project" \
  --format='value[separator="|"](name,type,displayName,enabled,verificationStatus)')"

# Email channels can have an unspecified verification status when verification is
# unnecessary. An explicitly unverified or disabled channel must never be used.
# OpenTofu checks the resource name after normalizing the project number here.
if ! channel="$(printf '%s\n' "$channels" | awk -F '|' -v project="$project" -v number="$number" '
  $2 == "email" && $3 == "Vault owner" {
    count++
    if (NF == 5 && tolower($4) == "true" && ($5 == "VERIFIED" || $5 == "VERIFICATION_STATUS_UNSPECIFIED" || $5 == "") &&
        (index($1, "projects/" project "/") == 1 || index($1, "projects/" number "/") == 1)) {
      name = $1
      sub("^projects/" number "/", "projects/" project "/", name)
    }
  }
  END { if (count != 1 || name == "") exit 1; print name }
')"; then
  echo "the staging vault needs exactly one enabled email channel named Vault owner, with verification if required" >&2
  exit 1
fi

printf '%s\n' "$channel" > "$RUN_DIR/vault-channel"
