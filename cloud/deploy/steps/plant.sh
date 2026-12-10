#!/usr/bin/env bash
# TEMPORARY, for one measurement of #434's slice 2 (the owner's choice of 2026-12-10: probes go
# through the pipeline, never from a laptop) and removed by the next commit. After a run that
# passed, it changes a role as a hand would: the guard's job, under the setup login, started with
# another command. The next run's guard must find it, put it back and fail; the run after passes.
. cloud/deploy/steps/lib.sh
set -o pipefail

run_job guard plant
