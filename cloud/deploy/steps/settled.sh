#!/bin/sh
# After the deploy, the infrastructure as declared and as it is must be the same: a second apply
# would change nothing (#449, "Done when"). A difference here means an apply would undo part of a
# deploy, or that something was changed outside the pipeline.
. cloud/deploy/steps/lib.sh

if [ "$ENVIRONMENT" = staging ]; then
  (
    staging_vault_root
    tofu init -input=false -no-color > /dev/null
    tofu plan -input=false -no-color -lock-timeout=120s -detailed-exitcode
  )
fi

cd "infra/envs/$ENVIRONMENT" || exit 1
tofu init -input=false -no-color > /dev/null
# Exit code 0: no difference. 2: a difference, which fails the run. 1: the plan itself failed.
tofu plan -input=false -no-color -lock-timeout=120s -detailed-exitcode
