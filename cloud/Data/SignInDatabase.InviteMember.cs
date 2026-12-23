namespace InfernoCloud.Data;

public sealed partial class SignInDatabase
{
    // `beforeCommit` mails the invitation and answers null, or answers the link of one that is held in place of being
    // mailed (#977), which is then written in this transaction.
    public async Task<SignInStep<Inviting>> InviteMemberAsync(MemberToInvite invite, Func<Inviting.Made, Task<string?>> beforeCommit, CancellationToken cancel)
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

                if (!(await transaction.ReadOneAsync(SignInSql.IsTeamOfKind, new TeamOfKind(team, TestAddresses.Has(invite.Address)))).IsTaken)
                {
                    return Refuse<Inviting>($"a test team invites addresses under {TestAddresses.Domain} alone, and no other team invites one");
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
                if (await beforeCommit(made) is { } link)
                {
                    await HoldMailAsync(transaction, HeldMail.Invitation, invite.Address, link);
                }

                return new SignInStep<Inviting>.Done(made);
            },
            asker.Token
        );
    }

    // The person of an invitation this one replaced, where it has exactly the name typed and may be invited
    // (`SignInSql.InvitablePerson`, read after the revocations): an address invited again because its mail was
    // lost leaves the team one person and not two. For the owner and admins alone: the database cannot say for
    // certain that a person never had a membership (a removal deletes its row, and the audit rows are shipped
    // away), and an engineer may not name a former member, so an engineer's invitation always makes a new person.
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

public abstract record Inviting
{
    private Inviting() { }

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

    public sealed record NotNow(string Why) : Inviting;
}
