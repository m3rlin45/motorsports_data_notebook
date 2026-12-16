namespace InfernoCloud.Data;

// Revoking an invitation from the members page (#434, slice 6): who may, and the one step that does.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// Whether a member may revoke a pending invitation of their team: the one rule the step that
    /// revokes holds and the members page is told (each invitation's MayRevoke), so that the page
    /// offers the button where the step would do it. Nobody revokes an owner's invitation: that is
    /// make-team's, the operator's, and a new owner comes by the hand-over alone. Of the others, the
    /// owner revokes any; an admin, any but an admin's, and an admin's only where they made it
    /// (#433, ruling 91: only the owner acts on an admin); an engineer, only those they made (#433,
    /// ruling 93); nobody else, any.
    /// </summary>
    /// <param name="actorRole">The role of the member who acts.</param>
    /// <param name="actorPerson">The person of the member who acts, in the team.</param>
    /// <param name="role">The invitation's role.</param>
    /// <param name="invitedBy">The person who made the invitation; null where there is none.</param>
    internal static bool MayRevoke(string actorRole, Guid actorPerson, string role, Guid? invitedBy) =>
        role != "owner"
        && actorRole switch
        {
            "owner" => true,
            "admin" => role != "admin" || invitedBy == actorPerson,
            "engineer" => invitedBy == actorPerson,
            _ => false,
        };

    /// <summary>
    /// Revokes a pending invitation of the team (#434, slice 6), given a team's pass, in one
    /// transaction (<see cref="RevokeAsync"/>).
    /// </summary>
    /// <param name="pass">The SHA-256 of the team's pass.</param>
    /// <param name="invitation">The invitation's id.</param>
    /// <returns>The invitation revoked, or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<Guid>> RevokeInvitationAsync(byte[] pass, Guid invitation, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => RevokeAsync(transaction, pass, invitation), cancel);

    /// <summary>
    /// The revocation, in a transaction of the sign-in service's: the members step's locks
    /// (<see cref="HoldMembersStepAsync"/>, holding no account but the actor's), so the team's lock
    /// comes before the invitation's row; the actor named; the invitation read again under the
    /// locks, which must be a pending one of the pass's team that the actor may revoke
    /// (<see cref="MayRevoke"/>); then the one update that finds it still pending, which takes its
    /// row, so that of this and an acceptance one has it and the other finds nothing; and the
    /// team's audit row, in the same transaction. The address stays on the row. A refusal has
    /// written nothing.
    /// </summary>
    /// <param name="pass">The SHA-256 of the team's pass.</param>
    /// <param name="invitation">The invitation's id.</param>
    internal static async Task<SignInStep<Guid>> RevokeAsync(Transaction transaction, byte[] pass, Guid invitation)
    {
        if (await HoldMembersStepAsync(transaction, pass, []) is not { } actor)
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
