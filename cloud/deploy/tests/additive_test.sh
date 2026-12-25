#!/usr/bin/env bash
# Runs the additive gate (cloud/deploy/github/additive.sh) on planted pull requests: each thing it
# must refuse, the line that lets a constraint through and the lines it refuses, and what it must
# let through.
#
#   cloud/deploy/tests/additive_test.sh

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
readonly ROOT
readonly GATE="$ROOT/cloud/deploy/github/additive.sh"
readonly SCHEMA="cloud/Snapshot/schema.txt"
readonly MIGRATIONS="cloud/Schema/migrations"
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT
failures=0

plant() {
  base="$work/$1/base"
  head="$work/$1/head"
  mkdir -p "$base/$MIGRATIONS" "$base/cloud/Snapshot"
  echo "create table account.user_account (id uuid primary key);" > "$base/$MIGRATIONS/0001_first.sql"
  cat > "$base/$SCHEMA" <<'TEXT'
# The schema as a database migrated from empty reports it.

account.credential
  column id uuid not null default uuidv7()
  column user_id uuid not null
  column label text
  constraint credential_pkey PRIMARY KEY (id)
  constraint credential_user_id_fkey FOREIGN KEY (user_id) REFERENCES account.user_account(id) ON DELETE CASCADE

account.user_account
  column id uuid not null default uuidv7()
  column email text not null
  column name text
  column status text not null default 'active'::text
  column created_at timestamp with time zone not null default now()
  constraint user_account_email_key UNIQUE (email)
  constraint user_account_email_lower CHECK ((email = lower(email)))
  constraint user_account_pkey PRIMARY KEY (id)
  CREATE INDEX user_account_created_at_idx ON account.user_account USING btree (created_at)
TEXT
  mkdir -p "$head"
  cp -R "$base/cloud" "$head/"
  echo "alter table account.user_account add column country text;" > "$head/$MIGRATIONS/0002_new.sql"
}

swap() {
  awk -v old="$1" -v new="$2" '$0 == old && !done { done = 1; if (new != "") print new; next } { print } END { if (!done) exit 1 }' \
    "$head/$SCHEMA" > "$work/swapped" || { echo "planting: no line $1" >&2; exit 2; }
  mv "$work/swapped" "$head/$SCHEMA"
}

below() {
  awk -v table="$1" -v line="$2" '
    $0 == table { inside = 1; print; next }
    inside && !/^  / { print line; inside = 0 }
    { print }
    END { if (inside) print line }' "$head/$SCHEMA" > "$work/added"
  mv "$work/added" "$head/$SCHEMA"
}

says() {
  echo "$1" >> "$head/$MIGRATIONS/0002_new.sql"
}

expect() {
  local what="$1" wanted="$2" code=0 said text
  shift 2
  said="$("$GATE" "$head" "master=$base" 2>&1)" || code=$?
  for text in "$@"; do
    if ! grep --quiet --fixed-strings -- "$text" <<< "$said"; then
      code="$code, without: $text"
    fi
  done
  if [ "$code" = "$wanted" ]; then
    echo "ok    $what"
  else
    echo "FAIL  $what (code $code): $said"
    failures=$((failures + 1))
  fi
}

readonly CHECK="  constraint user_account_name_length CHECK ((length(name) <= 80))"
readonly LINE="-- additive gate: account.user_account.user_account_name_length: the release before writes no name."

plant same
expect "a pull request that changes no table passes" 0 "additive against master: clean" "additive: passed"

plant new_table
cat >> "$head/$SCHEMA" <<'TEXT'

account.passkey_note
  column id uuid not null default uuidv7()
  column credential_id uuid not null
  column note text not null default now()
  constraint passkey_note_credential_id_fkey FOREIGN KEY (credential_id) REFERENCES account.credential(id) ON DELETE CASCADE
  constraint passkey_note_note_length CHECK ((length(note) <= 80))
  constraint passkey_note_pkey PRIMARY KEY (id)
  CREATE UNIQUE INDEX passkey_note_credential_id_idx ON account.passkey_note USING btree (credential_id)
TEXT
expect "a new table passes, whatever it holds" 0 "additive against master: clean"

plant new_columns
below account.user_account "  column country text"
below account.user_account "  column is_minor boolean not null default false"
below account.user_account "  column place smallint not null default 1"
below account.user_account "  column tier text not null default 'free'::text"
below account.user_account "  column tags text[] default '{}'::text[]"
expect "a new column that may be null, or has a constant default, passes" 0 "additive against master: clean"

plant plain_index
below account.credential "  CREATE INDEX credential_user_id_idx ON account.credential USING btree (user_id)"
expect "a new plain index passes" 0 "additive against master: clean"

plant table_gone
swap "account.credential" ""
for gone in "  column id uuid not null default uuidv7()" "  column user_id uuid not null" "  column label text" \
  "  constraint credential_pkey PRIMARY KEY (id)" \
  "  constraint credential_user_id_fkey FOREIGN KEY (user_id) REFERENCES account.user_account(id) ON DELETE CASCADE"; do
  swap "$gone" ""
done
expect "a table gone is refused, once" 1 "REFUSED: account.credential: the table is gone" "1 refused"

plant column_gone
swap "  column name text" ""
expect "a column gone is refused" 1 "REFUSED: account.user_account: the column name is gone"

plant type_changed
swap "  column name text" "  column name character varying(80)"
expect "a narrowed type is refused" 1 "the column name was of type text and is of type character varying(80)"

plant collation_changed
swap "  column name text" "  column name text collate \"C\""
expect "a changed collation is refused as a changed type" 1 "the column name was of type text and is of type text collate \"C\""

plant default_gone
swap "  column status text not null default 'active'::text" "  column status text not null"
expect "a default taken away is refused" 1 "the column status loses its default 'active'::text"

plant default_changed
swap "  column status text not null default 'active'::text" "  column status text not null default 'open'::text"
expect "a changed default is refused" 1 "how the column status is made changed, from default 'active'::text to default 'open'::text"

plant default_given
swap "  column name text" "  column name text default ''::text"
expect "a default given to a column that had none is refused" 1 "how the column name is made changed, from none to default ''::text"

plant may_be_null
swap "  column email text not null" "  column email text"
expect "a column that may now be null is refused" 1 "the column email may now be null"

plant not_null
swap "  column name text" "  column name text not null"
says "-- additive gate: account.user_account.user_account_name_not_null: every row has a name."
expect "a column made not null is refused, and no line lets it through" 1 \
  "the column name may no longer be null" \
  "the line names account.user_account.user_account_name_not_null, which the gate refuses against no base"

plant not_null_new
below account.user_account "  column country text not null"
expect "a new column that is not null with no default is refused" 1 "the new column country is not null and has no default"

planted=0
for computed in "default now()" "default uuidv7()" "default CURRENT_TIMESTAMP" "default (1 + 1)" "default 'a'::text || 'b'::text"; do
  planted=$((planted + 1))
  plant "computed_$planted"
  below account.user_account "  column seen_at timestamp with time zone $computed"
  expect "a new column whose default is not a constant is refused: $computed" 1 "the new column seen_at has the $computed, which is not a constant"
done

plant generated
below account.user_account "  column email_length integer generated always as (length(email)) stored"
expect "a new generated column is refused" 1 "the new column email_length is generated always as (length(email)) stored"

plant identity
below account.user_account "  column number integer not null generated always as identity"
expect "a new identity column is refused" 1 "the new column number is generated always as identity"

plant constraint_gone
swap "  constraint user_account_email_lower CHECK ((email = lower(email)))" ""
expect "a constraint gone is refused" 1 "REFUSED: account.user_account: the constraint user_account_email_lower is gone"

plant index_gone
swap "  CREATE INDEX user_account_created_at_idx ON account.user_account USING btree (created_at)" ""
expect "an index gone is refused" 1 "the index user_account_created_at_idx is gone"

plant index_changed
swap "  CREATE INDEX user_account_created_at_idx ON account.user_account USING btree (created_at)" \
  "  CREATE INDEX user_account_created_at_idx ON account.user_account USING btree (created_at, id)"
expect "a changed index is refused" 1 "the index user_account_created_at_idx changed"

plant unique_index
below account.user_account "  CREATE UNIQUE INDEX user_account_name_idx ON account.user_account USING btree (name)"
expect "a new unique index on a table master has is refused, with the line it asks for" 1 \
  "REFUSED: account.user_account: the unique index user_account_name_idx is new" \
  "-- additive gate: account.user_account.user_account_name_idx: WHY"
says "-- additive gate: account.user_account.user_account_name_idx: the release before writes no name."
expect "and passes with its line" 0 \
  "let through: account.user_account: the unique index user_account_name_idx is new" \
  "additive against master: clean, 1 let through by a line"

plant unique_where
below account.user_account "  CREATE UNIQUE INDEX user_account_live_name_idx ON account.user_account USING btree (name) WHERE (status = 'active'::text)"
expect "a unique index for some rows only is refused" 1 "the unique index user_account_live_name_idx is new"
says "-- additive gate: account.user_account.user_account_live_name_idx: the release before writes no name."
expect "and passes with its line" 0 "1 let through by a line"

plant plain_index_line
below account.user_account "  CREATE INDEX user_account_name_idx ON account.user_account USING btree (name)"
says "-- additive gate: account.user_account.user_account_name_idx: a plain index refuses nothing."
expect "a line that names a plain index lets nothing through, and is refused" 1 \
  "the line names account.user_account.user_account_name_idx, which the gate refuses against no base"

plant index_changed_line
swap "  CREATE INDEX user_account_created_at_idx ON account.user_account USING btree (created_at)" \
  "  CREATE UNIQUE INDEX user_account_created_at_idx ON account.user_account USING btree (created_at)"
says "-- additive gate: account.user_account.user_account_created_at_idx: the release before writes one row a moment."
expect "a changed index is refused with its line, and the line lets nothing through" 1 \
  "the index user_account_created_at_idx changed" \
  "the line names account.user_account.user_account_created_at_idx, which the gate refuses against no base"

plant check
below account.user_account "$CHECK"
expect "a new check on a table master has is refused, with the line it asks for" 1 \
  "REFUSED: account.user_account: the constraint user_account_name_length is new: CHECK ((length(name) <= 80))" \
  "-- additive gate: account.user_account.user_account_name_length: WHY"
says "$LINE"
expect "and passes with the line, which the gate prints with its file" 0 \
  "let through: account.user_account: the constraint user_account_name_length is new" \
  "by $MIGRATIONS/0002_new.sql:2: $LINE" \
  "additive against master: clean, 1 let through by a line"

plant check_changed
swap "  constraint user_account_email_lower CHECK ((email = lower(email)))" \
  "  constraint user_account_email_lower CHECK (((email = lower(email)) AND (length(email) <= 254)))"
expect "a changed check is refused" 1 "the constraint user_account_email_lower changed"
says "-- additive gate: account.user_account.user_account_email_lower: the release before writes no address longer than 254."
expect "and passes with its line" 0 "1 let through by a line"

plant other_table
below account.user_account "$CHECK"
says "-- additive gate: account.credential.user_account_name_length: the release before writes no name."
expect "a line names the constraint on its own table" 1 \
  "the constraint user_account_name_length is new" \
  "the line names account.credential.user_account_name_length, which the gate refuses against no base"

for constraint in \
  "  constraint user_account_name_key UNIQUE (name)" \
  "  constraint user_account_name_excl EXCLUDE USING btree (name WITH =)" \
  "  constraint credential_label_key UNIQUE (user_id, label)" \
  "  constraint credential_label_fkey FOREIGN KEY (label) REFERENCES account.user_account(email) ON DELETE CASCADE"; do
  planted=$((planted + 1))
  plant "constraint_$planted"
  table="account.user_account"
  [[ "$constraint" == *credential_* ]] && table="account.credential"
  below "$table" "$constraint"
  name="$(cut --delimiter=' ' --fields=4 <<< "$constraint")"
  expect "a new constraint on a table master has is refused: $name" 1 "the constraint $name is new"
  says "-- additive gate: $table.$name: the release before writes nothing it refuses."
  expect "and passes with its line: $name" 0 "1 let through by a line"
done

plant fk_new_table
cat >> "$head/$SCHEMA" <<'TEXT'

account.device
  column id uuid not null default uuidv7()
  column user_id uuid not null
  constraint device_pkey PRIMARY KEY (id)
  constraint device_user_id_fkey FOREIGN KEY (user_id) REFERENCES account.user_account(id)
TEXT
expect "a new table's foreign key that keeps a row of a table master has from being deleted is refused" 1 \
  "the foreign key device_user_id_fkey is new and holds rows of account.user_account"
says "-- additive gate: account.device.device_user_id_fkey: the release before deletes no account."
expect "and passes with its line" 0 "1 let through by a line"
for rule in "ON DELETE CASCADE" "ON DELETE SET NULL" "ON DELETE SET NULL (user_id)" "ON DELETE SET DEFAULT"; do
  swap "$(grep 'device_user_id_fkey' "$head/$SCHEMA")" \
    "  constraint device_user_id_fkey FOREIGN KEY (user_id) REFERENCES account.user_account(id) $rule"
  sed --in-place '/additive gate/d' "$head/$MIGRATIONS/0002_new.sql"
  expect "and passes with no line with $rule" 0 "additive against master: clean"
done

plant malformed
below account.user_account "$CHECK"
for bad in \
  "-- additive gate: user_account.user_account_name_length: no table's schema." \
  "-- additive gate: account.user_account.user_account_name_length:" \
  "-- additive gate: account.user_account.user_account_name_length: " \
  "-- additive gate: account.user_account.user_account_name_length no colon" \
  "--additive gate: account.user_account.user_account_name_length: no space." \
  "-- Additive gate: account.user_account.user_account_name_length: a capital." \
  "  -- additive gate: account.user_account.user_account_name_length: indented."; do
  echo "alter table account.user_account add column country text;" > "$head/$MIGRATIONS/0002_new.sql"
  says "$bad"
  expect "a line not of the form is refused, and lets nothing through: $bad" 1 \
    "a line that is not of the form" "the constraint user_account_name_length is new"
done

plant twice
below account.user_account "$CHECK"
says "$LINE"
says "$LINE"
expect "a second line for one constraint is refused" 1 "a second line for account.user_account.user_account_name_length"

plant nothing_new
says "$LINE"
expect "a line that names nothing the gate refuses is refused" 1 \
  "the line names account.user_account.user_account_name_length, which the gate refuses against no base"

plant released_line
below account.user_account "$CHECK"
echo "$LINE" >> "$head/$MIGRATIONS/0001_first.sql"
echo "$LINE" >> "$base/$MIGRATIONS/0001_first.sql"
expect "a line in a file master has lets nothing through" 1 "the constraint user_account_name_length is new"

plant other_file
below account.user_account "$CHECK"
echo "$LINE" > "$head/$MIGRATIONS/0003_other.sql"
expect "a line in any file master lacks counts" 0 "by $MIGRATIONS/0003_other.sql:1: $LINE"

named=0
for bad in "0002_x|e touch canary;#.sql" "0002_X.sql" "2_short.sql" "0002_new.SQL" "notes.txt" ".0002_hidden.sql" "0002_two__bars.sql"; do
  named=$((named + 1))
  plant "named_$named"
  below account.user_account "$CHECK"
  printf '%s\n' "$LINE" > "$head/$MIGRATIONS/$bad"
  code=0
  said="$(cd "$work" && "$GATE" "$head" "master=$base" 2>&1)" || code=$?
  if [ "$code" -eq 1 ] && grep --quiet --fixed-strings "is not a file named as a migration file is" <<< "$said" \
    && grep --quiet --fixed-strings "the constraint user_account_name_length is new" <<< "$said" \
    && [ ! -e "$work/canary" ] && [ ! -e "$ROOT/canary" ]; then
    echo "ok    a file named $bad is refused, runs nothing, and its line lets nothing through"
  else
    echo "FAIL  a file named $bad (code $code): $said"
    failures=$((failures + 1))
  fi
done
plant folder
mkdir "$head/$MIGRATIONS/0003_folder.sql"
expect "a folder in the migrations folder is refused" 1 "0003_folder.sql is not a file named as a migration file is"

outside="$work/outside"
mkdir -p "$outside"
printf '%s\n' "$LINE" > "$outside/0009_far.sql"
printf 'account.user_account\n  secret held outside\n' > "$outside/schema.txt"
plant link_good_name
below account.user_account "$CHECK"
ln -s "$outside/0009_far.sql" "$head/$MIGRATIONS/0003_linked.sql"
expect "a symbolic link with a migration file's name is refused, and its line lets nothing through" 1 \
  "0003_linked.sql is a symbolic link" "the constraint user_account_name_length is new"
plant link_bad_name
ln -s "$outside/0009_far.sql" "$head/$MIGRATIONS/elsewhere"
expect "a symbolic link with any other name is refused" 1 "elsewhere is a symbolic link"
plant link_folder
mv "$head/$MIGRATIONS" "$work/link_folder/migrations"
ln -s "$work/link_folder/migrations" "$head/$MIGRATIONS"
expect "a migrations folder that is a symbolic link is refused" 1 "REFUSED: $MIGRATIONS is a symbolic link."
plant link_schema
rm "$head/$SCHEMA"
ln -s "$outside/schema.txt" "$head/$SCHEMA"
code=0
said="$("$GATE" "$head" "master=$base" 2>&1)" || code=$?
if [ "$code" -eq 1 ] && grep --quiet --fixed-strings "REFUSED: $SCHEMA is a symbolic link." <<< "$said" \
  && ! grep --quiet --fixed-strings "secret held outside" <<< "$said"; then
  echo "ok    a snapshot that is a symbolic link is refused, and what it points at is not read"
else
  echo "FAIL  a snapshot that is a symbolic link (code $code): $said"
  failures=$((failures + 1))
fi

plant unknown
below account.user_account "  policy user_account_own USING (true)"
expect "a line of the snapshot it does not know is refused" 1 "a line of the snapshot the gate does not know:   policy user_account_own"

plant quoted
below account.user_account '  column "Name" text'
expect "a name it cannot read is refused" 1 'a line of the snapshot the gate does not know:   column "Name" text'

plant no_release_snapshot
rm "$base/$SCHEMA"
below account.user_account "$CHECK"
expect "a base with no snapshot passes, and the gate says so" 0 \
  "additive against master: master has no $SCHEMA, so there is nothing to compare: passed"

plant no_snapshot
rm "$head/$SCHEMA"
expect "a pull request with no snapshot is refused" 1 "REFUSED: the pull request has no $SCHEMA."

plant two_bases
below account.user_account "$CHECK"
mkdir -p "$work/two_bases/release"
code=0
said="$("$GATE" "$head" "master=$base" "v1.0.0=$work/two_bases/release" 2>&1)" || code=$?
if [ "$code" -eq 1 ] && grep --quiet --fixed-strings "== against master" <<< "$said" \
  && grep --quiet --fixed-strings "additive against v1.0.0: v1.0.0 has no $SCHEMA" <<< "$said" \
  && [ "$(tail -n 1 <<< "$said")" = "additive: refused" ]; then
  echo "ok    a finding against any base refuses, and each base is answered"
else
  echo "FAIL  two bases (code $code): $said"
  failures=$((failures + 1))
fi

plant release_before
release="$work/release_before/release"
cp -R "$base" "$release"
echo "alter table account.user_account add constraint user_account_name_length check (length(name) <= 80);" \
  > "$base/$MIGRATIONS/0002_old.sql"
cp "$base/$MIGRATIONS/0002_old.sql" "$head/$MIGRATIONS/0002_old.sql"
below account.user_account "$CHECK"
cp "$head/$SCHEMA" "$base/$SCHEMA"
echo "$LINE" > "$head/$MIGRATIONS/0003_later.sql"
code=0
said="$("$GATE" "$head" "master=$base" "v1.0.0=$release" 2>&1)" || code=$?
if [ "$code" -eq 0 ] && grep --quiet --fixed-strings "by $MIGRATIONS/0003_later.sql:1: $LINE" <<< "$said" \
  && grep --quiet --fixed-strings "the lines: each lets something through" <<< "$said"; then
  echo "ok    a line a release needs passes against master, which does not need it"
else
  echo "FAIL  a line a release needs (code $code): $said"
  failures=$((failures + 1))
fi
rm "$head/$MIGRATIONS/0003_later.sql"
code=0
said="$("$GATE" "$head" "master=$base" "v1.0.0=$release" 2>&1)" || code=$?
if [ "$code" -eq 1 ] && grep --quiet --fixed-strings "REFUSED: account.user_account: the constraint user_account_name_length is new" <<< "$said" \
  && grep --quiet --fixed-strings "additive against master: clean" <<< "$said"; then
  echo "ok    and with no line it is refused against the release alone"
else
  echo "FAIL  no line for a release (code $code): $said"
  failures=$((failures + 1))
fi

plant table_after_release
release="$work/table_after_release/release"
cp -R "$base" "$release"
cat >> "$head/$SCHEMA" <<'TEXT'

account.device
  column id uuid not null default uuidv7()
  column name text
  constraint device_name_length CHECK ((length(name) <= 80))
  constraint device_pkey PRIMARY KEY (id)
TEXT
cp "$head/$SCHEMA" "$base/$SCHEMA"
echo "-- additive gate: account.device.device_name_length: the release before writes no name." \
  > "$base/$MIGRATIONS/0002_device.sql"
cp "$base/$MIGRATIONS/0002_device.sql" "$head/$MIGRATIONS/0002_device.sql"
readonly SPENT="not needed: $MIGRATIONS/0002_device.sql:1: the line names account.device.device_name_length, and a base holds its file"
code=0
said="$("$GATE" "$head" "master=$base" "v1.0.0=$release" 2>&1)" || code=$?
if [ "$code" -eq 0 ] && grep --quiet --fixed-strings "$SPENT" <<< "$said"; then
  echo "ok    a line in a file master has passes, though neither master nor a release without the table needs it"
else
  echo "FAIL  a line in a file master has, needed by no base (code $code): $said"
  failures=$((failures + 1))
fi
says "$LINE"
code=0
said="$("$GATE" "$head" "master=$base" "v1.0.0=$release" 2>&1)" || code=$?
if [ "$code" -eq 1 ] && grep --quiet --fixed-strings "$SPENT" <<< "$said" \
  && grep --quiet --fixed-strings "REFUSED: $MIGRATIONS/0002_new.sql:2: the line names account.user_account.user_account_name_length, which the gate refuses against no base" <<< "$said" \
  && grep --quiet --fixed-strings "the lines: 1 let nothing through" <<< "$said"; then
  echo "ok    and one in a file new to every base is refused beside it"
else
  echo "FAIL  an unused line in a file new to every base (code $code): $said"
  failures=$((failures + 1))
fi
sed --in-place '/additive gate/d' "$head/$MIGRATIONS/0002_new.sql"
rm "$base/$SCHEMA"
code=0
said="$("$GATE" "$head" "master=$base" "v1.0.0=$release" 2>&1)" || code=$?
if [ "$code" -eq 0 ] && grep --quiet --fixed-strings "$SPENT" <<< "$said"; then
  echo "ok    and a base with no snapshot holds its files too"
else
  echo "FAIL  a line in a file held by a base with no snapshot (code $code): $said"
  failures=$((failures + 1))
fi

code=0
"$GATE" "$head" > /dev/null 2>&1 || code=$?
if [ "$code" -eq 2 ]; then echo "ok    no base is a mistake of the caller's"; else echo "FAIL  no base (code $code)"; failures=$((failures + 1)); fi
code=0
"$GATE" "$head" "master=$work/nowhere" > /dev/null 2>&1 || code=$?
if [ "$code" -eq 2 ]; then echo "ok    a base folder that is not there is a mistake of the caller's"; else echo "FAIL  missing base (code $code)"; failures=$((failures + 1)); fi

readonly LATEST="$ROOT/cloud/deploy/github/latest_release.sh"
mkdir -p "$work/bin"
cat > "$work/bin/gh" <<'GH'
#!/usr/bin/env bash
echo "$*" >> "$STAND_IN_CALLS"
case "$STAND_IN" in
  tag) echo "v1.4.2" ;;
  none) echo '{"message":"Not Found","status":"404"}'; echo "gh: Not Found (HTTP 404)" >&2; exit 1 ;;
  down) echo "gh: Server Error (HTTP 502)" >&2; exit 1 ;;
  odd) echo 'v1.4.2;echo' ;;
  pre) echo "v1.5.0-rc1" ;;
esac
GH
chmod +x "$work/bin/gh"
latest() {
  local what="$1" mode="$2" wanted="$3" printed="$4" code=0 said
  : > "$work/calls"
  said="$(PATH="$work/bin:$PATH" STAND_IN="$mode" STAND_IN_CALLS="$work/calls" GITHUB_REPOSITORY=owner/repo "$LATEST" 2> /dev/null)" || code=$?
  if [ "$code" -eq "$wanted" ] && [ "$said" = "$printed" ] \
    && [ "$(cat "$work/calls")" = "api repos/owner/repo/releases/latest --jq .tag_name" ]; then
    echo "ok    $what"
  else
    echo "FAIL  $what (code $code, printed $said, asked $(cat "$work/calls"))"
    failures=$((failures + 1))
  fi
}
latest "the latest published release is its tag" tag 0 "v1.4.2"
latest "no published release prints nothing" none 0 ""
latest "any other failure fails" down 1 ""
latest "a tag that is not a version tag fails" odd 1 ""
latest "a tag with a suffix fails" pre 1 ""

if [ "$failures" -gt 0 ]; then
  echo "$failures failure(s)"
  exit 1
fi
echo "All passed."
