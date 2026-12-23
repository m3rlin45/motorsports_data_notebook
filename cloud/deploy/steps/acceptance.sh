#!/usr/bin/env bash
# The acceptance run (staging only; infra/README.md, The test tool) on what this run deployed. Its image has
# no gcloud: the test tool takes the build's identity from the metadata server, and installs Chrome.
. cloud/deploy/steps/lib.sh

dotnet run --project cloud/TestTool -- acceptance
