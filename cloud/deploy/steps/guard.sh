#!/usr/bin/env bash
# Holds the database's roles to the roles script before anything is migrated or deployed (#434
# B10; #433, ruling 73): the job `guard`, which is the image's own program under the setup login
# (cloud/Schema/Guard.cs). It fails the run when it found a role changed by hand: it has put it
# back, its log above says what, and the run started again passes. Failing twice running means
# the script and the instance disagree, which is a fix to the script.
. cloud/deploy/steps/lib.sh
set -o pipefail

run_job guard
