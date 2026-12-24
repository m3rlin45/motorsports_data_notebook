#!/bin/sh
# Applies the environment's infrastructure (#449 A2; infra/envs/<environment>). Everything in it,
# access rules and deletions included, with no approval step (#433, ruling 44).
. cloud/deploy/steps/lib.sh

if [ "$ENVIRONMENT" = staging ]; then
  (
    staging_vault_root
    tofu init -input=false -no-color
    tofu apply -input=false -no-color -auto-approve -lock-timeout=120s
  )
fi

cd "infra/envs/$ENVIRONMENT" || exit 1
tofu init -input=false -no-color
tofu apply -input=false -no-color -auto-approve -lock-timeout=120s

for list in services sites database settings commands scheduled iap; do
  tofu output -raw "$list" > "$RUN_DIR/$list"
  echo "$list: $(cat "$RUN_DIR/$list")"
done
