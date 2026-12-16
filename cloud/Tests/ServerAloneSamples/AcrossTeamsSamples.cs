using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The file that crosses teams by design (SignInAcrossTeamsSql), each held to its account: nothing
/// of the second account's, which is a member of both teams.
/// </summary>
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
            // It does not fit the rule as written: it names no account. It is held to the address it
            // is asked about, as make-team asks it of an address no account has: it reaches B's
            // invitation to B's address, and answers no for an address no team has invited while
            // both teams' invitations to their own addresses are pending.
            Reads(SignInAcrossTeamsSql.PendingInvitationOfAddress, new Address(b.InvitedAddress), new Taken(true))
                .Or(new Address("nobody@charlie.example"), new Taken(false)),
        ];
    }
}
