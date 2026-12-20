#!/usr/bin/env bash
set -euo pipefail

# Balance against elapsed CI timings. Each entry lists class names or Class.Method selectors.
# The first matching shard owns the test so the larger theories can run apart from the rest
# of their classes. The final shard covers everything else, including the release checks and
# any newly added classes.
groups=(
  'PolicyTests.AChangeToTeamAccessByHandIsPutBackByTheGuardAndFailsTheRun StatementCheckTests'
  'MigrationTextTests TeamDeletionTests SupportLockTests MembersApiTests'
  'AddressChangeApiTests SupportReaderLoginTests SweepLockTests AuditActorTests'
  'WebApiTests PasskeyLockTests MigratorTests RemoveMemberLockTests'
  'CatalogTests.AnUnlistedRoleSchemaOrRelationKeepsTheReleaseFromBeingCommitted SweepTests MembershipTests OperatorAgeLockTests'
  'SignInApiTests RecoveryTests ChangeRoleLockTests SupportGrantTests RemoveMemberApiTests'
  'PolicyTests.AChangeToSupportAndSignInAccessByHandIsPutBackByTheGuardAndFailsTheRun SupportReaderAloneTests HandOverTests DeclareAgeApiTests RecoveryLockTests'
  'CatalogTests.AnUnlistedPolicyConstraintOrGrantKeepsTheReleaseFromBeingCommitted GuardEntryTests AddressChangeTests OperatorAgeTests DeleteAccountApiTests'
  'OperatorActionTests MakeTeamTests AcceptExistingApiTests RevokeInvitationApiTests'
  'DatabaseAloneTests DeleteAccountLockTests AddressChangeLockTests InviteMemberApiTests BeginLimitTests'
  'ServerAloneTests SignInTests EnrolmentTests BreakGlassLockTests TeamDatabaseTests'
  'ClearAddressLockTests HandOverLockTests InviteMemberLockTests ChangeRoleTests MembersLockTests'
  'DeclareAgeTests SignInTablesTests RecoveryApiTests BreakGlassTests'
  'PolicyTests.AnInstanceTakesTheBoundsOfTheSweepsDeletesInOneDeploy
   PolicyTests.AnInstanceWithTheClearingTakesTheDeletionOfOldAuditEntriesInOneDeploy
   PolicyTests.AnInstanceWithTheAuditDeletionTakesTheDeletionOfOldSupportEntriesInOneDeploy
   PolicyTests.AnInstanceWithTheSupportDeletionTakesTheOutboxsTimeInOneDeploy
   PolicyTests.AnInstanceWithTheOutboxsTimeTakesTheDeletionOfOldSignInsInOneDeploy
   PolicyTests.AnInstanceOfTheReleaseBeforeTakesTheColumnsOfAMembershipAndASignInInOneDeploy
   AuditAgeTests AuditAgeLockTests AuditLogApiTests JobRunTests'
  'CatalogTests.AnUnlistedFunctionOrGrantKeepsTheReleaseFromBeingCommitted CatalogTests MembersTablesTests GuardTests ClearAddressTests'
  'SweepBoundTests SweepBoundLockTests SignInAgeTests SignInAgeLockTests SupportAgeTests SupportAgeLockTests PasskeyApiTests'
  'PolicyTests'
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
