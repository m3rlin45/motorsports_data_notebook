namespace InfernoCloud.Data;

// Inviting a member by mail from the members page (#434 B1, B4, B9; #433, rulings 93, 98, 101, 102
// and 104; slice 6): who may invite whom, the counts, and the one step that invites.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// A member's invitation made with a team's pass, in one transaction, and mailed before it
    /// commits. A plain read of the pass names its team and account, and a plain read of the
    /// account's live membership refuses a reader who is no owner, admin or engineer before any
    /// lock is taken. Then the step's locks (<see cref="HoldMembersStepAsync"/>, holding no account
    /// but the actor's: the invitee's, if there is one, is not touched), and under them: the role
    /// must be one the actor's role invites (<see cref="RolesInvitedBy"/>), a scoped actor's
    /// invitation must be scoped, and one of the team's people is named by the owner or an admin
    /// alone; the counts (#433, ruling
    /// 98): the team's in its UTC day, the environment's in its UTC day and the address's in its
    /// window, every invitation made counted whatever came of it but an acceptance, which clears
    /// the address; the team's earlier pending invitations to the address revoked, each with its
    /// audit row, where the actor may revoke every one of them (<see cref="MayRevoke"/>); the
    /// address must be no account's that has a membership of the team, read after those
    /// revocations, so that an acceptance of one of them that commits while the revocation waits
    /// for its row is seen; the person, one of the team's who may be invited
    /// (<see cref="SignInSql.InvitablePerson"/>), named or, for the owner or an admin, the person
    /// of a replaced invitation who has the name typed (<see cref="SamePersonAsync"/>), or else
    /// made by name; the invitation, invited by the actor's person
    /// as read under the locks, scoped and carrying a guardian's consent as asked (the route has
    /// refused a scoped admin, and 0007 holds it); and the team's audit row for it, with its role and its person and
    /// not its address. Then <paramref name="beforeCommit"/>, the mail: whatever it throws rolls
    /// everything back and is thrown on, so that no invitation is left that was not sent.
    /// </summary>
    /// <remarks>
    /// The team's lock puts every step of the members page of one team in a line, so the team's
    /// count is exact, and so is what a person or an address is found to be. The environment's
    /// count and the address's are across teams and take no lock: invitations of several teams at
    /// once can each find the count under its number and pass it together, by as many as run at
    /// once, as a recovery's environment count can. Where the step is not done now (a count
    /// reached, the address a member's, an earlier invitation the actor may not revoke, a person
    /// who may no longer be invited), nothing is written, the revocations included, and the one
    /// answer is <see cref="Inviting.NotNow"/>, with its reason for the log alone. The transaction
    /// follows <paramref name="cancel"/> until <paramref name="beforeCommit"/> is begun, and not
    /// after, as a change of address's confirmation does (<see cref="ConfirmAddressAsync"/>): from
    /// then the caller's going away cuts neither the mail (its own bound is the caller's to give
    /// it) nor the commit, so that an invitation mailed is made.
    /// </remarks>
    /// <param name="invite">What is asked, with the token's hash, the counts and their windows.</param>
    /// <param name="beforeCommit">What is done with the invitation made before it is committed: the mail.</param>
    /// <param name="cancel">The caller's cancellation, which cuts the transaction only until <paramref name="beforeCommit"/> is begun.</param>
    /// <returns>The invitation made or why it is not made now; or a refusal with its reason for the log. Nothing is written but on the first.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached, before or at the commit.</exception>
    public async Task<SignInStep<Inviting>> InviteMemberAsync(MemberToInvite invite, Func<Inviting.Made, Task> beforeCommit, CancellationToken cancel)
    {
        // The transaction's own cancellation, which follows the caller's until it is let go.
        using var asker = new CancellationTokenSource();
        using var following = cancel.Register(asker.Cancel);
        return await database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.PassOf, new PassAt(invite.Pass)) is not { IsOpen: true, TeamId: { } team, UserId: var reader })
                {
                    return Refuse<Inviting>("the pass is not a team's pass that is unexpired");
                }

                // Read without a lock, so that a reader who may invite nobody waits on no lock.
                if (await transaction.ReadOptionalAsync(SignInSql.ActingMember, new MemberAt(team, reader)) is not { Role: "owner" or "admin" or "engineer" })
                {
                    return Refuse<Inviting>("the pass's account is no live owner, admin or engineer of its team");
                }

                if (await HoldMembersStepAsync(transaction, invite.Pass, []) is not { } actor)
                {
                    return Refuse<Inviting>("the pass or the actor's live membership did not hold under the step's locks");
                }

                if (!RolesInvitedBy(actor.Role).Contains(invite.Role))
                {
                    return Refuse<Inviting>($"the actor is {actor.Role}, who does not invite someone to be {invite.Role}");
                }

                // A scoped member invites scoped members alone: an invitation with no scope, to an
                // address of their own, would give them all of the team's data. Read under the
                // locks, so that a member scoped while the step waits is held to it.
                if (actor.Scoped && !invite.Scoped)
                {
                    return Refuse<Inviting>("the actor is scoped, and invites nobody who is not");
                }

                // One of the team's people is invited again by the owner or an admin alone (#433,
                // ruling 93: an engineer sees no members): read under the locks, so that an admin
                // lowered while the step waits is held to the role they have now.
                if (invite.Person is not null && actor.Role is not ("owner" or "admin"))
                {
                    return Refuse<Inviting>($"the actor is {actor.Role}, who does not invite one of the team's people again");
                }

                if ((await transaction.ReadOneAsync(SignInSql.InvitationsOfTeam, new TeamSince(team, invite.DayFrom))).Count >= invite.PerTeam)
                {
                    return NotNow(transaction, $"the team has made {invite.PerTeam} invitations in the UTC day");
                }

                if ((await transaction.ReadOneAsync(SignInAcrossTeamsSql.Invitations, new Since(invite.DayFrom))).Count >= invite.PerEnvironment)
                {
                    return NotNow(transaction, $"this environment has made {invite.PerEnvironment} invitations and break-glass notices in the UTC day");
                }

                if ((await transaction.ReadOneAsync(SignInAcrossTeamsSql.InvitationsToAddress, new AddressSince(invite.Address, invite.AddressFrom))).Count >= invite.PerAddress)
                {
                    return NotNow(transaction, $"the address has been invited {invite.PerAddress} times in its window");
                }

                await transaction.ActAsAsync(Actor.Person(actor.Person));
                var at = new AddressInTeam(team, invite.Address);
                var earlier = await transaction.ReadAsync(SignInSql.PendingInvitationsToAddress, at);
                if (earlier.FirstOrDefault(each => !MayRevoke(actor.Role, actor.Person, each.Role, each.InvitedBy)) is { } kept)
                {
                    return NotNow(transaction, $"the team's pending invitation {kept.Id} to the address, as {kept.Role}, is one the actor may not revoke");
                }

                var revoked = 0;
                foreach (var each in earlier)
                {
                    // None where it was accepted while the update waited for its row.
                    if (await transaction.ReadOptionalAsync(SignInSql.RevokeInvitation, new InvitationOf(team, each.Id)) is null)
                    {
                        continue;
                    }

                    Audited(
                        await transaction.RunAsync(
                            SignInSql.AuditRevocation,
                            new RevocationAudit(team, Guid.CreateVersion7(), actor.Person, each.Id, $"role {each.Role}")
                        )
                    );
                    revoked++;
                }

                if ((await transaction.ReadOneAsync(SignInSql.MembershipOfAddress, at)).IsTaken)
                {
                    return NotNow(transaction, "an account with the address has a membership of the team");
                }

                Guid person;
                string name;
                var newPerson = true;
                if (invite.Name is { } given && actor.Role is ("owner" or "admin") && await SamePersonAsync(transaction, team, earlier, given) is { } same)
                {
                    (person, name, newPerson) = (same, given, false);
                }
                else if (invite.Name is { } typed)
                {
                    (person, name) = (Guid.CreateVersion7(), typed);
                    await transaction.RunAsync(SignInSql.MakePerson, new NewPerson(team, person, name));
                }
                else if (invite.Person is { } named && await transaction.ReadOptionalAsync(SignInSql.InvitablePerson, new PersonOf(team, named)) is { } found)
                {
                    (person, name, newPerson) = (named, found.Name, false);
                }
                else
                {
                    return NotNow(transaction, "the person named is not one of the team's who may be invited: removed, a member, invited, or none");
                }

                var invitation = Guid.CreateVersion7();
                var written = await transaction.RunAsync(
                    SignInSql.InviteMember,
                    new MemberInvitation(team, invitation, invite.Address, invite.Role, person, actor.Person, invite.TokenHash, invite.ExpiresAt, invite.Scoped, invite.GuardianConsent)
                );
                if (written != 1)
                {
                    throw new DatabaseException($"the invitation was written {written} times");
                }

                Audited(
                    await transaction.RunAsync(
                        SignInSql.AuditInvitation,
                        new InvitationAudit(
                            team,
                            Guid.CreateVersion7(),
                            actor.Person,
                            invitation,
                            $"role {invite.Role}, person {person}{(invite.Scoped ? ", scoped" : "")}{(invite.GuardianConsent ? ", a guardian's consent" : "")}"
                        )
                    )
                );
                var names = await transaction.ReadOneAsync(SignInSql.NamesOf, new PersonOf(team, actor.Person));
                var made = new Inviting.Made(team, invitation, person, newPerson, invite.Role, revoked, names.TeamName, name, names.PersonName);

                // Let go once and looked at once: either the caller had gone before the mail, or
                // nothing of the caller's reaches the transaction again.
                following.Dispose();
                asker.Token.ThrowIfCancellationRequested();
                await beforeCommit(made);
                return new SignInStep<Inviting>.Done(made);
            },
            asker.Token
        );
    }

    /// <summary>
    /// The person of an invitation this one replaced, where it has exactly the name typed and may
    /// be invited (<see cref="SignInSql.InvitablePerson"/>, read after the revocations): an address
    /// invited again because its mail was lost leaves the team one person and not two. For the
    /// owner and admins alone: the database cannot say for certain that a person never had a
    /// membership (a removal deletes its row, and the audit rows are shipped away), and an engineer
    /// may not name a former member, so an engineer's invitation always makes a new person.
    /// </summary>
    private static async Task<Guid?> SamePersonAsync(Transaction transaction, Guid team, IReadOnlyList<PendingToAddressRow> replaced, string name)
    {
        foreach (var each in replaced)
        {
            if (
                each.PersonId is { } person
                && await transaction.ReadOptionalAsync(SignInSql.InvitablePerson, new PersonOf(team, person)) is { } found
                && string.Equals(found.Name, name, StringComparison.Ordinal)
            )
            {
                return person;
            }
        }

        return null;
    }

    /// <summary>The step not done now: everything it wrote is rolled back.</summary>
    private static SignInStep<Inviting> NotNow(Transaction transaction, string why)
    {
        transaction.Abandon();
        return new SignInStep<Inviting>.Done(new Inviting.NotNow(why));
    }

    /// <summary>An audit row's count, which must be one: else the whole step is rolled back.</summary>
    private static void Audited(int rows)
    {
        if (rows != 1)
        {
            // Rolled back whole: an invitation is never made or revoked without its audit row.
            throw new DatabaseException($"an invitation's audit row was written {rows} times");
        }
    }
}

/// <summary>A member's invitation, as the members page asks for it, with what the service adds.</summary>
/// <param name="Pass">The SHA-256 of the team's pass.</param>
/// <param name="Role">The role to invite someone to be.</param>
/// <param name="Address">The address, as an account keeps it (lower-case).</param>
/// <param name="Name">A new person's name; null where the invitation names one of the team's people.</param>
/// <param name="Person">One of the team's people; null where it names a new person.</param>
/// <param name="TokenHash">The SHA-256 of the link's token.</param>
/// <param name="ExpiresAt">When the invitation ends.</param>
/// <param name="DayFrom">The start of the UTC day the team's count and the environment's are taken from.</param>
/// <param name="AddressFrom">The start of the address's window.</param>
/// <param name="PerEnvironment">How many invitations the environment makes in a UTC day.</param>
/// <param name="PerTeam">How many invitations a team makes in a UTC day.</param>
/// <param name="PerAddress">How many invitations an address is sent in its window.</param>
/// <param name="Scoped">Whether the member it makes is scoped (ruling 96); never an admin (0007).</param>
/// <param name="GuardianConsent">Whether the inviter says the person is under 16 and a parent or guardian has agreed (ruling 95): confirmed now, by the inviter's person.</param>
public sealed record MemberToInvite(
    byte[] Pass,
    string Role,
    string Address,
    string? Name,
    Guid? Person,
    byte[] TokenHash,
    DateTimeOffset ExpiresAt,
    DateTimeOffset DayFrom,
    DateTimeOffset AddressFrom,
    int PerEnvironment,
    int PerTeam,
    int PerAddress,
    bool Scoped = false,
    bool GuardianConsent = false
);

/// <summary>What came of a member's invitation.</summary>
public abstract record Inviting
{
    private Inviting() { }

    /// <summary>
    /// The invitation made, with what its mail says: the team's name, the invited person's and the
    /// inviter's. Nothing of it holds the address or the token.
    /// </summary>
    /// <param name="NewPerson">Whether the person was made for it.</param>
    /// <param name="Revoked">The team's earlier pending invitations to the address, revoked.</param>
    public sealed record Made(
        Guid Team,
        Guid Invitation,
        Guid Person,
        bool NewPerson,
        string Role,
        int Revoked,
        string TeamName,
        string PersonName,
        string InviterName
    ) : Inviting;

    /// <summary>Not made now, and nothing written: why, for the log alone; the page is told the one answer.</summary>
    public sealed record NotNow(string Why) : Inviting;
}
