#!/usr/bin/env bash
set -euo pipefail

# Balance against elapsed CI timings. Each entry lists class names or Class.Method prefixes.
# The first matching shard owns the test so the larger theories can run apart from the rest
# of their classes. The final shard covers everything else, including the release checks and
# any newly added classes.
groups=(
  'TeamDeletionTests InviteMemberApiTests AcceptExistingLockTests
   PolicyTests.AnInstanceWithTheAuditDeletionTakesTheDeletionOfOldSupportEntriesInOneDeploy
   PolicyTests.AChangeOfRoleOfTheReleaseBeforeMeetsTheAdminsCheck'
  'AddressChangeTests PolicyTests.ATransactionOfTheReleaseBeforeMeetsTheUpgrade EnrolmentTests
   ClearAddressLockTests PolicyTests.AnInstanceWithTheOutboxsTimeTakesTheDeletionOfOldSignInsInOneDeploy
   MembersLockTests'
  'MigrationTextTests RecoveryTests SweepBoundTests
   PolicyTests.AnInstanceOfTheReleaseBeforeTakesTheColumnsOfAMembershipAndASignInInOneDeploy
   PasskeyLockTests'
  'ServerAloneTests SweepBoundLockTests RemoveMemberLockTests JobRunTests'
  'SupportReaderLoginTests TestClusterTests RecoveryLockTests AuditActorTests'
  'CatalogTests.AnUnlistedRoleSchemaOrRelationKeepsTheReleaseFromBeingCommitted
   PolicyTests.ARehearsalFromEmptyInASecondDatabaseLeavesTheRealOneAsItWas RemoveMemberApiTests'
  'PolicyTests.AChangeToTeamAccessByHandIsPutBackByTheGuardAndFailsTheRun
   PolicyTests.AnInstanceWithTheSupportDeletionTakesTheOutboxsTimeInOneDeploy ClearAddressTests
   ChangeRoleLockTests'
  'PolicyTests.AnInstanceAt MembershipTests DeclareAgeTests'
  'CatalogTests.AnUnlistedFunctionOrGrantKeepsTheReleaseFromBeingCommitted SupportReaderAloneTests
   SupportAgeTests TeamDatabaseTests'
  'GuardEntryTests SignInTablesTests
   PolicyTests.AnInstanceWithTheClearingTakesTheDeletionOfOldAuditEntriesInOneDeploy SupportAgeLockTests
   AuditLogApiTests'
  'PolicyTests.AChangeToSupportAndSignInAccessByHandIsPutBackByTheGuardAndFailsTheRun
   RevokeInvitationApiTests SupportEntryTests InviteMemberLockTests DeleteAccountApiTests'
  'AddressChangeLockTests PolicyTests.AnInstanceTakesTheBoundsOfTheSweepsDeletesInOneDeploy
   OperatorActionTests SweepLockTests'
  'HandOverTests WebApiTests AuditAgeTests BeginLimitTests MembersApiTests'
  'HandOverLockTests MigratorTests BreakGlassTests SupportLockTests MakeTeamTests'
  'DeleteAccountLockTests GuardTests AcceptExistingApiTests AuditAgeLockTests DeclareAgeApiTests'
  'AddressChangeApiTests MembersTablesTests SignInAgeLockTests OperatorAgeLockTests SignInTests'
  'CatalogTests.AnUnlistedPolicyConstraintOrGrantKeepsTheReleaseFromBeingCommitted RecoveryApiTests
   MasterApiTests SweepTests'
  'ChangeRoleTests BreakGlassLockTests DatabaseAloneTests StatementCheckTests OperatorAgeTests'
  'PolicyTests'
  'CatalogTests SupportGrantTests PasskeyApiTests SignInAgeTests'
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
