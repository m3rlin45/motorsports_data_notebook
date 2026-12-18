using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The members page (#434 B4, B9; slice 6): who acts, the team's lock, and what the page shows.
/// In team A the owner and the first account are live members (the second's person is removed
/// there), and the invitation is pending, made by the owner.
/// </summary>
internal sealed class MembersSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var owner = new ActingMemberRow(world.OwnerMembership, world.OwnerPerson, "owner", false);
        // Oldest first, then by id: the world's memberships are written at one instant.
        MemberRow[] members =
        [
            .. new[]
            {
                new MemberRow(world.OwnerMembership, "Owner of alpha", "owner", false, a.OwnerAddress, null, null, world.When, null, false, null),
                new MemberRow(world.FirstMembership, "First member of alpha", "driver", false, "first@members.example", null, null, null, null, false, null),
            }.OrderBy(row => row.Id),
        ];
        var invited = new PendingInvitationRow(world.Invitation, a.InvitedAddress, "driver", false, false, "Invited to alpha", world.OwnerPerson, "Owner of alpha", world.Later);
        return
        [
            Reads(SignInSql.ActingMember, new MemberAt(a.Team, a.Owner), owner),
            Reads(SignInSql.HoldActingMember, new MemberAt(a.Team, a.Owner), owner),
            Reads(SignInSql.HoldTeam, new TeamAt(a.Team), new RowId(world.OwnerMembership)),
            Reads(SignInSql.MembersOfTeam, new TeamAt(a.Team), members),
            Reads(SignInSql.PendingInvitations, new TeamAt(a.Team), invited),
            Reads(SignInSql.PendingInvitationsBy, new InvitationsBy(a.Team, world.OwnerPerson), invited),
        ];
    }
}
