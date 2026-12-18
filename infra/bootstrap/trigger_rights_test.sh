#!/usr/bin/env bash
# Tests trigger_rights.sh against a stand-in for gcloud: that the old Cloud Build account is given
# the narrow role before the broad one is taken away, and never loses the broad one when the
# narrow one is not shown held; that a second run changes nothing; that nothing but the account's
# own grants is touched; and that check fails loudly on every grant but the one. A stand-in proves
# what the script asks for, not that Google then honours it, nor that a trigger then starts.
#
#   infra/bootstrap/trigger_rights_test.sh

set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly HERE
work="$(mktemp -d)"
readonly work
trap 'rm -rf "$work"' EXIT

readonly NUMBER="111111111111"
readonly ACCOUNT="serviceAccount:${NUMBER}@cloudbuild.gserviceaccount.com"
readonly BROAD="roles/cloudbuild.builds.builder"
readonly ROLE="projects/inferno-racing-staging/roles/triggerStarts"
readonly OTHER="serviceAccount:other@example.iam.gserviceaccount.com"
failures=0

expect() {
  local what="$1"
  shift
  if "$@"; then
    echo "ok    $what"
  else
    echo "FAIL  $what"
    sed 's/^/        /' "$work/out"
    failures=$((failures + 1))
  fi
}

# The commands the script and the stand-in need, and nothing else.
mkdir -p "$work/system" "$work/bin" "$work/state"
for tool in bash cat grep mv sed; do
  ln -s "$(command -v "$tool")" "$work/system/$tool"
done

# gcloud, over the files of $STATE: policy (role|member a line, as the script's format gives the
# flattened policy), roles (name|deleted of the project's custom roles) and rights (the custom
# role's rights, one line). $FAILS names a command ("roles create", "add-iam-policy-binding", ...)
# that fails; with $UNSEEN the policy does not show a grant just made (one not yet visible).
# $NUMBER_GIVEN is the project number answered.
cat > "$work/bin/gcloud" << 'STUB'
#!/usr/bin/env bash
echo "gcloud $*" >> "$CALLS"
[[ "$1" == --quiet ]] && shift
command="$1 $2 $3"
if [[ -n "${FAILS:-}" && "$command" == *"$FAILS"* ]]; then
  echo "ERROR: (gcloud) refused: $command" >&2
  exit 1
fi
value() {
  local name="$1"
  shift
  for argument in "$@"; do
    [[ "$argument" == --"$name"=* ]] && echo "${argument#*=}"
  done
  return 0
}
case "$command" in
  "projects describe inferno-racing-staging" | "projects describe inferno-racing-prod")
    echo "${NUMBER_GIVEN:-111111111111}"
    ;;
  "projects get-iam-policy inferno-racing-staging" | "projects get-iam-policy inferno-racing-prod")
    cat "$STATE/policy"
    ;;
  "projects add-iam-policy-binding inferno-racing-staging" | "projects add-iam-policy-binding inferno-racing-prod")
    [[ -n "${UNSEEN:-}" ]] || echo "$(value role "$@")|$(value member "$@")" >> "$STATE/policy"
    ;;
  "projects remove-iam-policy-binding inferno-racing-staging" | "projects remove-iam-policy-binding inferno-racing-prod")
    grep -v -x -F -- "$(value role "$@")|$(value member "$@")" "$STATE/policy" > "$STATE/policy.new" || true
    mv "$STATE/policy.new" "$STATE/policy"
    ;;
  "iam roles list") cat "$STATE/roles" ;;
  "iam roles describe")
    deleted=""
    grep -q '|True$' "$STATE/roles" && deleted="True"
    echo "$deleted|$(cat "$STATE/rights")"
    ;;
  "iam roles create")
    echo "projects/$(value project "$@")/roles/$4|" > "$STATE/roles"
    value permissions "$@" > "$STATE/rights"
    ;;
  "iam roles undelete") sed -i 's/|True$/|/' "$STATE/roles" ;;
  "iam roles update") value permissions "$@" > "$STATE/rights" ;;
  *)
    echo "stand-in gcloud: not expected: $*" >&2
    exit 1
    ;;
esac
STUB
chmod +x "$work/bin/"*

# A project as Google leaves it: the account holds the broad role, beside other grants (another
# account with the same role, the pipeline as owner), and there is no custom role.
fresh() {
  printf '%s|%s\n%s|%s\n%s|%s\n' "$BROAD" "$ACCOUNT" "$BROAD" "$OTHER" \
    "roles/owner" "serviceAccount:pipeline@inferno-racing-staging.iam.gserviceaccount.com" > "$work/state/policy"
  : > "$work/state/roles"
  : > "$work/state/rights"
}
# The role as make leaves it, with the rights given.
role() {
  echo "$ROLE|${2:-}" > "$work/state/roles"
  echo "$1" > "$work/state/rights"
}
grant() { echo "$1|$ACCOUNT" >> "$work/state/policy"; }
ungrant() {
  grep -v -x -F -- "$1|$ACCOUNT" "$work/state/policy" > "$work/state/policy.new" || true
  mv "$work/state/policy.new" "$work/state/policy"
}

# run ACTION ENVIRONMENT: the script, what it printed in $work/out.
run() {
  : > "$work/calls"
  CALLS="$work/calls" STATE="$work/state" PATH="$work/bin:$work/system" \
    "$HERE/trigger_rights.sh" "$1" "$2" > "$work/out" 2>&1
}
fails() { ! run "$@"; }
not() { ! "$@"; }
called() { grep --quiet --fixed-strings -- "$1" "$work/calls"; }
said() { grep --quiet --fixed-strings -- "$1" "$work/out"; }
in_policy() { grep --quiet --line-regexp --fixed-strings -- "$1" "$work/state/policy"; }
# The line number in the calls of the first call holding the text, or nothing.
line_of() { grep --line-number --fixed-strings -- "$1" "$work/calls" | head -n 1 | cut -d: -f1; }
changed_nothing() { not grep --quiet -e "add-iam-policy-binding" -e "remove-iam-policy-binding" -e "roles create" -e "roles update" -e "roles undelete" "$work/calls"; }
broad_kept() { in_policy "$BROAD|$ACCOUNT" && not called "remove-iam-policy-binding"; }

# --- make ---------------------------------------------------------------------------------------

fresh
expect "make leaves the account the narrow role alone" run make staging
case_1() { called "iam roles create triggerStarts --project=inferno-racing-staging" && called "--permissions=cloudbuild.builds.create --stage=GA" && [[ "$(cat "$work/state/rights")" == cloudbuild.builds.create ]]; }
expect "  the role is made with the one right" case_1
narrow_first() {
  local given taken
  given="$(line_of "add-iam-policy-binding inferno-racing-staging --member=$ACCOUNT --role=$ROLE --condition=None")"
  taken="$(line_of "remove-iam-policy-binding inferno-racing-staging --member=$ACCOUNT --role=$BROAD --condition=None")"
  [[ -n "$given" && -n "$taken" && "$given" -lt "$taken" ]]
}
expect "  the narrow role is granted before the broad one is taken away" narrow_first
account_alone() { in_policy "$ROLE|$ACCOUNT" && not in_policy "$BROAD|$ACCOUNT"; }
expect "  the account holds the narrow role and not the broad one" account_alone
others_kept() {
  in_policy "$BROAD|$OTHER" && in_policy "roles/owner|serviceAccount:pipeline@inferno-racing-staging.iam.gserviceaccount.com" && not called "$OTHER"
}
expect "  no other member's grant is touched or named" others_kept
expect "  it prints the command that gives the broad role back" \
  said "gcloud projects add-iam-policy-binding inferno-racing-staging --member=$ACCOUNT --role=$BROAD --condition=None"
case_2() { said "the roles of 111111111111@cloudbuild.gserviceaccount.com on the project:" && said "  $ROLE"; }
expect "  and the account's roles" case_2

expect "make again passes" run make staging
expect "  and changes nothing" changed_nothing

fresh
role "cloudbuild.builds.create" True
expect "make with the role deleted passes" run make staging
case_3() { called "iam roles undelete triggerStarts" && called "iam roles update triggerStarts --project=inferno-racing-staging --permissions=cloudbuild.builds.create" && account_alone; }
expect "  bringing it back with the one right" case_3

fresh
role "cloudbuild.builds.create storage.objects.get"
expect "make with the role holding more rights passes" run make staging
case_4() { [[ "$(cat "$work/state/rights")" == cloudbuild.builds.create ]] && not called "roles create"; }
expect "  leaving it the one right" case_4

fresh
case_5() { FAILS="roles create" fails make staging; }
expect "make fails when the role cannot be made" case_5
case_6() { broad_kept && not called "add-iam-policy-binding"; }
expect "  and leaves the broad role, granting nothing" case_6

fresh
case_7() { FAILS="add-iam-policy-binding" fails make staging; }
expect "make fails when the narrow role cannot be granted" case_7
expect "  and leaves the broad role" broad_kept

fresh
case_8() { UNSEEN=yes fails make staging; }
expect "make fails when the policy does not show the narrow role held" case_8
case_9() { broad_kept && said "is left in place"; }
expect "  and leaves the broad role, saying why" case_9

fresh
case_10() { FAILS="get-iam-policy" fails make staging; }
expect "make fails when the policy cannot be read" case_10
expect "  and leaves the broad role" broad_kept

fresh
role "cloudbuild.builds.create"
roles_unread() { FAILS="roles list" fails make staging; }
expect "make fails when the project's roles cannot be read" roles_unread
expect "  before it makes or grants anything" changed_nothing

fresh
role "cloudbuild.builds.create"
grant "$ROLE"
ungrant "$BROAD"
expect "make with the broad role already gone passes" run make staging
case_11() { changed_nothing && said "does not hold roles/cloudbuild.builds.builder"; }
expect "  and takes nothing away" case_11

fresh
expect "make in production works on production's project" run make production
case_12() { called "add-iam-policy-binding inferno-racing-prod" && called "iam roles create triggerStarts --project=inferno-racing-prod" && not called "inferno-racing-staging"; }
expect "  and names it" case_12

fresh
case_13() { NUMBER_GIVEN="(unset)" fails make staging; }
expect "a project number that is not one stops make" case_13
expect "  before anything is changed" changed_nothing

# --- check --------------------------------------------------------------------------------------

fresh
role "cloudbuild.builds.create"
grant "$ROLE"
ungrant "$BROAD"
expect "check passes when the account holds the narrow role alone" run check staging
case_14() { said "  $ROLE" && changed_nothing; }
expect "  and prints its roles, changing nothing" case_14

fresh
expect "check fails as Google leaves the project" fails check staging
case_15() { said "*** inferno-racing-staging: there is no role triggerStarts (run make) ***" && said "the account holds roles/cloudbuild.builds.builder, which it does not need" && said "the account does not hold triggerStarts (run make)"; }
expect "  loudly, naming the broad role and the missing one" case_15
expect "  and prints the account's roles, as production's owner reads them" said "  $BROAD"
expect "  changing nothing" changed_nothing

fresh
role "cloudbuild.builds.create"
grant "$ROLE"
ungrant "$BROAD"
grant "roles/storage.objectViewer"
expect "check fails when the account holds another role besides" fails check staging
expect "  naming it" said "the account holds roles/storage.objectViewer, which it does not need"

fresh
role "cloudbuild.builds.create storage.objects.get"
grant "$ROLE"
ungrant "$BROAD"
expect "check fails when the role holds more than the one right" fails check staging
expect "  naming them" said "holds other rights than cloudbuild.builds.create: cloudbuild.builds.create storage.objects.get"

fresh
role "cloudbuild.builds.create" True
grant "$ROLE"
ungrant "$BROAD"
expect "check fails when the role is deleted" fails check staging
expect "  loudly" said "the role triggerStarts is deleted"

fresh
role "cloudbuild.builds.create"
ungrant "$BROAD"
expect "check fails when the account holds neither role" fails check staging
expect "  saying no run can start" said "no triggered run can start"

case_16() { FAILS="get-iam-policy" fails check staging; }
expect "check fails when the policy cannot be read" case_16

expect "an unknown environment is refused" fails check desks
expect "an unknown action is refused" fails remove staging
expect "  before asking Google anything" not called "gcloud"

if [[ $failures -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
