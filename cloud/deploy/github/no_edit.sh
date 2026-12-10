#!/usr/bin/env bash
# The "no edit" gate on a pull request (#443 K10.5; #433, ruling 74): a migration file that master
# holds is never changed, renamed or removed, and a new file's number is above every one of
# master's. Run by "Build Cloud Server" on GitHub Actions, with master and the pull request each
# checked out to a folder of its own.
#
# The database refuses an edited file too (it keeps each applied file's hash, Schema/Migrator.cs),
# but only at the deploy, after the merge: staging would hold the old text while every build read
# the new one. This is the same comparison, earlier.
#
#   cloud/deploy/github/no_edit.sh BASE HEAD
#
# BASE and HEAD are the two checkouts' roots. A file master has not seen may be anything: it is
# held from the merge that releases it.

set -euo pipefail

readonly MIGRATIONS="cloud/Schema/migrations"
base="${1:?the folder master is checked out to}/$MIGRATIONS"
head="${2:?the folder the pull request is checked out to}/$MIGRATIONS"
readonly base head

found=0
highest=""
if [ -d "$base" ]; then
  for file in "$base"/*.sql; do
    [ -e "$file" ] || continue
    name="$(basename "$file")"
    highest="$name"
    if [ ! -e "$head/$name" ]; then
      echo "REFUSED: $MIGRATIONS/$name is on master and is removed or renamed here. A released file stays as it is."
      found=$((found + 1))
    elif ! cmp --silent "$file" "$head/$name"; then
      echo "REFUSED: $MIGRATIONS/$name is on master and is changed here. A released file is never edited: a correction is a new numbered file."
      found=$((found + 1))
    fi
  done
fi

if [ -d "$head" ]; then
  for file in "$head"/*.sql; do
    [ -e "$file" ] || continue
    name="$(basename "$file")"
    [ -e "$base/$name" ] && continue
    # The names sort as their numbers do (four digits first), and master's last is its highest.
    if [ -n "$highest" ] && [[ ! "${name:0:4}" > "${highest:0:4}" ]]; then
      echo "REFUSED: $MIGRATIONS/$name is new, and its number is not above master's last file ($highest)."
      found=$((found + 1))
    fi
  done
fi

if [ "$found" -gt 0 ]; then
  echo "no edit: $found finding(s)"
  exit 1
fi
echo "no edit: clean"
