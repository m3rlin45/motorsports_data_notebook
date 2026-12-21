using InfernoCloud.Data;

namespace InfernoCloud.Tests;

internal sealed class AcrossTeamsSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var b = world.B;
        return
        [
            // Both teams' memberships of the first account, and nothing of the second's, which is a
            // member of both teams under other ids and another role.
            Reads(
                SignInAcrossTeamsSql.TeamsOfAccount,
                new AccountId(world.First),
                new TeamOfAccount(a.Team, "alpha", "driver"),
                new TeamOfAccount(b.Team, "bravo", "driver")
            ),
            Reads(
                SignInAcrossTeamsSql.LiveMembershipsOfAccount,
                new AccountId(world.First),
                new MembershipOfAccount(a.Team, world.FirstMembership),
                new MembershipOfAccount(b.Team, world.FirstMembership)
            ),
            Reads(SignInAcrossTeamsSql.PendingInvitationOfAddress, new Address(b.InvitedAddress), new Taken(true))
                .Or(new Address("nobody@charlie.example"), new Taken(false)),
        ];
    }
}
