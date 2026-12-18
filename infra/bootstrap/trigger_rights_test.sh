#!/usr/bin/env bash
# Tests trigger_rights.sh against a stand-in for gcloud: that the old Cloud Build account is given
# the narrow role before the broad one is taken away, and never loses the broad one when the
# narrow one is not shown held; that a second run changes nothing; that nothing but the account's
# own grants is touched; that a read that fails stops it; and that check fails loudly on every
# grant but the one. A stand-in proves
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

# gcloud, over the files of $STATE: policy (role|member|condition a line, as the script's format
# gives the flattened policy, the condition "conditional" or nothing), roles (name|deleted of the
# project's custom roles), rights (the custom role's rights, one line) and stage (its stage).
# $FAILS names a command ("roles create", "add-iam-policy-binding", ...) that fails; with $UNSEEN
# the policy does not show a grant just made (one not yet visible); with $POLICY_READS the policy
# is read that many times and then fails. $NUMBER_GIVEN is the project number answered.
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
    echo read >> "$STATE/reads"
    if [[ -n "${POLICY_READS:-}" && "$(grep -c . "$STATE/reads")" -gt "$POLICY_READS" ]]; then
      echo "ERROR: (gcloud) refused: $command" >&2
      exit 1
    fi
    cat "$STATE/policy"
    ;;
  # The script grants and takes away only without a condition.
  "projects add-iam-policy-binding inferno-racing-staging" | "projects add-iam-policy-binding inferno-racing-prod")
    [[ "$(value condition "$@")" == None ]] || exit 1
    [[ -n "${UNSEEN:-}" ]] || echo "$(value role "$@")|$(value member "$@")|" >> "$STATE/policy"
    ;;
  "projects remove-iam-policy-binding inferno-racing-staging" | "projects remove-iam-policy-binding inferno-racing-prod")
    [[ "$(value condition "$@")" == None ]] || exit 1
    grep -v -x -F -- "$(value role "$@")|$(value member "$@")|" "$STATE/policy" > "$STATE/policy.new" || true
    mv "$STATE/policy.new" "$STATE/policy"
    ;;
  "iam roles list") cat "$STATE/roles" ;;
  "iam roles describe")
    deleted=""
    grep -q '|True$' "$STATE/roles" && deleted="True"
    echo "$deleted|$(cat "$STATE/stage")|$(cat "$STATE/rights")"
    ;;
  "iam roles create")
    echo "projects/$(value project "$@")/roles/$4|" > "$STATE/roles"
    value permissions "$@" > "$STATE/rights"
    value stage "$@" > "$STATE/stage"
    ;;
  "iam roles undelete") sed -i 's/|True$/|/' "$STATE/roles" ;;
  "iam roles update")
    [[ -z "$(value permissions "$@")" ]] || value permissions "$@" > "$STATE/rights"
    [[ -z "$(value stage "$@")" ]] || value stage "$@" > "$STATE/stage"
    ;;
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
  printf '%s|%s|\n%s|%s|\n%s|%s|\n' "$BROAD" "$ACCOUNT" "$BROAD" "$OTHER" \
    "roles/owner" "serviceAccount:pipeline@inferno-racing-staging.iam.gserviceaccount.com" > "$work/state/policy"
  : > "$work/state/roles"
  : > "$work/state/rights"
  : > "$work/state/stage"
  : > "$work/state/reads"
}
# role RIGHTS [DELETED [STAGE]]: the role, with the rights given, at stage GA unless another is.
role() {
  echo "$ROLE|${2:-}" > "$work/state/roles"
  echo "$1" > "$work/state/rights"
  echo "${3:-GA}" > "$work/state/stage"
}
# grant ROLE [CONDITION]: the account is granted the role, without a condition unless one is given.
grant() { echo "$1|$ACCOUNT|${2:-}" >> "$work/state/policy"; }
ungrant() {
  grep -v -x -F -- "$1|$ACCOUNT|" "$work/state/policy" > "$work/state/policy.new" || true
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
# in_policy ROLE|MEMBER: the policy grants it, without a condition.
in_policy() { grep --quiet --line-regexp --fixed-strings -- "$1|" "$work/state/policy"; }
# The line number in the calls of the first call holding the text, or nothing.
line_of() { grep --line-number --fixed-strings -- "$1" "$work/calls" | head -n 1 | cut -d: -f1; }
changed_nothing() { not grep --quiet -e "add-iam-policy-binding" -e "remove-iam-policy-binding" -e "roles create" -e "roles update" -e "roles undelete" "$work/calls"; }
broad_kept() { in_policy "$BROAD|$ACCOUNT" && not called "remove-iam-policy-binding"; }

# --- make ---------------------------------------------------------------------------------------

fresh
expect "make leaves the account the narrow role alone" run make staging
case_1() { called "iam roles create triggerStarts --project=inferno-racing-staging" && called "--permissions=cloudbuild.builds.create --stage=GA" && [[ "$(cat "$work/state/rights")" == cloudbuild.builds.create ]]; }
expect "  the role is made with the one right, at stage GA" case_1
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
role "cloudbuild.builds.create" True DISABLED
expect "make with the role deleted passes" run make staging
case_3() { called "iam roles undelete triggerStarts" && called "iam roles update triggerStarts --project=inferno-racing-staging --permissions=cloudbuild.builds.create --stage=GA" && [[ "$(cat "$work/state/stage")" == GA ]] && account_alone; }
expect "  bringing it back at stage GA with the one right" case_3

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
described_unread() { FAILS="roles describe" fails make staging; }
expect "make fails when the role is there and cannot be read" described_unread
case_17() { changed_nothing && said "inferno-racing-staging: the role triggerStarts could not be read" && not said "held"; }
expect "  saying so, before it changes anything" case_17

fresh
role "cloudbuild.builds.create" "" DISABLED
expect "make with the role disabled passes" run make staging
case_18() { called "iam roles update triggerStarts --project=inferno-racing-staging --permissions=cloudbuild.builds.create --stage=GA" && [[ "$(cat "$work/state/stage")" == GA ]] && account_alone && said "was at stage DISABLED"; }
expect "  putting it at stage GA" case_18

fresh
role "cloudbuild.builds.create"
grant "$ROLE" conditional
expect "make with the narrow role granted under a condition passes" run make staging
case_19() { called "add-iam-policy-binding inferno-racing-staging --member=$ACCOUNT --role=$ROLE --condition=None" && account_alone && grep --quiet --line-regexp --fixed-strings -- "$ROLE|$ACCOUNT|conditional" "$work/state/policy"; }
expect "  granting it without one, and leaving the conditional grant" case_19
expect "  which it prints as such" said "  $ROLE (under a condition)"

fresh
grant "$BROAD" conditional
expect "make with the broad role granted under a condition too passes" run make staging
case_26() { account_alone && grep --quiet --line-regexp --fixed-strings -- "$BROAD|$ACCOUNT|conditional" "$work/state/policy" && said "  $BROAD (under a condition)"; }
expect "  taking away the grant without one, leaving and printing the other" case_26
case_27() { fails check staging && said "holds $BROAD (under a condition), which it does not need (take it away: make leaves a grant under a condition)"; }
expect "  which check then fails on, saying make leaves it" case_27

fresh
case_20() { POLICY_READS=2 fails make staging; }
expect "make fails when the policy cannot be read at the end" case_20
case_21() { said "--role=$BROAD --condition=None" && said "the project's policy could not be read" && not said "  none"; }
expect "  printing the command that gives the broad role back, and no roles" case_21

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
case_15() { said "*** inferno-racing-staging: there is no role triggerStarts (run make) ***" && said "the account holds roles/cloudbuild.builds.builder, which it does not need" && said "the account does not hold triggerStarts without a condition (run make)"; }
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
expect "  saying no run is sure to start" said "no triggered run is sure to start"

fresh
role "cloudbuild.builds.create" "" DISABLED
grant "$ROLE"
ungrant "$BROAD"
expect "check fails when the role is disabled" fails check staging
expect "  loudly" said "*** inferno-racing-staging: the role triggerStarts is at stage DISABLED, not GA"

fresh
role "cloudbuild.builds.create"
grant "$ROLE" conditional
ungrant "$BROAD"
expect "check fails when the narrow role is granted only under a condition" fails check staging
case_22() { said "the account holds $ROLE (under a condition), which it does not need" && said "holds neither triggerStarts nor roles/cloudbuild.builds.builder without a condition"; }
expect "  naming the grant and the missing one" case_22

fresh
role "cloudbuild.builds.create"
grant "$ROLE"
ungrant "$BROAD"
case_23() { FAILS="roles describe" fails check staging; }
expect "check fails when the role cannot be read" case_23
case_24() { said "the role triggerStarts could not be read" && not said "other rights" && not said "the account holds triggerStarts alone"; }
expect "  saying so, and nothing else of the role" case_24

case_16() { FAILS="get-iam-policy" fails check staging; }
expect "check fails when the policy cannot be read" case_16
case_25() { said "the project's policy could not be read" && not said "  none"; }
expect "  saying so, and printing no roles" case_25

expect "an unknown environment is refused" fails check desks
expect "an unknown action is refused" fails remove staging
expect "  before asking Google anything" not called "gcloud"

if [[ $failures -gt 0 ]]; then
  echo "${failures} check(s) failed"
  exit 1
fi
echo "every check passed"
