#!/usr/bin/env bash
# The originals in a bucket, as `originals` reads them: a line each, its size, a tab and its name. Each file is read
# whole and its SHA-256 compared with its name, and one that differs fails the listing.
#   cloud/Recovery/list.sh BUCKET > LISTING
set -euo pipefail

if [[ "${1:-}" == check ]]; then
  read -r found _ < <(gcloud storage cat "gs://$2/$3" --quiet | sha256sum)
  [[ "$found" == "${3##*/}" ]] || { echo "Damaged: $3" >&2; exit 1; }
  exit
fi

listing="$(gcloud storage objects list "gs://$1/t/**" --format='value(size,name)')"
[[ -n "$listing" ]] || { echo "No originals in $1." >&2; exit 1; }
cut -f2 <<<"$listing" | xargs -P 16 -I{} bash "$0" check "$1" {}
printf '%s\n' "$listing"
