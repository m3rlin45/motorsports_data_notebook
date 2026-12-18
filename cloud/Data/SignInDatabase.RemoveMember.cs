namespace InfernoCloud.Data;

// Removing a member (#434 B4, B8; #443 K8; #433, ruling 91; slice 6): a membership of the team
// taken away by its owner or an admin, with every way in the account had to the team.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// A member removed, with a team's pass, in one transaction. A plain read of the pass names the
    /// team, and one of the membership, in that team, names its account. Then the step's locks are
    /// taken (<see cref="HoldMembersStepAsync"/>), that account held as a recovery holds it
    /// (<see cref="SignInSql.HoldAccount"/>), and who acts is named to the database by their person,
    /// so that the membership's audit row names them. The membership is read again under the locks:
    /// it must still be there and that account's, and one the actor may remove (the owner any but
    /// the owner's; an admin an engineer's, a driver's or a viewer's, a support membership among
    /// them, but never a break-glass, which the operator opened and only the operator ends; nobody
    /// their own). Then the membership is removed, by a statement that says its account
    /// and role again and never the owner's, and one row must go; the account's passes for the team
    /// are removed, its codes for the team used and its sign-ins to the team ended; every pending
    /// invitation of the team that names the person, or is to the account's address as it is now
    /// (held, so unchanged), or that the person made (#433, ruling 104), is revoked, once each, keeping its address, each with the team's audit row a
    /// revocation writes (`invitation revoked`, by the actor's person, naming its role and not its
    /// address); and the account's event is written, naming the team and not why. The person stays.
    /// A reader who is no owner or admin of the team is refused on a plain read first, before any
    /// account is held.
    /// </summary>
    /// <remarks>
    /// The account is held before anything is ended, and every step of signing in shares it first,
    /// so none runs beside the removal: one that began after waits, then finds the pass gone, the
    /// code used or the membership gone; one that began before is waited for, and what it made is
    /// ended with the rest. A membership whose account is gone (it names an id no account has) has
    /// no account to hold, no way in left to end, no address whose invitations to revoke (those
    /// that name the person, or that the person made, are) and no account to tell, and is removed all the same.
    /// </remarks>
    /// <param name="pass">The SHA-256 of the team's pass.</param>
    /// <param name="membership">The membership to remove, in the pass's team.</param>
    /// <returns>What was removed and ended, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<MemberRemoved>> RemoveMemberAsync(byte[] pass, Guid membership, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.PassOf, new PassAt(pass)) is not { IsOpen: true, TeamId: { } team, UserId: var reader })
                {
                    return Refuse<MemberRemoved>("the pass is not a team's pass that is unexpired");
                }

                // Read without a lock, so that a reader who may remove nobody has no account held
                // for them; the step's locks read the role again.
                if (await transaction.ReadOptionalAsync(SignInSql.ActingMember, new MemberAt(team, reader)) is not { Role: "owner" or "admin" })
                {
                    return Refuse<MemberRemoved>("the pass's account is no live owner or admin of its team");
                }

                var at = new MembershipOf(team, membership);
                if (await transaction.ReadOptionalAsync(SignInSql.TargetMembership, at) is not { } named)
                {
                    return Refuse<MemberRemoved>("the pass's team has no membership of the id");
                }

                var hasAccount = (await transaction.ReadOneAsync(SignInSql.AccountExists, new AccountId(named.UserId))).IsTaken;
                AccountHold[] held = hasAccount ? [new AccountHold(named.UserId, SignInSql.HoldAccount)] : [];
                if (await HoldMembersStepAsync(transaction, pass, held) is not { } actor)
                {
                    return Refuse<MemberRemoved>("the pass, an account it names or the actor's live membership did not hold under the step's locks");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.TargetMembership, at) is not { } target || target.UserId != named.UserId)
                {
                    return Refuse<MemberRemoved>("the membership went, or is another account's, while the step took its locks");
                }

                if (actor.Membership == membership)
                {
                    return Refuse<MemberRemoved>("the actor named their own membership");
                }

                // A break-glass is the operator's to end, never the team's (#434 B9): the team sees it
                // and is mailed of it, and cannot take it back.
                if (target.ByOperator)
                {
                    return Refuse<MemberRemoved>("the membership is a break-glass, which only the operator ends");
                }

                if (!MayRemove(actor.Role, target.Role))
                {
                    return Refuse<MemberRemoved>($"the actor is {actor.Role} and the membership {target.Role}, which that role may not remove");
                }

                await transaction.ActAsAsync(Actor.Person(actor.Person));
                if (await transaction.RunAsync(SignInSql.RemoveMembership, new MembershipGone(team, membership, named.UserId, target.Role)) != 1)
                {
                    transaction.Abandon();
                    return Refuse<MemberRemoved>("the membership read under the step's locks was not the one the removal found");
                }

                var account = new AccountInTeam(team, named.UserId);
                var passes = await transaction.ReadAsync(SignInSql.RemoveTeamPasses, account);
                var codes = await transaction.ReadAsync(SignInSql.EndTeamCodes, account);
                var signIns = await transaction.ReadAsync(SignInSql.EndTeamSignIns, account);
                var invitations = await transaction.ReadAsync(SignInSql.RevokeInvitationsOfMember, new MemberInvitations(team, target.PersonId, named.UserId));
                foreach (var revoked in invitations)
                {
                    var audited = await transaction.RunAsync(
                        SignInSql.AuditRevocation,
                        new RevocationAudit(team, Guid.CreateVersion7(), actor.Person, revoked.Id, $"role {revoked.Role}")
                    );
                    if (audited != 1)
                    {
                        // Rolled back whole: an invitation is never left revoked without its audit row.
                        throw new DatabaseException($"a revocation's audit row was written {audited} times");
                    }
                }

                if (hasAccount)
                {
                    await transaction.RunAsync(
                        SignInSql.RecordRemoval,
                        new SecurityEvent(Guid.CreateVersion7(), named.UserId, $"from the team {target.TeamName}")
                    );
                }

                return new SignInStep<MemberRemoved>.Done(
                    new MemberRemoved(team, membership, named.UserId, passes.Count, codes.Count, signIns.Count, invitations.Count)
                );
            },
            cancel
        );

    /// <summary>
    /// Whether a member of the role <paramref name="actor"/> may remove a membership of the role
    /// <paramref name="target"/> (#433, ruling 91): the owner any but the owner's, an admin an
    /// engineer's, a driver's or a viewer's, and nobody else any.
    /// </summary>
    private static bool MayRemove(string actor, string target) =>
        (actor, target) switch
        {
            (_, "owner") => false,
            ("owner", _) => true,
            ("admin", "engineer" or "driver" or "viewer") => true,
            _ => false,
        };
}

/// <summary>A member removed: the team, the membership and its account, and how many of each way in went with it.</summary>
/// <param name="Passes">The account's passes for the team, removed.</param>
/// <param name="Codes">The account's codes for the team not yet redeemed, used.</param>
/// <param name="SignIns">The account's sign-ins to the team, ended.</param>
/// <param name="Invitations">The team's pending invitations that named the person, were to the account's address or were made by the person, revoked, each once.</param>
public sealed record MemberRemoved(Guid Team, Guid Membership, Guid Account, int Passes, int Codes, int SignIns, int Invitations);
