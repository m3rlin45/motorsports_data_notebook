#!/usr/bin/env bash
# Runs the "no edit" gate (cloud/deploy/github/no_edit.sh) on planted pull requests: each thing it
# must refuse, and what it must let through.
#
#   cloud/deploy/tests/no_edit_test.sh

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
readonly ROOT
readonly GATE="$ROOT/cloud/deploy/github/no_edit.sh"
readonly MIGRATIONS="cloud/Schema/migrations"
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT
failures=0

# plant NAME: a master with two released files, and a pull request that begins as its copy.
plant() {
  base="$work/$1/base"
  head="$work/$1/head"
  mkdir -p "$base/$MIGRATIONS" "$head/$MIGRATIONS"
  echo "create table operator.first (id uuid primary key);" > "$base/$MIGRATIONS/0001_first.sql"
  echo "create table operator.second (id uuid primary key);" > "$base/$MIGRATIONS/0002_second.sql"
  cp "$base/$MIGRATIONS"/*.sql "$head/$MIGRATIONS/"
}

# expect WHAT WANTED-CODE WANTED-TEXT: the gate's answer on the planted pull request.
expect() {
  local what="$1" wanted="$2" text="$3" code=0 said
  said="$("$GATE" "$base" "$head" 2>&1)" || code=$?
  if [ "$code" -eq "$wanted" ] && grep --quiet --fixed-strings -- "$text" <<< "$said"; then
    echo "ok    $what"
  else
    echo "FAIL  $what (code $code): $said"
    failures=$((failures + 1))
  fi
}

plant same
expect "a pull request that touches no file passes" 0 "no edit: clean"

plant added
echo "create table operator.third (id uuid primary key);" > "$head/$MIGRATIONS/0003_third.sql"
expect "a new file numbered after master's last passes" 0 "no edit: clean"

plant edited
echo "-- a comment" >> "$head/$MIGRATIONS/0001_first.sql"
expect "an edited released file is refused, a comment included" 1 "0001_first.sql is on master and is changed here"

plant removed
rm "$head/$MIGRATIONS/0002_second.sql"
expect "a removed released file is refused" 1 "0002_second.sql is on master and is removed or renamed here"

plant renamed
mv "$head/$MIGRATIONS/0002_second.sql" "$head/$MIGRATIONS/0002_other.sql"
expect "a renamed released file is refused" 1 "0002_second.sql is on master and is removed or renamed here"
expect "and its new name is not taken for a new file" 1 "0002_other.sql is new, and its number is not above master's last file (0002_second.sql)"

plant between
echo "create table operator.early (id uuid primary key);" > "$head/$MIGRATIONS/0002_early.sql"
expect "a new file with a number master already has is refused" 1 "0002_early.sql is new, and its number is not above"

plant all_gone
rm -r "$head/cloud"
expect "a pull request that removes the folder is refused for each file" 1 "no edit: 2 finding(s)"

# Before the first file there is no folder on either side.
base="$work/none/base"
head="$work/none/head"
mkdir -p "$base" "$head"
expect "no migrations on either side passes" 0 "no edit: clean"
mkdir -p "$head/$MIGRATIONS"
echo "create table operator.first (id uuid primary key);" > "$head/$MIGRATIONS/0001_first.sql"
expect "the first file of all passes" 0 "no edit: clean"

if [ "$failures" -gt 0 ]; then
  echo "$failures failure(s)"
  exit 1
fi
echo "All passed."
