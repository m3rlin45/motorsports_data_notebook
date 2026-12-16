using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// A member's role changed on the members page (#434 B4; #433, rulings 91 and 104; slice 6): the
/// first account's membership of team A, a driver, read by its id and made a viewer by the owner,
/// and the pending invitations a person made that a role could not make revoked.
/// </summary>
internal sealed class ChangeRoleSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        return
        [
            Reads(
                SignInSql.MemberOfTeam,
                new MembershipOf(a.Team, world.FirstMembership),
                new TargetMemberRow(world.FirstMembership, world.First, world.FirstPerson, "driver", false, false, "alpha")
            ),
            // The owner's person acts, as the owner's step names it.
            Writes(SignInSql.ChangeRole, new RoleChange(a.Team, world.FirstMembership, world.First, "viewer", "owner"), Actor.Person(world.OwnerPerson), 1),
            // The world's one pending invitation is the owner's person's, for a driver: kept only where a driver is.
            Reads(
                SignInSql.RevokeInvitationsMadeBy,
                new InvitationsMadeBy(a.Team, world.OwnerPerson, ["admin", "engineer"]),
                new RevokedInvitation(world.Invitation, "driver")
            ),
            Writes(SignInSql.RecordRoleChange, new SecurityEvent(Guid.CreateVersion7(), a.Owner, "{}"), 1),
        ];
    }
}
