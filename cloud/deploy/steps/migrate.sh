#!/usr/bin/env bash
# Applies the migration files the database has not seen, in one transaction (#434 B10; #443
# K10.5): the job `migrate`, which is the image's own program under the migrator's login
# (cloud/Schema/Migrator.cs). A failure changed nothing, and the old revisions keep serving: a
# lock is a run started again, a bad file is a new merge (in production, a new version).
. cloud/deploy/steps/lib.sh
set -o pipefail

run_job migrate
