#!/usr/bin/env bash
# Pinned Google Storage Testbench, kept private to this machine. Stop with Ctrl+C.
set -euo pipefail
scratch="$(mktemp -d)"
trap 'rm -rf "$scratch"' EXIT
cd "$scratch"
revision=34353fbbb0764379aa207b24116ebae313a2946d
curl -fsSL "https://codeload.github.com/googleapis/storage-testbench/tar.gz/$revision" -o upstream.tgz
echo 'edf02cd5bf4dc7ebfacc5514e040c9aab24c44ad69524582ef49210ec5069d39  upstream.tgz' | sha256sum -c -
tar -xzf upstream.tgz --strip-components=1
# The default launcher's access log includes resumable URLs.
export STORAGE_TESTBENCH_HOST=127.0.0.1
uv run --no-project --python 3.13 --with . gunicorn --bind=127.0.0.1:18736 --threads=10 'testbench:run()'
