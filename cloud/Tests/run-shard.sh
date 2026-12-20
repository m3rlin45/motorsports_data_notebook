#!/usr/bin/env bash
set -euo pipefail

# Balance against elapsed CI timings. Each entry lists class names or Class.Method prefixes.
# The first matching shard owns the test so the larger theories can run apart from the rest
# of their classes. The final shard covers everything else, including the release checks and
# any newly added classes.
groups=(
  'CatalogTests.AnUnlistedRoleSchemaOrRelationKeepsTheReleaseFromBeingCommitted'
  'GuardTests.AStatementOfTheRunnersPastItsLimitIsCancelledAndAnIdleTransactionEnded MasterApiTests SignInAgeLockTests'
  'PolicyTests.AChangeToSupportAndSignInAccessByHandIsPutBackByTheGuardAndFailsTheRun DeleteAccountApiTests
   PolicyTests.AnInstanceWithTheSupportDeletionTakesTheOutboxsTimeInOneDeploy SupportGrantTests'
  'PolicyTests.AChangeToTeamAccessByHandIsPutBackByTheGuardAndFailsTheRun'
  'OperatorActionTests AcceptExistingApiTests'
  'HandOverLockTests InviteMemberLockTests MakeTeamTests OperatorAgeTests'
  'PolicyTests.AnInstanceAt SweepLockTests ClearAddressLockTests SupportAgeLockTests'
  'DeclareAgeTests AuditLogApiTests SupportEntryTests SupportAgeTests'
  'GuardEntryTests AcceptExistingLockTests SweepBoundLockTests RemoveMemberLockTests
   PolicyTests.AChangeOfRoleOfTheReleaseBeforeMeetsTheAdminsCheck'
  'CatalogTests.AnUnlistedFunctionOrGrantKeepsTheReleaseFromBeingCommitted TestClusterTests'
  'InviteMemberApiTests MigrationTextTests SweepBoundTests AuditAgeTests ChangeRoleLockTests'
  'AddressChangeApiTests RecoveryApiTests BreakGlassTests RemoveMemberApiTests MembersLockTests'
  'SupportReaderLoginTests'
  'CatalogTests.AnUnlistedPolicyConstraintOrGrantKeepsTheReleaseFromBeingCommitted
   PolicyTests.ARehearsalFromEmptyInASecondDatabaseLeavesTheRealOneAsItWas JobRunTests'
  'HandOverTests RecoveryTests DeclareAgeApiTests
   PolicyTests.AnInstanceWithTheAuditDeletionTakesTheDeletionOfOldSupportEntriesInOneDeploy'
  'ServerAloneTests'
  'SupportReaderAloneTests DeleteAccountLockTests ClearAddressTests
   PolicyTests.AnInstanceTakesTheBoundsOfTheSweepsDeletesInOneDeploy OperatorAgeLockTests'
  'TeamDeletionTests MembershipTests SupportLockTests RecoveryLockTests SignInAgeTests
   PolicyTests.AnInstanceWithTheClearingTakesTheDeletionOfOldAuditEntriesInOneDeploy'
  'SweepTests PolicyTests.ATransactionOfTheReleaseBeforeMeetsTheUpgrade BreakGlassLockTests'
  'DatabaseAloneTests GuardTests EnrolmentTests AuditAgeLockTests
   PolicyTests.AnInstanceOfTheReleaseBeforeTakesTheColumnsOfAMembershipAndASignInInOneDeploy'
  'PasskeyLockTests RevokeInvitationApiTests BeginLimitTests TeamDatabaseTests
   PolicyTests.AnInstanceWithTheOutboxsTimeTakesTheDeletionOfOldSignInsInOneDeploy'
  'AddressChangeTests StatementCheckTests AddressChangeLockTests'
  'ChangeRoleTests PasskeyApiTests WebApiTests MigratorTests'
  'PolicyTests'
  'CatalogTests MembersTablesTests AuditActorTests'
  'SignInTests SignInTablesTests MembersApiTests'
)

readonly shard_count=$((${#groups[@]} + 1))
if [[ ${CI_SHARD_COUNT:-$shard_count} != "$shard_count" ]]; then
  echo "The CI matrix has $CI_SHARD_COUNT shards, but this script defines $shard_count." >&2
  exit 2
fi
if [[ ! ${1:-} =~ ^[1-9][0-9]?$ ]] || (( $1 > shard_count )); then
  echo "Usage: $0 SHARD (1 to $shard_count) [--assembly PATH] [dotnet test options]" >&2
  exit 2
fi
shard=$1
shift
test_target=InfernoCloud.slnx
if [[ ${1:-} == --assembly ]]; then
  test_target=${2:?Missing path to the test assembly.}
  shift 2
fi

filter=""
for (( i = 0; i < shard && i < ${#groups[@]}; i++ )); do
  include=""
  read -r -a selectors <<< "${groups[i]//$'\n'/ }"
  for selector in "${selectors[@]}"; do
    name=".$selector"
    if [[ $selector != *.* ]]; then name+=.; fi
    if (( i + 1 == shard )); then
      include+="${include:+|}FullyQualifiedName~$name"
    else
      filter+="${filter:+&}FullyQualifiedName!~$name"
    fi
  done
  if [[ -n $include ]]; then filter+="${filter:+&}($include)"; fi
done

exec dotnet test "$test_target" --filter "$filter" "$@"
