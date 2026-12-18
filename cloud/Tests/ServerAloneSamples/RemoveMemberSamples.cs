using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// Removing a member (#434 B4, B8; #443 K8; slice 6): the membership read, removed by the owner's
/// person, and the account's ways in to team A ended (the owner's own, which are the world's), with
/// the pending invitation that names its person revoked (the world has none to the owner's address).
/// </summary>
internal sealed class RemoveMemberSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var owner = new AccountInTeam(a.Team, a.Owner);
        return
        [
            Reads(SignInSql.TargetMembership, new MembershipOf(a.Team, world.FirstMembership), new TargetRow(world.First, world.FirstPerson, "driver", false, a.Name)),
            Writes(SignInSql.RemoveMembership, new MembershipGone(a.Team, world.FirstMembership, world.First, "driver"), Actor.Person(world.OwnerPerson), 1),
            Reads(SignInSql.RemoveTeamPasses, owner, new RowId(a.TeamPass)),
            Reads(SignInSql.EndTeamCodes, owner, new RowId(a.Code)),
            Reads(SignInSql.EndTeamSignIns, owner, new RowId(a.SignIn)),
            Reads(SignInSql.RevokeInvitationsOfMember, new MemberInvitations(a.Team, world.InvitedPerson, a.Owner), new RevokedInvitation(world.Invitation, "driver")),
            Writes(SignInSql.RecordRemoval, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),
        ];
    }
}
