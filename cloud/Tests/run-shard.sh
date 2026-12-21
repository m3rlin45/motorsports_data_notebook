#!/usr/bin/env bash
set -euo pipefail

# Balance against elapsed CI timings. Each entry lists class names or Class.Method prefixes.
# The first matching shard owns the test so the larger theories can run apart from the rest
# of their classes. The final shard covers everything else, including the release checks and
# any newly added classes.
groups=(
  'ServerAloneTests PolicyTests.AnInstanceWithTheSupportDeletionTakesTheOutboxsTimeInOneDeploy
   AuditAgeLockTests SupportAgeLockTests'
  'PolicyTests.AChangeToTeamAccessByHandIsPutBackByTheGuardAndFailsTheRun SupportReaderAloneTests
   SupportGrantTests SweepTests AuditActorTests'
  'SupportReaderLoginTests PasskeyLockTests PasskeyApiTests
   PolicyTests.AChangeOfRoleOfTheReleaseBeforeMeetsTheAdminsCheck RemoveMemberLockTests'
  'CatalogTests.AnUnlistedRoleSchemaOrRelationKeepsTheReleaseFromBeingCommitted MembersApiTests
   BreakGlassLockTests TeamDatabaseTests ClearAddressTests'
  'CatalogTests.AnUnlistedFunctionOrGrantKeepsTheReleaseFromBeingCommitted
   PolicyTests.ATransactionOfTheReleaseBeforeMeetsTheUpgrade EnrolmentTests SupportLockTests AuditAgeTests'
  'OperatorActionTests GuardTests MasterApiTests TestClusterTests SweepBoundLockTests
   PolicyTests.AnInstanceWithTheAuditDeletionTakesTheDeletionOfOldSupportEntriesInOneDeploy'
  'PolicyTests.AnInstanceAt StatementCheckTests DeclareAgeTests SignInAgeLockTests
   PolicyTests.AnInstanceWithTheOutboxsTimeTakesTheDeletionOfOldSignInsInOneDeploy BeginLimitTests'
  'DeleteAccountLockTests MigratorTests AcceptExistingApiTests
   PolicyTests.ARehearsalFromEmptyInASecondDatabaseLeavesTheRealOneAsItWas SweepBoundTests'
  'ChangeRoleTests AddressChangeApiTests SignInTablesTests DatabaseAloneTests
   PolicyTests.AnInstanceOfTheReleaseBeforeTakesTheColumnsOfAMembershipAndASignInInOneDeploy
   DeclareAgeApiTests'
  'HandOverLockTests InviteMemberApiTests MembersTablesTests
   PolicyTests.AnInstanceTakesTheBoundsOfTheSweepsDeletesInOneDeploy MakeTeamTests'
  'SignInTests WebApiTests AddressChangeLockTests SupportEntryTests
   PolicyTests.AnInstanceWithTheClearingTakesTheDeletionOfOldAuditEntriesInOneDeploy'
  'TeamDeletionTests RecoveryApiTests BreakGlassTests SupportAgeTests ClearAddressLockTests SignInAgeTests'
  'GuardEntryTests CatalogTests.AnUnlistedPolicyConstraintOrGrantKeepsTheReleaseFromBeingCommitted
   AuditLogApiTests AcceptExistingLockTests MembersLockTests OperatorAgeTests'
  'AddressChangeTests PolicyTests.AChangeToSupportAndSignInAccessByHandIsPutBackByTheGuardAndFailsTheRun
   RevokeInvitationApiTests MembershipTests RemoveMemberApiTests OperatorAgeLockTests'
  'HandOverTests MigrationTextTests RecoveryTests InviteMemberLockTests RecoveryLockTests JobRunTests'
  'PolicyTests'
  'CatalogTests SweepLockTests ChangeRoleLockTests DeleteAccountApiTests'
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
