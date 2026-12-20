#!/usr/bin/env bash
set -euo pipefail

# Balance against elapsed CI timings. Each entry lists class names or Class.Method prefixes.
# The first matching shard owns the test so the larger theories can run apart from the rest
# of their classes. The final shard covers everything else, including the release checks and
# any newly added classes.
groups=(
  'AddressChangeApiTests DeleteAccountApiTests ChangeRoleLockTests'
  'CatalogTests.AnUnlistedRoleSchemaOrRelationKeepsTheReleaseFromBeingCommitted InviteMemberApiTests
   EnrolmentTests StatementCheckTests
   PolicyTests.AnInstanceWithTheOutboxsTimeTakesTheDeletionOfOldSignInsInOneDeploy'
  'GuardTests.AStatementOfTheRunnersPastItsLimitIsCancelledAndAnIdleTransactionEnded SupportGrantTests
   ClearAddressTests DeclareAgeApiTests'
  'PolicyTests.AChangeToTeamAccessByHandIsPutBackByTheGuardAndFailsTheRun RecoveryTests BeginLimitTests
   PolicyTests.AnInstanceOfTheReleaseBeforeTakesTheColumnsOfAMembershipAndASignInInOneDeploy JobRunTests'
  'SupportReaderLoginTests SignInTablesTests SupportEntryTests SweepLockTests
   PolicyTests.AnInstanceWithTheSupportDeletionTakesTheOutboxsTimeInOneDeploy'
  'PolicyTests.AChangeToSupportAndSignInAccessByHandIsPutBackByTheGuardAndFailsTheRun MigratorTests
   PolicyTests.ATransactionOfTheReleaseBeforeMeetsTheUpgrade RemoveMemberApiTests SupportLockTests
   OperatorAgeLockTests'
  'PolicyTests.AnInstanceAt ChangeRoleTests BreakGlassTests
   PolicyTests.AnInstanceTakesTheBoundsOfTheSweepsDeletesInOneDeploy
   PolicyTests.ARehearsalFromEmptyInASecondDatabaseLeavesTheRealOneAsItWas
   PolicyTests.AnInstanceWithTheAuditDeletionTakesTheDeletionOfOldSupportEntriesInOneDeploy'
  'ServerAloneTests RecoveryApiTests GuardEntryTests DeleteAccountLockTests MembersLockTests RecoveryLockTests
   AuditActorTests'
  'SweepTests DatabaseAloneTests RevokeInvitationApiTests PasskeyLockTests AcceptExistingApiTests SignInAgeTests
   OperatorAgeTests'
  'OperatorActionTests TeamDeletionTests AddressChangeTests SignInTests BreakGlassLockTests SupportAgeLockTests
   AuditAgeLockTests'
  'CatalogTests.AnUnlistedPolicyConstraintOrGrantKeepsTheReleaseFromBeingCommitted SupportReaderAloneTests
   HandOverTests SupportAgeTests TeamDatabaseTests ClearAddressLockTests'
  'MigrationTextTests HandOverLockTests AddressChangeLockTests MembersApiTests
   PolicyTests.AChangeOfRoleOfTheReleaseBeforeMeetsTheAdminsCheck SweepBoundLockTests'
  'CatalogTests.AnUnlistedFunctionOrGrantKeepsTheReleaseFromBeingCommitted GuardTests AuditLogApiTests
   MembersTablesTests SweepBoundTests MembershipTests SignInAgeLockTests'
  'DeclareAgeTests PasskeyApiTests CatalogTests SignInApiTests InviteMemberLockTests
   PolicyTests.AnInstanceWithTheClearingTakesTheDeletionOfOldAuditEntriesInOneDeploy AuditAgeTests'
  'PolicyTests WebApiTests AcceptExistingLockTests RemoveMemberLockTests MakeTeamTests'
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
