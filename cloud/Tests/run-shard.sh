#!/usr/bin/env bash
set -euo pipefail

# Balance against elapsed CI timings. Each entry lists class names or Class.Method prefixes.
# The first matching shard owns the test so the larger theories can run apart from the rest
# of their classes. The final shard covers everything else, including the release checks and
# any newly added classes.
groups=(
  'PolicyTests.AChangeToTeamAccessByHandIsPutBackByTheGuardAndFailsTheRun'
  'MigrationTextTests'
  'SupportReaderLoginTests'
  'CatalogTests.AnUnlistedRoleSchemaOrRelationKeepsTheReleaseFromBeingCommitted'
  'GuardTests'
  'AddressChangeApiTests AuditActorTests OperatorAgeLockTests'
  'MembersApiTests DeleteAccountApiTests PolicyTests.AnInstanceAt'
  'PolicyTests.AChangeToSupportAndSignInAccessByHandIsPutBackByTheGuardAndFailsTheRun MembersLockTests
   PolicyTests.AnInstanceWithTheAuditDeletionTakesTheDeletionOfOldSupportEntriesInOneDeploy MembersTablesTests'
  'ChangeRoleLockTests CatalogTests.AnUnlistedPolicyConstraintOrGrantKeepsTheReleaseFromBeingCommitted
   AcceptExistingApiTests ChangeRoleTests'
  'ClearAddressLockTests PolicyTests.AnInstanceTakesTheBoundsOfTheSweepsDeletesInOneDeploy
   PolicyTests.AnInstanceOfTheReleaseBeforeTakesTheColumnsOfAMembershipAndASignInInOneDeploy ClearAddressTests'
  'RecoveryLockTests BreakGlassLockTests RecoveryApiTests AuditAgeLockTests
   CatalogTests.AnUnlistedFunctionOrGrantKeepsTheReleaseFromBeingCommitted'
  'SupportLockTests SweepTests RevokeInvitationApiTests DeleteAccountLockTests
   PolicyTests.AnInstanceWithTheOutboxsTimeTakesTheDeletionOfOldSignInsInOneDeploy'
  'OperatorActionTests BeginLimitTests DeclareAgeTests
   PolicyTests.AnInstanceWithTheSupportDeletionTakesTheOutboxsTimeInOneDeploy SignInAgeTests SupportAgeTests'
  'SweepLockTests SupportReaderAloneTests OperatorAgeTests ServerAloneTests SignInTablesTests'
  'TeamDeletionTests GuardEntryTests AddressChangeLockTests EnrolmentTests
   PolicyTests.AnInstanceWithTheClearingTakesTheDeletionOfOldAuditEntriesInOneDeploy SweepBoundTests'
  'MembershipTests SignInApiTests HandOverTests SignInTests AuditAgeTests
   PolicyTests.AChangeOfRoleOfTheReleaseBeforeMeetsTheAdminsCheck'
  'RemoveMemberLockTests AddressChangeTests HandOverLockTests InviteMemberLockTests PasskeyApiTests
   PolicyTests.ARehearsalFromEmptyInASecondDatabaseLeavesTheRealOneAsItWas'
  'MigratorTests SupportGrantTests DatabaseAloneTests BreakGlassTests SupportAgeLockTests
   PolicyTests.ATransactionOfTheReleaseBeforeMeetsTheUpgrade'
  'WebApiTests PasskeyLockTests DeclareAgeApiTests AuditLogApiTests SweepBoundLockTests SignInAgeLockTests'
  'RemoveMemberApiTests TeamDatabaseTests PolicyTests'
  'StatementCheckTests RecoveryTests MakeTeamTests InviteMemberApiTests JobRunTests CatalogTests'
)

readonly shard_count=$((${#groups[@]} + 1))
if [[ ${CI_SHARD_COUNT:-$shard_count} != "$shard_count" ]]; then
  echo "The CI matrix has $CI_SHARD_COUNT shards, but this script defines $shard_count." >&2
  exit 2
fi
if [[ ! ${1:-} =~ ^[1-9][0-9]?$ ]] || (( $1 > shard_count )); then
  echo "Usage: $0 SHARD (1 to $shard_count) [dotnet test options]" >&2
  exit 2
fi
shard=$1
shift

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

exec dotnet test InfernoCloud.slnx --filter "$filter" "$@"
