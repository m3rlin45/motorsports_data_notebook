using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// Deleting an account (#434 B8; #443 K8; slice 6): the first account's memberships of both teams,
/// read and deleted, and nothing of the second account's, which is a member of both teams too; team
/// A's audit row of an invitation the account revoked, and not B's; A's owner's account deleted,
/// with what hangs on it, and B's owner's not. The revocation itself is the role change's statement
/// (ChangeRoleSamples), with no role kept.
/// </summary>
internal sealed class DeleteAccountSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var b = world.B;
        return
        [
            Reads(SignInSql.PassIsFresh, PassFreshness.Of(a.AccountPassHash), new Taken(true)).Or(PassFreshness.Of(World.MadeUp()), new Taken(false)),
            Reads(SignInSql.HoldPasskeysOfAccount, new AccountId(a.Owner), new RowId(a.Credential)),
            Reads(
                SignInAcrossTeamsSql.MembershipsOfAccountToDelete,
                new AccountId(world.First),
                new MembershipToDelete(a.Team, world.FirstMembership, world.FirstPerson, "driver"),
                new MembershipToDelete(b.Team, world.FirstMembership, world.FirstPerson, "driver")
            ),
            Writes(SignInAcrossTeamsSql.DeleteMembershipsOfAccount, new AccountId(world.First), Actor.User(world.First), 2),
            Writes(
                SignInSql.AuditRevocationByAccount,
                new AccountRevocationAudit(a.Team, Guid.CreateVersion7(), world.First, world.Invitation, "role driver"),
                1
            ),
            Writes(SignInSql.DeleteSignInUsesOfAccount, new AccountId(a.Owner), 1),
            Writes(SignInSql.DeleteAccount, new AccountId(a.Owner), 1),
        ];
    }
}
