#!/usr/bin/env bash
# The additive gate on a pull request (#443 K10.5): a release only adds to the schema, so that the
# release before it still runs on the schema this one leaves (staging's old server while a deploy
# rolls out, and production's after a merge) and traffic can go back to it. Run by "Build Cloud
# Server" on GitHub Actions, with the pull request, its base and the latest published release
# (latest_release.sh) each checked out to a folder of its own. It reads cloud/Snapshot/schema.txt on each side, which SnapshotTests
# holds to the migrations: plain text, with no database and no build.
#
#   cloud/deploy/github/additive.sh HEAD NAME=BASE [NAME=BASE ...]
#
# HEAD is the pull request's folder; each BASE is the folder of a release before it, NAME what the
# findings call it. A BASE with no schema.txt (a release made before the snapshot was) passes, and
# the gate says so.
#
# Every file of the pull request's migrations folder must be named as MigrationFile reads one
# (four digits, an underscore, lower-case words joined by underscores, .sql), and none may be a
# symbolic link; one that is not so is refused, and a name is only ever handed on as data.
#
# The gate that runs is the pull request's own copy, so a change to it is held by review alone. It
# reads tables, columns, constraints and indexes, and nothing of triggers, functions, policies or
# grants, which schema.txt does not hold: those stay with review.
#
# Against each base it refuses, on a table the base has:
# - the table gone, a column gone, a constraint gone, an index gone;
# - a column's type, or how it is made (a default, an identity, a generation), changed or taken
#   away, a default given to a column that had none, a column that may now be null, a column that
#   may no longer be null;
# - a new column that is not null with no default, or whose default is not a constant (computed
#   for every row, it rewrites the table, or the gate cannot tell);
# - a new or changed constraint: check, unique, primary key, exclusion, foreign key;
# - a new unique index, and a changed index.
# On a table the base lacks, a new foreign key to a table the base has whose rows it does not
# delete or clear with them: the release before would be refused the deletion of a row it is free
# to delete. A new table, a new column that may be null or has a constant default, and a new
# plain index pass.
#
# A new or changed constraint, such a foreign key, and a new unique index (which a rule for some
# rows only, unique ... where, has to be) pass with a line in a migration file that the base does
# not have: one comment line that names the constraint or the index and says why the release
# before writes no row it refuses. The gate prints the line, and the review reads it:
#
#   -- additive gate: SCHEMA.TABLE.NAME: WHY
#
# A line lets through that one constraint or index and nothing else, and nothing else can be let
# through: not a changed or a dropped index, nor a filled column made not null. A line that names
# nothing the gate refuses against any base, names one thing twice, or is not of that form, is
# refused itself.

set -euo pipefail

readonly SCHEMA="cloud/Snapshot/schema.txt"
readonly MIGRATIONS="cloud/Schema/migrations"
head="${1:?the folder the pull request is checked out to}"
readonly head
shift
if [ "$#" -eq 0 ]; then
  echo "Name at least one base, as NAME=FOLDER." >&2
  exit 2
fi
if [ ! -f "$head/$SCHEMA" ]; then
  echo "REFUSED: the pull request has no $SCHEMA."
  echo "additive: refused"
  exit 1
fi

work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

# One base's findings, from the lines of the files it lacks, its schema and the pull request's.
read -r -d '' COMPARE <<'AWK' || true
BEGIN { NAME = ENVIRON["BASE_NAME"]; SIDE = ENVIRON["SIDE"] }
function refuse(table, text) {
  print "REFUSED: " table ": " text
  refused++
}

# A finding a line may let through: the line is printed with its file, or the finding is refused
# with the line it asks for.
function excusable(table, name, text) {
  if ((table SUBSEP name) in excuse) {
    print "let through: " table ": " text
    print "  by " where[table SUBSEP name] ": " excuse[table SUBSEP name]
    used[table SUBSEP name] = 1
    excused++
  } else {
    refuse(table, text ". A migration file new here lets it through only with a line saying why the release before writes no row it refuses: -- additive gate: " table "." name ": WHY")
  }
}

# A line of the snapshot, into kind, name and rest; kind is "" for a line the gate does not know.
function item(line) {
  kind = ""; name = ""; rest = ""
  if (line ~ /^  column [A-Za-z_][A-Za-z0-9_$]* /) {
    kind = "column"; line = substr(line, 10)
  } else if (line ~ /^  constraint [A-Za-z_][A-Za-z0-9_$]* /) {
    kind = "constraint"; line = substr(line, 14)
  } else if (line ~ /^  CREATE (UNIQUE )?INDEX [A-Za-z_][A-Za-z0-9_$]* ON /) {
    kind = "index"; rest = substr(line, 3); sub(/^  CREATE (UNIQUE )?INDEX /, "", line)
  } else {
    return
  }
  name = substr(line, 1, index(line, " ") - 1)
  if (kind != "index") rest = substr(line, index(line, " ") + 1)
}

# A column's rest, into its type, whether it is not null, and how it is made ("" if not at all).
function column(text,    at, d) {
  made = ""
  at = index(text, " generated ")
  d = index(text, " default ")
  if (d && (!at || d < at)) at = d
  if (at) { made = substr(text, at + 1); text = substr(text, 1, at - 1) }
  notnull = text ~ / not null$/
  if (notnull) text = substr(text, 1, length(text) - 9)
  type = text
}

# A default the gate knows to be a constant: a quoted literal with a cast, a number, a boolean.
function constant(made) {
  if (made !~ /^default /) return 0
  made = substr(made, 9)
  return made ~ /^'([^']|'')*'(::[a-z][a-z0-9_ ]*(\([0-9, ]+\))?(\[\])?)?$/ || made ~ /^\(?-?[0-9]+(\.[0-9]+)?\)?$/ || made ~ /^(true|false)$/
}

function said(made) { return made == "" ? "none" : made }

# A new foreign key on a new table: to a table the base has, it deletes or clears its rows with
# that table's.
function reference(table, name, rest,    target) {
  if (rest !~ /^FOREIGN KEY /) return
  target = rest
  sub(/.* REFERENCES /, "", target)
  sub(/\(.*/, "", target)
  if ((target in base) && rest !~ / ON DELETE (CASCADE|SET NULL|SET DEFAULT)/)
    excusable(table, name, "the foreign key " name " is new and holds rows of " target ", which the release before deletes freely, with no ON DELETE that deletes or clears its own: " rest)
}

part == "lines" {
  # path:number:text, from every line of a new file that looks like the gate's.
  at = index($0, ":"); file = substr($0, 1, at - 1); text = substr($0, at + 1)
  at = index(text, ":"); file = file ":" substr(text, 1, at - 1); text = substr(text, at + 1)
  if (text !~ /^-- additive gate: [A-Za-z_][A-Za-z0-9_$]*\.[A-Za-z_][A-Za-z0-9_$]*\.[A-Za-z_][A-Za-z0-9_$]*: [^ ]/) {
    refuse(file, "a line that is not of the form \"-- additive gate: SCHEMA.TABLE.NAME: WHY\": " text)
    next
  }
  target = substr(text, 19)
  target = substr(target, 1, index(target, ": ") - 1)
  at = match(target, /\.[^.]*$/)
  key = substr(target, 1, at - 1) SUBSEP substr(target, at + 1)
  if (key in excuse) {
    refuse(file, "a second line for " target ", which " where[key] " names")
    next
  }
  excuse[key] = text; where[key] = file; order[++lines] = key
  next
}

/^#/ || /^$/ { next }

/^[^ ]/ {
  table = $0
  if (part == "base") base[table] = 1; else ours[table] = 1
  fresh = part == "head" && !(table in base)
  next
}

part == "base" {
  item($0)
  if (kind == "") { refuse(table, "a line of " NAME "'s snapshot the gate does not know: " $0); next }
  was[table SUBSEP kind SUBSEP name] = rest
  kept[++items] = table SUBSEP kind SUBSEP name
  next
}

part == "head" {
  item($0)
  if (kind == "") { refuse(table, "a line of the snapshot the gate does not know: " $0); next }
  key = table SUBSEP kind SUBSEP name
  is[key] = rest
  if (fresh) {
    if (kind == "constraint") reference(table, name, rest)
    next
  }
  if (kind == "column") {
    column(rest); newtype = type; newnull = notnull; newmade = made
    if (!(key in was)) {
      if (newmade ~ /^generated /)
        refuse(table, "the new column " name " is " newmade ", which is computed for every row and rewrites the table")
      else if (newmade != "" && !constant(newmade))
        refuse(table, "the new column " name " has the " newmade ", which is not a constant: computed for every row it rewrites the table, or the gate cannot tell. Add it with no default or a constant one")
      else if (newnull && newmade == "")
        refuse(table, "the new column " name " is not null and has no default, so the release before cannot write a row of this table")
      next
    }
    column(was[key])
    if (type != newtype)
      refuse(table, "the column " name " was of type " type " and is of type " newtype ": a new type is a new column")
    if (made != newmade) {
      if (made ~ /^default / && newmade == "")
        refuse(table, "the column " name " loses its " made ", which the release before's writes rest on")
      else
        refuse(table, "how the column " name " is made changed, from " said(made) " to " said(newmade))
    }
    if (notnull && !newnull)
      refuse(table, "the column " name " may now be null, which the release before reads as never empty")
    if (!notnull && newnull)
      refuse(table, "the column " name " may no longer be null, which the release before may write")
    next
  }
  if (kind == "constraint") {
    if (!(key in was))
      excusable(table, name, "the constraint " name " is new: " rest)
    else if (was[key] != rest)
      excusable(table, name, "the constraint " name " changed, from " was[key] " to " rest)
    next
  }
  # An index.
  if (!(key in was)) {
    if (rest ~ /^CREATE UNIQUE /) excusable(table, name, "the unique index " name " is new: " rest)
  } else if (was[key] != rest) {
    refuse(table, "the index " name " changed, from " was[key] " to " rest)
  }
  next
}

END {
  for (t in base) if (!(t in ours)) gone[t] = 1
  for (i = 1; i <= items; i++) {
    split(kept[i], k, SUBSEP)
    if (k[1] in gone) {
      if (!(k[1] in told)) refuse(k[1], "the table is gone")
      told[k[1]] = 1
    } else if (!(kept[i] in is)) {
      refuse(k[1], "the " k[2] " " k[3] " is gone, which the release before may rest on")
    }
  }
  # Whether each line let something through here; one that lets nothing through against any base
  # is refused once every base is compared.
  for (i = 1; i <= lines; i++) {
    split(order[i], k, SUBSEP)
    print ((order[i] in used) ? "used" : "unused") "\t" where[order[i]] "\t" k[1] "." k[2] >> SIDE
  }
  if (refused) print "additive against " NAME ": " refused " refused, " excused + 0 " let through by a line"
  else if (excused) print "additive against " NAME ": clean, " excused " let through by a line"
  else print "additive against " NAME ": clean"
  exit refused ? 1 : 0
}
AWK
readonly COMPARE

failed=0

# The migrations folder holds only files named as MigrationFile reads them, and no symbolic link,
# which would be followed wherever it points, out of the checkout too; nor is the folder or the
# snapshot one.
for link in "$head/cloud" "$head/cloud/Schema" "$head/$MIGRATIONS" "$head/cloud/Snapshot" "$head/$SCHEMA"; do
  if [ -L "$link" ]; then
    echo "REFUSED: ${link#"$head/"} is a symbolic link."
    failed=1
  fi
done
if [ "$failed" -ne 0 ]; then
  echo "additive: refused"
  exit 1
fi

# Each file's name is MigrationFile's form. A name is printed quoted, and goes to awk through the
# environment, never into a program's text.
shopt -s nullglob dotglob
for file in "$head/$MIGRATIONS"/*; do
  file_name="$(basename "$file")"
  if [ -L "$file" ]; then
    printf 'REFUSED: %s: %q is a symbolic link: a migration file is a file of its own.\n' "$MIGRATIONS" "$file_name"
    failed=1
  elif [ ! -f "$file" ] || [[ ! "$file_name" =~ ^[0-9]{4}_[a-z0-9]+(_[a-z0-9]+)*\.sql$ ]]; then
    printf 'REFUSED: %s: %q is not a file named as a migration file is (0000_lower_case_words.sql).\n' "$MIGRATIONS" "$file_name"
    failed=1
  fi
done
shopt -u nullglob dotglob

for named in "$@"; do
  name="${named%%=*}"
  base="${named#*=}"
  if [ -z "$name" ] || [ "$name" = "$named" ] || [ ! -d "$base" ]; then
    echo "A base is NAME=FOLDER, with a folder that exists: $named" >&2
    exit 2
  fi
  echo "== against $name"
  if [ ! -f "$base/$SCHEMA" ]; then
    echo "additive against $name: $name has no $SCHEMA, so there is nothing to compare: passed"
    continue
  fi

  # Every line of a migration file the base lacks that looks like the gate's, held to its form
  # by the comparison, so that a line mistyped is refused rather than passed over.
  lines="$work/lines"
  : > "$lines"
  for file in "$head/$MIGRATIONS"/*.sql; do
    [ -f "$file" ] && [ ! -L "$file" ] || continue
    file_name="$(basename "$file")"
    [[ "$file_name" =~ ^[0-9]{4}_[a-z0-9]+(_[a-z0-9]+)*\.sql$ ]] || continue
    [ -e "$base/$MIGRATIONS/$file_name" ] && continue
    { grep --line-number --ignore-case --extended-regexp -- '^[[:space:]]*--[[:space:]]*additive[[:space:]_-]*gate' "$file" || true; } \
      | FILE_NAME="$MIGRATIONS/$file_name" awk '{ print ENVIRON["FILE_NAME"] ":" $0 }' >> "$lines"
  done

  BASE_NAME="$name" SIDE="$work/side" awk "$COMPARE" part=lines "$lines" part=base "$base/$SCHEMA" part=head "$head/$SCHEMA" || failed=1
done

# A line that lets nothing through against any base it was read against is refused. One that a
# single base needs is not refused against another: a release cut before a file landed needs that
# file's lines, which a later file carries where the file itself cannot be changed.
if [ -s "$work/side" ]; then
  echo "== the lines"
  awk -F '\t' '
    $1 == "used" { used[$2 "\t" $3] = 1 }
    { if (!(($2 "\t" $3) in seen)) { seen[$2 "\t" $3] = 1; order[++n] = $2 "\t" $3 } }
    END {
      for (i = 1; i <= n; i++) {
        if (order[i] in used) continue
        split(order[i], k, "\t")
        print "REFUSED: " k[1] ": the line names " k[2] ", which the gate refuses against no base"
        refused++
      }
      if (refused) { print "the lines: " refused " let nothing through"; exit 1 }
      print "the lines: each lets something through"
    }' "$work/side" || failed=1
fi

if [ "$failed" -ne 0 ]; then
  echo "additive: refused"
  exit 1
fi
echo "additive: passed"
