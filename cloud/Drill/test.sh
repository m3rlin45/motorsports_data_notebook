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
if [[ "$1" == builds ]]; then echo FAILURE; exit 0; fi
if [[ "$1 $2" == 'storage cat' ]]; then printf '%s' "$CONTENT"; exit 0; fi
if [[ "$1 $2" == 'storage objects' ]]; then
  printf '6\tt/01234567-89ab-cdef-0123-456789abcdef/raw/%s\n' "$(printf sample | sha256sum | cut -d' ' -f1)"
  exit 0
fi
case "$3" in
  get-latest-recovery-time) date --utc --date='1 minute' --iso-8601=seconds ;;
  clone)
    [[ "$5" != drill-source-* || "$FAIL" != source ]]
    echo "op-$5" ;;
  wait) [[ "$4" != op-drill-source-* || "$FAIL" != wait ]] ;;
  patch|delete) if [[ "$1" == sql ]]; then echo cleanup-operation; fi ;;
  describe)
    case "$2" in
      operations) echo "CLONE $INSTANCE" ;;
      *) echo True ;;
    esac ;;
  execute) [[ "$FAIL" != execute ]] ;;
esac
STUB
chmod +x gcloud
export CONTENT=sample
if PROJECT_ID=other bash "$script" || [[ -e calls ]]; then exit 1; fi
for FAIL in source wait execute none; do
  export FAIL
  : > calls
  result=0
  bash "$script" || result=$?
  if [[ "$FAIL" == none ]]; then [[ "$result" == 0 ]]; else [[ "$result" != 0 ]]; fi
  grep -E ' (patch|delete) ' calls > cleanup
  {
    if [[ "$FAIL" == execute || "$FAIL" == none ]]; then echo 'run jobs delete drill-0123456789abcdef0123'; fi
    for side in target source; do
      echo "sql instances patch drill-$side-0123456789abcdef0123"
      echo "sql instances delete drill-$side-0123456789abcdef0123"
      if [[ "$FAIL" == source ]]; then break; fi
    done
  } | diff - cleanup
done

# A damaged original fails the listing.
if CONTENT=damage bash "$(dirname "$script")/../Recovery/list.sh" bucket; then exit 1; fi

: > calls
if INSTANCE=main bash "$script" cleanup "$BUILD_ID"; then exit 1; fi
if grep -E ' (patch|delete) ' calls; then exit 1; fi
INSTANCE=drill-target-0123456789abcdef0123 bash "$script" cleanup "$BUILD_ID"
grep -qx 'sql instances delete drill-target-0123456789abcdef0123' calls
