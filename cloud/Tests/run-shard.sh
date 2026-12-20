#!/usr/bin/env bash
set -euo pipefail

# Balance against elapsed CI timings. Each entry lists class names or Class.Method selectors.
# The first matching shard owns the test so the two large methods can run apart from the rest
# of their classes. The final shard covers everything else, including any newly added classes.
groups=(
  'CatalogTests.AThingOnNoListKeepsTheReleaseFromBeingCommitted'
  'PolicyTests.AChangeByHandIsPutBackByTheGuardAndFailsTheRun ServerAloneTests InviteMemberLockTests ChangeRoleLockTests MembersLockTests'
  'WebApiTests DeleteAccountLockTests GuardTests'
  'OperatorActionTests PasskeyLockTests TeamDeletionLockTests RevokeInvitationApiTests'
  'SignInTablesTests SupportReaderLoginTests BreakGlassTests RemoveMemberLockTests BeginLimitTests'
  'SignInApiTests HandOverLockTests SupportGrantTests InviteMemberTests'
  'PolicyTests SweepTests MigratorTests SupportLockTests TeamDatabaseTests'
  'SignInTests MembersTablesTests StatementCheckTests OperatorAgeTests'
  'AddressChangeApiTests AcceptExistingApiTests PasskeyApiTests DeclareAgeApiTests'
  'MigrationTextTests RecoveryApiTests TeamDeletionTests BreakGlassLockTests ClearAddressTests'
  'DatabaseAloneTests RecoveryTests AddressChangeLockTests SweepLockTests'
  'SupportReaderAloneTests CatalogTests MembershipTests RemoveMemberApiTests'
  'GuardEntryTests ClearAddressLockTests InviteMemberApiTests OperatorAgeLockTests DeleteAccountApiTests'
  'EnrolmentTests AddressChangeTests ChangeRoleTests RecoveryLockTests MembersApiTests'
  'MakeTeamTests DeclareAgeTests HandOverTests AuditActorTests'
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
  read -r -a selectors <<< "${groups[i]}"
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
