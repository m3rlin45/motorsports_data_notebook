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
            // Everyone's, of both teams.
            Reads(SignInAcrossTeamsSql.EndEverySignIn, None.Value, new RowId(a.SignIn), new RowId(b.SignIn)),
            Reads(SignInAcrossTeamsSql.RemoveEveryPass, None.Value, new RowId(a.TeamPass), new RowId(b.TeamPass)),
            Reads(SignInAcrossTeamsSql.EndEveryCode, None.Value, new RowId(a.Code), new RowId(b.Code)),
            Reads(SignInAcrossTeamsSql.RevokeEveryDevice, None.Value, new UploadDeviceAt(a.Team, world.Device), new UploadDeviceAt(b.Team, world.Device)),
        ];
    }
}
