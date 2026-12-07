#!/bin/sh
# Applies the environment's infrastructure (#449 A2; infra/envs/<environment>). Everything in it,
# access rules and deletions included, with no approval step (#433, ruling 44).
. cloud/deploy/steps/lib.sh

cd "infra/envs/$ENVIRONMENT" || exit 1
tofu init -input=false -no-color
tofu apply -input=false -no-color -auto-approve -lock-timeout=120s
tofu output -no-color
