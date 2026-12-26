namespace InfernoCloud.Data;

// Revoking an invitation from the members page (#434, slice 6): who may, and the one step that does.
public sealed partial class SignInDatabase
{
    internal static bool MayRevoke(string actorRole, Guid actorPerson, string role, Guid? invitedBy) =>
        role != "owner"
        && actorRole switch
        {
            "owner" => true,
            "admin" => role != "admin" || invitedBy == actorPerson,
            "engineer" => invitedBy == actorPerson,
            _ => false,
        };

    // Revokes a pending invitation of the team (#434, slice 6), given a team's pass, in one transaction
    // (`RevokeAsync`). The invitation revoked, or a refusal with its reason for the log. DatabaseException: The
    // database refused or could not be reached.
    public Task<SignInStep<Guid>> RevokeInvitationAsync(Permission asks, byte[] pass, Guid invitation, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => RevokeAsync(transaction, asks, pass, invitation), cancel);

    // The revocation, in a transaction of the sign-in service's: the members step's locks (`HoldMembersStepAsync`,
    // holding no account but the actor's), so the team's lock comes before the invitation's row; the actor named;
    // the invitation read again under the locks, which must be a pending one of the pass's team that the actor may
    // revoke (`MayRevoke`); then the one update that finds it still pending, which takes its row, so that of this
    // and an acceptance one has it and the other finds nothing; and the team's audit row, in the same transaction.
    // The address stays on the row. A refusal has written nothing.
    internal static async Task<SignInStep<Guid>> RevokeAsync(Transaction transaction, Permission asks, byte[] pass, Guid invitation)
    {
        if (await HoldMembersStepAsync(transaction, asks, pass, []) is not { } actor)
        {
            return Refuse<Guid>("the pass is not an unexpired team's pass of a live member of an active team that has an owner");
        }

        await transaction.ActAsAsync(Actor.Person(actor.Person));
        var at = new InvitationOf(actor.Team, invitation);
        if (await transaction.ReadOptionalAsync(SignInSql.InvitationToRevoke, at) is not { } found)
        {
            return Refuse<Guid>("no pending invitation of the pass's team has the id");
        }

        if (!MayRevoke(actor.Role, actor.Person, found.Role, found.InvitedBy))
        {
            var whose = found.InvitedBy == actor.Person ? "they made" : "another made";
            return Refuse<Guid>($"the account is {actor.Role} in the team, which may not revoke an invitation as {found.Role} that {whose}");
        }

        if (await transaction.ReadOptionalAsync(SignInSql.RevokeInvitation, at) is null)
        {
            return Refuse<Guid>("the invitation was accepted or revoked while the step waited for its row");
        }

        var audited = await transaction.RunAsync(
            SignInSql.AuditRevocation,
            new RevocationAudit(actor.Team, Guid.CreateVersion7(), actor.Person, invitation, $"role {found.Role}")
        );
        if (audited != 1)
        {
            // Rolled back whole: a revocation is never left without its audit row.
            throw new DatabaseException($"the revocation's audit row was written {audited} times");
        }

        return new SignInStep<Guid>.Done(invitation);
    }
}
