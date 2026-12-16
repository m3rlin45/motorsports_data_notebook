using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// Revoking an invitation (#434, slice 6). In team A the invitation is pending, as a driver, made
/// by the owner; B's twin has its id.
/// </summary>
internal sealed class RevokeInvitationSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var a = world.A;
        var invitation = new InvitationOf(a.Team, world.Invitation);
        return
        [
            Reads(SignInSql.InvitationToRevoke, invitation, new InvitationToRevokeRow("driver", world.OwnerPerson)),
            // B's twin is as pending, so a statement that lost its team revokes both.
            Reads(SignInSql.RevokeInvitation, invitation, new RowId(world.Invitation)),
            Writes(SignInSql.AuditRevocation, new RevocationAudit(a.Team, Guid.CreateVersion7(), world.OwnerPerson, world.Invitation, "role driver"), 1),
        ];
    }
}
