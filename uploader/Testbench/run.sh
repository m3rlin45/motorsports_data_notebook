#!/usr/bin/env bash
# Run from the checkout root with a fresh Storage Testbench on loopback.
set -euo pipefail
export SOURCE_DIR="$PWD/workspace_template/data"
if ! curl --silent --fail --noproxy '*' http://127.0.0.1:18736/storage/v1/b/inferno-racing-staging-raw >/dev/null; then
  # Cleanup checks for soft-deleted incoming objects. Match the raw bucket's 14-day policy.
  curl --silent --show-error --fail --noproxy '*' 'http://127.0.0.1:18736/storage/v1/b?project=local' \
    -H 'Content-Type: application/json' -d '{"name":"inferno-racing-staging-raw","softDeletePolicy":{"retentionDurationSeconds":1209600}}' >/dev/null
fi
export INFERNO_TEST_POSTGRES_PORT=24748
INFERNO_TEST_POSTGRES="$(cloud/Tests/postgres.sh start)"
export INFERNO_TEST_POSTGRES
trap 'cloud/Tests/postgres.sh stop' EXIT
dotnet test cloud/Tests/InfernoCloud.Tests.csproj -p:UploaderTestbench=true -p:BaseOutputPath=bin/testbench/ \
    --filter FullyQualifiedName~DesktopResumesAfterOfflineRestartAndLostChunkReply
