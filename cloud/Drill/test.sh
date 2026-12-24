#!/usr/bin/env bash
# Prove cleanup after a partially completed rehearsal without touching Cloud SQL.
set -euo pipefail
script="$(realpath "$(dirname "$0")/rehearse.sh")"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cd "$work"
export BUILD_ID=01234567-89ab-cdef-0123-456789abcdef PROJECT_ID=inferno-racing-staging
export PATH="$work:$PATH"
point="$(date --utc +%FT%T)"
printf '{"point":"%s.1234567Z","credential":"sample"}\n' "$point" > fixture.json
printf '#!/bin/bash\nexit 127\n' > python3
chmod +x python3
cat > gcloud <<'STUB'
#!/usr/bin/env bash
set -eu
echo "$1 $2 $3 $4" >> calls
case "$3" in
  get-latest-recovery-time) date --utc --date='1 minute' --iso-8601=seconds ;;
  clone) [[ "$5" != drill-source-* || "$FAIL" != source ]] ;;
  describe) echo True ;;
  execute) [[ "$FAIL" != execute ]] ;;
esac
STUB
chmod +x gcloud
if PROJECT_ID=other bash "$script" || [[ -e calls ]]; then exit 1; fi
for FAIL in source execute none; do
  export FAIL
  : > calls
  result=0
  bash "$script" || result=$?
  if [[ "$FAIL" == none ]]; then [[ "$result" == 0 ]]; else [[ "$result" != 0 ]]; fi
  grep -E ' (patch|delete) ' calls > cleanup
  {
    if [[ "$FAIL" != source ]]; then echo 'run jobs delete drill-0123456789abcdef0123'; fi
    for side in target source; do
      echo "sql instances patch drill-$side-0123456789abcdef0123"
      echo "sql instances delete drill-$side-0123456789abcdef0123"
      if [[ "$FAIL" == source ]]; then break; fi
    done
  } | diff - cleanup
done
