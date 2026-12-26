using System.Security.Cryptography;

namespace InfernoCloud.Data;

/// <summary>Transactions run under the sign-in role. Membership writes must name their actor first.</summary>
/// <remarks>
/// Acquire account rows before other rows for those accounts. Member mutations acquire accounts in ID
/// order, then the team, then memberships. After a plain lookup of a pass or code, acquire the account
/// lock and read the credential again before using it.
/// <para>
/// Use <c>FOR NO KEY UPDATE</c> for recovery, passkey additions and removals, and account deletion. Address confirmation
/// takes <c>FOR UPDATE</c> up front because the unique address key changes. It blocks foreign-key
/// inserts until the confirmation, including its mail send, completes.
/// </para>
/// <para>
/// Sign-in locks its passkey before sharing the account key for the new pass. Recovery deletes passkeys
/// before passes, so it waits for an in-flight sign-in and then removes its new pass. Account deletion
/// also locks passkeys before upgrading its account lock at the final delete.
/// </para>
/// </remarks>
public sealed partial class SignInDatabase(MainDatabase database)
{
    internal const string Role = "signin_role";

    internal const string TeamMadeAction = "team made";

    /// <summary>Creates the team and owner invitation in one transaction for the make-team command.</summary>
    /// <param name="team">Team and owner details, invitation hash, optional quota counts, and the id of a test team, which no other has, with its second member if it is to have one.</param>
    /// <param name="beforeCommit">Receives the new IDs after writes and before commit, without access to the transaction.</param>
    /// <remarks>
    /// A send failure rolls everything back. A commit failure after sending leaves an unusable link
    /// that cannot be recovered from the stored hash. Concurrent commands may exceed quota together.
    /// </remarks>
    /// <exception cref="DatabaseException">The database refused the work, was unavailable, or failed to commit.</exception>
    public Task<TeamMaking> MakeTeamAsync(NewTeam team, Func<TeamMaking.Made, Task> beforeCommit, CancellationToken cancel) =>
        database.InTransactionAsync<TeamMaking>(
            Role,
            async transaction =>
            {
                if (team.Counts is { } counts)
                {
                    if (
                        team.TestTeam is null
                        && (await transaction.ReadOneAsync(SignInAcrossTeamsSql.Invitations, new Since(counts.DayFrom))).Count >= counts.PerEnvironment
                    )
                    {
                        return new TeamMaking.AtACount(true);
                    }

                    if (
                        (await transaction.ReadOneAsync(SignInAcrossTeamsSql.InvitationsToAddress, new AddressSince(team.OwnerAddress, counts.AddressFrom))).Count
                        >= counts.PerAddress
                    )
                    {
                        return new TeamMaking.AtACount(false);
                    }
                }

                if (team is { TestTeam: null, TestMember: not null })
                {
                    throw new InvalidOperationException("Only a test team is made with a second member.");
                }

                var made = new TeamMaking.Made(
                    team.TestTeam ?? Guid.CreateVersion7(),
                    Guid.CreateVersion7(),
                    Guid.CreateVersion7(),
                    team.TestMember is null ? null : Guid.CreateVersion7()
                );
                await transaction.RunAsync(SignInSql.MakeRegistryRow, new RegistryRow(made.Team, team.Name, team.TestTeam is not null));
                await transaction.RunAsync(SignInSql.MakeAnchor, new Anchor(made.Team));
                await transaction.RunAsync(SignInSql.MakePerson, new NewPerson(made.Team, made.Person, team.OwnerName));
                await transaction.RunAsync(
                    SignInSql.InviteOwner,
                    new NewInvitation(made.Team, made.Invitation, team.OwnerAddress, made.Person, team.TokenHash, team.ExpiresAt)
                );
                await transaction.RunAsync(
                    SignInSql.AuditOperator,
                    new OperatorAudit(
                        made.Team,
                        Guid.CreateVersion7(),
                        TeamMadeAction,
                        made.Team,
                        "team",
                        $"owner's person {made.Person}, invited by invitation {made.Invitation}"
                    )
                );
                if (team.TestMember is { } member && made.MemberInvitation is { } invitation)
                {
                    const string TheirRole = "engineer";
                    var person = Guid.CreateVersion7();
                    await transaction.RunAsync(SignInSql.MakePerson, new NewPerson(made.Team, person, "Test member"));
                    await transaction.RunAsync(
                        SignInSql.InviteMember,
                        new MemberInvitation(made.Team, invitation, member.Address, TheirRole, person, made.Person, member.TokenHash, team.ExpiresAt)
                    );
                    await transaction.RunAsync(
                        SignInSql.AuditOperator,
                        new OperatorAudit(made.Team, Guid.CreateVersion7(), "invitation made", invitation, "invitation", $"role {TheirRole}, person {person}")
                    );
                }

                await beforeCommit(made);
                return made;
            },
            cancel,
            Actor.Operator
        );

    // Opens an invitation (#434 B2, B7; slice 6): the invitation the link names, if it can be accepted now, and a
    // ceremony bound to it, of the kind its address asks. Where no account has the address, a registration: the
    // new account's id is made here and handed to `beginRegistration`, which makes the passkey library's options
    // and its state. Where an account has it, an assertion for that account's passkey (#433, ruling 97):
    // `beginSignIn` makes options that name no account and list no passkey, as a sign-in's do, so that the page
    // learns of the account only that there is one. The ceremony keeps the state, single use, until `ends`. The
    // ceremony with the library's options, what the page shows and whether an account has the address; or a
    // refusal that says nothing of why (unknown, accepted, expired, revoked, naming no person), and nothing is
    // written. DatabaseException: The database refused or could not be reached.
    public Task<InvitationOpening> OpenInvitationAsync(
        InvitationKey invitation,
        DateTimeOffset ends,
        Func<Registrant, IPasskeyLookups, Task<RegistrationCeremony>> beginRegistration,
        Func<IPasskeyLookups, Task<SignInCeremony>> beginSignIn,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync<InvitationOpening>(
            Role,
            async transaction =>
            {
                var at = new InvitationAt(invitation.Team, invitation.TokenHash);
                if (await transaction.ReadOptionalAsync(SignInSql.InvitationToAccept, at) is not { } found)
                {
                    // Of a team marked for deletion (#433, ruling 107), the page says that it
                    // cannot be joined now; of anything else, nothing of why.
                    return (await transaction.ReadOneAsync(SignInSql.InvitationOfMarkedTeam, at)).IsTaken
                        ? InvitationOpening.TeamDeleting.Instance
                        : InvitationOpening.Refused.Instance;
                }

                var id = Guid.CreateVersion7();
                var invited = new Invited(found.TeamName, found.Role, found.Email, found.PersonName, found.HasConsent);
                if ((await transaction.ReadOneAsync(SignInSql.AccountOfAddress, new Address(found.Email))).IsTaken)
                {
                    var assertion = await beginSignIn(new PasskeyLookups(transaction));
                    await transaction.RunAsync(
                        SignInSql.BeginInvitationSignIn,
                        new NewInvitationCeremony(invitation.Team, id, assertion.State, found.Id, ends)
                    );
                    return new InvitationOpening.Opened(id, assertion.OptionsJson, invited, HasAccount: true);
                }

                var ceremony = await beginRegistration(
                    new Registrant(Guid.CreateVersion7(), found.Email, found.PersonName),
                    new PasskeyLookups(transaction)
                );
                await transaction.RunAsync(
                    SignInSql.BeginRegistration,
                    new NewInvitationCeremony(invitation.Team, id, ceremony.State, found.Id, ends)
                );
                return new InvitationOpening.Opened(id, ceremony.OptionsJson, invited, HasAccount: false);
            },
            cancel
        );

    public Task<InvitationAcceptance> AcceptInvitationAsync(
        InvitationKey invitation,
        Guid ceremony,
        Declared? declared,
        DateOnly today,
        Func<string, IPasskeyLookups, Task<VerifiedPasskey?>> verifyRegistration,
        Func<string, IPasskeyLookups, Task<AssertedPasskey?>> verifySignIn,
        PassToMake pass,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync<InvitationAcceptance>(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.SpendInvitationCeremony, new CeremonyId(ceremony)) is not { } spent)
                {
                    return InvitationAcceptance.Refused.Instance;
                }

                var at = new InvitationAt(invitation.Team, invitation.TokenHash);
                if (
                    spent.TeamId != invitation.Team
                    || await transaction.ReadOptionalAsync(SignInSql.InvitationToAccept, at) is not { } found
                    || found.Id != spent.InvitationId
                )
                {
                    return InvitationAcceptance.Refused.Instance;
                }

                if (spent.Kind == SignInSql.InvitationSignInKind)
                {
                    return declared is null
                        ? await AcceptWithAccountAsync(transaction, invitation.Team, found, spent.State, today, verifySignIn, pass)
                        : InvitationAcceptance.Refused.Instance;
                }

                // A new account declares its birth date and country (#434 B7; #433, rulings 94 and
                // 95), and who may not join by this invitation is refused before anything else is
                // read or written: the date and the country are kept only with the account.
                if (declared is null || declared.BirthDate < Declared.Earliest)
                {
                    return InvitationAcceptance.Refused.Instance;
                }

                var born = declared.BirthDate;
                var rule =
                    Countries.Refusal(declared.Country)
                    ?? await Ages.RefusalAsync(years => Task.FromResult(born <= Ages.BornBy(today, years)), found.Role, found.HasConsent);
                if (rule is not null)
                {
                    return new InvitationAcceptance.NotAllowed(rule);
                }

                if ((await transaction.ReadOneAsync(SignInSql.AccountOfAddress, new Address(found.Email))).IsTaken)
                {
                    return InvitationAcceptance.Refused.Instance;
                }

                if (await verifyRegistration(spent.State, new PasskeyLookups(transaction)) is not { } passkey)
                {
                    return InvitationAcceptance.Refused.Instance;
                }

                if (await transaction.ReadOptionalAsync(SignInSql.ShareRegistryRow, new TeamAt(invitation.Team)) is not { IsTaken: true })
                {
                    return InvitationAcceptance.Refused.Instance;
                }

                await transaction.ActAsAsync(Actor.User(passkey.Account));
                var closing = new InvitationOf(invitation.Team, found.Id);
                if (await transaction.ReadOptionalAsync(SignInSql.CloseInvitation, closing) is not { } closed)
                {
                    return InvitationAcceptance.Refused.Instance;
                }

                if (await transaction.ReadOptionalAsync(SignInSql.MakeAccount, new NewAccount(invitation.Team, passkey.Account, closed.Email, born, declared.Country)) is null)
                {
                    transaction.Abandon();
                    return InvitationAcceptance.Refused.Instance;
                }

                var credential = Guid.CreateVersion7();
                await transaction.RunAsync(
                    SignInSql.AddFirstPasskey,
                    new FirstPasskey(
                        credential,
                        passkey.Account,
                        passkey.CredentialId,
                        passkey.PublicKey,
                        passkey.SignCount,
                        passkey.IsBackupEligible,
                        passkey.Transports
                    )
                );
                var membership = Guid.CreateVersion7();
                await transaction.RunAsync(SignInSql.MakeMembership, MembershipOf(invitation.Team, membership, passkey.Account, closed));
                await transaction.RunAsync(
                    SignInSql.RecordEnrolment,
                    new SecurityEvent(
                        Guid.CreateVersion7(),
                        passkey.Account,
                        $"by invitation {found.Id} of team {invitation.Team}, passkey {credential}"
                    )
                );
                await transaction.RunAsync(
                    SignInSql.MakePass,
                    new NewPass(Guid.CreateVersion7(), passkey.Account, null, pass.Hash, pass.ExpiresAt.UtcDateTime)
                );
                return new InvitationAcceptance.Accepted(passkey.Account, invitation.Team, membership, credential);
            },
            cancel
        );

    private static NewMembership MembershipOf(Guid team, Guid membership, Guid account, ClosedInvitation closed) =>
        new(
            team,
            membership,
            closed.PersonId,
            account,
            closed.Role,
            closed.Scoped,
            closed.GuardianConsentAt,
            closed.GuardianConsentAt is null ? null : closed.InvitedBy
        );

    private static async Task<InvitationAcceptance> AcceptWithAccountAsync(
        Transaction transaction,
        Guid team,
        AcceptableInvitation found,
        string state,
        DateOnly today,
        Func<string, IPasskeyLookups, Task<AssertedPasskey?>> verify,
        PassToMake pass
    )
    {
        if (await verify(state, new PasskeyLookups(transaction)) is not { } passkey)
        {
            return InvitationAcceptance.Refused.Instance;
        }

        if (
            await transaction.ReadOptionalAsync(SignInSql.ShareAccount, new AccountId(passkey.Account)) is null
            || !(await transaction.ReadOneAsync(SignInSql.AccountHasAddress, new AccountAddress(passkey.Account, found.Email))).IsTaken
        )
        {
            return InvitationAcceptance.Refused.Instance;
        }

        if (await transaction.ReadOptionalAsync(SignInSql.ShareRegistryRow, new TeamAt(team)) is not { IsTaken: true })
        {
            return InvitationAcceptance.Refused.Instance;
        }

        var account = passkey.Account;
        if (
            await Ages.RefusalAsync(
                async years => (await transaction.ReadOneAsync(SignInSql.AccountWasBornBy, new AccountBornBy(account, Ages.BornBy(today, years)))).IsTaken,
                found.Role,
                found.HasConsent
            )
            is { } rule
        )
        {
            return new InvitationAcceptance.NotAllowed($"{rule} (by the account's stored birth date, or none stored)");
        }

        if (
            found.Role != "owner"
            && await transaction.ReadOptionalAsync(SignInSql.HoldTeam, new TeamAt(team)) is null
            && await transaction.ReadOptionalAsync(SignInSql.HoldTeam, new TeamAt(team)) is null
        )
        {
            return InvitationAcceptance.Refused.Instance;
        }

        if ((await transaction.ReadOneAsync(SignInSql.MembershipOfAccountOrPerson, new Joining(team, passkey.Account, found.PersonId))).IsTaken)
        {
            return InvitationAcceptance.Refused.Instance;
        }

        var use = new PasskeyUse(passkey.Account, passkey.CredentialId, passkey.SignCount);
        if (await transaction.ReadOptionalAsync(SignInSql.MovePasskeyCount, use) is not { } moved)
        {
            return InvitationAcceptance.Refused.Instance;
        }

        await transaction.ActAsAsync(Actor.User(passkey.Account));
        if (await transaction.ReadOptionalAsync(SignInSql.CloseInvitation, new InvitationOf(team, found.Id)) is not { } closed)
        {
            return InvitationAcceptance.Refused.Instance;
        }

        // The row closed is the one read: nothing changes a pending invitation's address or
        // person, so this is never met; if it were, the close is rolled back with the rest.
        if (closed.Email != found.Email || closed.PersonId != found.PersonId)
        {
            transaction.Abandon();
            return InvitationAcceptance.Refused.Instance;
        }

        var membership = Guid.CreateVersion7();
        await transaction.RunAsync(SignInSql.MakeMembership, MembershipOf(team, membership, passkey.Account, closed));
        await transaction.RunAsync(SignInSql.RecordPasskeyUse, new SecurityEvent(Guid.CreateVersion7(), passkey.Account, $"passkey {moved.Id}"));
        await transaction.RunAsync(
            SignInSql.RecordJoin,
            new SecurityEvent(Guid.CreateVersion7(), passkey.Account, $"the team {found.TeamName}, by invitation {found.Id}, passkey {moved.Id}")
        );
        await transaction.RunAsync(
            SignInSql.MakePass,
            new NewPass(Guid.CreateVersion7(), passkey.Account, null, pass.Hash, pass.ExpiresAt.UtcDateTime)
        );
        return new InvitationAcceptance.Accepted(passkey.Account, team, membership, moved.Id);
    }

    public Task<SignInOpening> OpenSignInAsync(
        DateTimeOffset ends,
        Func<IPasskeyLookups, Task<SignInCeremony>> begin,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                var ceremony = await begin(new PasskeyLookups(transaction));
                var id = Guid.CreateVersion7();
                await transaction.RunAsync(SignInSql.BeginAssertion, new NewAssertion(id, ceremony.State, ends));
                return new SignInOpening(id, ceremony.OptionsJson);
            },
            cancel
        );

    public Task<SignInStep<SignedIn>> FinishSignInAsync(
        Guid ceremony,
        Func<string, IPasskeyLookups, Task<AssertedPasskey?>> verify,
        PassToMake pass,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.SpendAssertion, new CeremonyId(ceremony)) is not { } spent)
                {
                    return Refuse<SignedIn>("the ceremony is not open: unknown, used or expired");
                }

                if (await verify(spent.State, new PasskeyLookups(transaction)) is not { } passkey)
                {
                    return Refuse<SignedIn>("the passkey library refused the answer");
                }

                var use = new PasskeyUse(passkey.Account, passkey.CredentialId, passkey.SignCount);
                if (await transaction.ReadOptionalAsync(SignInSql.MovePasskeyCount, use) is not { } moved)
                {
                    return Refuse<SignedIn>("the passkey's counter did not rise above the one stored, or the passkey is gone");
                }

                await transaction.RunAsync(
                    SignInSql.RecordPasskeyUse,
                    new SecurityEvent(Guid.CreateVersion7(), passkey.Account, $"passkey {moved.Id}")
                );
                await transaction.RunAsync(
                    SignInSql.MakePass,
                    new NewPass(Guid.CreateVersion7(), passkey.Account, null, pass.Hash, pass.ExpiresAt.UtcDateTime)
                );
                var teams = await transaction.ReadAsync(SignInAcrossTeamsSql.TeamsOfAccount, new AccountId(passkey.Account));
                var deleting = await transaction.ReadAsync(SignInAcrossTeamsSql.MarkedTeamsOfAccount, new AccountId(passkey.Account));
                return new SignInStep<SignedIn>.Done(new SignedIn(passkey.Account, teams, deleting));
            },
            cancel
        );

    public Task<SignInStep<PassOfTeam>> PickTeamAsync(byte[] pass, Guid team, byte[] teamPass, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                var found = await HeldPassAsync(transaction, pass);
                if (found is null)
                {
                    return Refuse<PassOfTeam>("no pass has the hash");
                }

                if (found.TeamId is not null)
                {
                    return Refuse<PassOfTeam>("the pass is a team's, where the account's is needed");
                }

                if (!found.IsOpen)
                {
                    return Refuse<PassOfTeam>("the pass has expired");
                }

                if (!(await transaction.ReadOneAsync(SignInSql.LiveMembership, new MemberAt(team, found.UserId))).IsTaken)
                {
                    return Refuse<PassOfTeam>("the account has no live membership of the team");
                }

                await transaction.RunAsync(
                    SignInSql.MakePass,
                    new NewPass(Guid.CreateVersion7(), found.UserId, team, teamPass, found.ExpiresAt)
                );
                return new SignInStep<PassOfTeam>.Done(new PassOfTeam(found.UserId, team));
            },
            cancel
        );

    public Task<SignInStep<PassOfTeam>> MakeCodeAsync(byte[] pass, CodeToMake code, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                var found = await HeldPassAsync(transaction, pass);
                if (found is null)
                {
                    return Refuse<PassOfTeam>("no pass has the hash");
                }

                if (found.TeamId is not { } team)
                {
                    return Refuse<PassOfTeam>("the pass is the account's, where a team's is needed");
                }

                if (!found.IsOpen)
                {
                    return Refuse<PassOfTeam>("the pass has expired");
                }

                await transaction.RunAsync(
                    SignInSql.MakeCode,
                    new NewCode(Guid.CreateVersion7(), found.UserId, team, code.Hash, code.Challenge, code.ExpiresAt, code.ViewHash)
                );
                return new SignInStep<PassOfTeam>.Done(new PassOfTeam(found.UserId, team));
            },
            cancel
        );

    public Task<SignInStep<SignInMade>> RedeemCodeAsync(byte[] code, byte[] verifier, SessionToMake session, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                var at = new CodeAt(code);
                if (
                    await transaction.ReadOptionalAsync(SignInSql.AccountOfCode, at) is not { } owner
                    || await transaction.ReadOptionalAsync(SignInSql.ShareAccount, new AccountId(owner.UserId)) is null
                    || await transaction.ReadOptionalAsync(session.IsClient ? SignInSql.SpendClientCode : SignInSql.SpendCode, at) is not { } spent
                )
                {
                    return Refuse<SignInMade>("the code is not open: unknown, used or expired");
                }

                if (!CryptographicOperations.FixedTimeEquals(spent.PkceChallenge, verifier))
                {
                    return Refuse<SignInMade>("the verifier does not answer the code's challenge");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.ActingMember, new MemberAt(spent.TeamId, spent.UserId)) is not { } member)
                {
                    return Refuse<SignInMade>("the account has no live membership of the code's team");
                }

                var made = new SignInMade(Guid.CreateVersion7(), spent.UserId, spent.TeamId);
                if (session.IsClient)
                {
                    await LinkClientAsync(transaction, made, session, spent, member.PersonId);
                    var names = await transaction.ReadOneAsync(SignInSql.NamesOf, new PersonOf(made.Team, member.PersonId));
                    return new SignInStep<SignInMade>.Done(made with { TeamName = names.TeamName });
                }

                var binding = spent.ViewHash is not null ? session.ViewBindingHash : null;
                await transaction.RunAsync(
                    SignInSql.MakeSignIn,
                    new NewSignIn(made.SignIn, made.Account, made.Team, session.Hash, session.ExpiresAt, binding is null ? null : spent.ViewHash, binding)
                );
                await transaction.RunAsync(SignInSql.MakeSignInUse, new SignInId(made.SignIn));
                await transaction.RunAsync(
                    SignInSql.RecordSignIn,
                    new SecurityEvent(Guid.CreateVersion7(), made.Account, $"sign-in {made.SignIn} to team {made.Team}")
                );
                return new SignInStep<SignInMade>.Done(made);
            },
            cancel
        );

    // A sign-in ended by its token (#434 B2, sign-out), with the account's security event, if the token's hash
    // names one not already ended. The sign-in ended, or null when the hash names none that was not ended already.
    // DatabaseException: The database refused or could not be reached.
    public Task<Guid?> EndSignInAsync(byte[] token, CancellationToken cancel) =>
        database.InTransactionAsync<Guid?>(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.EndSignIn, new TokenAt(token)) is not { } ended)
                {
                    return null;
                }

                if (ended.Kind == "browser")
                {
                    await transaction.RunAsync(
                        SignInSql.RecordSignOut,
                        new SecurityEvent(Guid.CreateVersion7(), ended.UserId, $"sign-in {ended.Id} to team {ended.TeamId}")
                    );
                }

                return ended.Id;
            },
            cancel
        );

    private static async Task<PassRow?> HeldPassAsync(Transaction transaction, byte[] pass)
    {
        var at = new PassAt(pass);
        if (
            await transaction.ReadOptionalAsync(SignInSql.PassOf, at) is not { } named
            || await transaction.ReadOptionalAsync(SignInSql.ShareAccount, new AccountId(named.UserId)) is null
        )
        {
            return null;
        }

        return await transaction.ReadOptionalAsync(SignInSql.PassOf, at);
    }

    public Task<RecoveryAsking> AskRecoveryAsync(RecoveryToMake recovery, CancellationToken cancel) =>
        database.InTransactionAsync<RecoveryAsking>(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.RecoverableAccount, new Address(recovery.Address)) is not { } account)
                {
                    return new RecoveryAsking.NoAccount();
                }

                var ofAccount = (await transaction.ReadOneAsync(SignInSql.RecoveriesOfAccount, new RecoveriesOf(account.Id, recovery.AccountSince))).Count;
                if (ofAccount >= recovery.PerAccount)
                {
                    return new RecoveryAsking.AccountAtItsCap();
                }

                var first = ofAccount == 0;
                var count = first ? recovery.PerEnvironmentAtMost : recovery.PerEnvironment;
                if ((await transaction.ReadOneAsync(SignInSql.Recoveries, new Since(recovery.EnvironmentFrom))).Count >= count)
                {
                    return new RecoveryAsking.EnvironmentAtItsCap(first);
                }

                await transaction.RunAsync(SignInSql.EndRecoveries, new AccountId(account.Id));
                var made = new RecoveryAsking.Made(account.Id, Guid.CreateVersion7());
                await transaction.RunAsync(
                    SignInSql.MakeRecovery,
                    new NewRecovery(made.Recovery, account.Id, recovery.TokenHash, recovery.ExpiresAt)
                );
                return made;
            },
            cancel
        );

    public Task<RecoveryOpening> OpenRecoveryAsync(
        byte[] link,
        DateTimeOffset ends,
        Func<Registrant, IPasskeyLookups, Task<RegistrationCeremony>> begin,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync<RecoveryOpening>(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.RecoveryToUse, new RecoveryAt(link)) is not { } found)
                {
                    return RecoveryOpening.Refused.Instance;
                }

                var ceremony = await begin(new Registrant(found.UserId, found.Email, found.Email), new PasskeyLookups(transaction));
                var id = Guid.CreateVersion7();
                await transaction.RunAsync(SignInSql.BeginRecovery, new NewRecoveryCeremony(id, ceremony.State, found.Id, ends));
                return new RecoveryOpening.Opened(id, ceremony.OptionsJson, found.Email);
            },
            cancel
        );

    /// <summary>
    /// Finishes a recovery (#434, "The email address, and recovery"), in one transaction, in order:
    /// <list type="number">
    /// <item>the recovery the link names, which must be usable, by a plain read;</item>
    /// <item>its account's row, held to the end (see the class's remarks);</item>
    /// <item>the ceremony, used by the one update that finds it a recovery's, unused and
    /// unexpired, before anything is verified; it must be bound to the link's recovery;</item>
    /// <item><paramref name="verify"/> (the passkey library) must accept the answer against the
    /// ceremony's state, for the recovery's account;</item>
    /// <item>the recovery, used by the one update that finds it still usable, and the account's
    /// other recoveries ended;</item>
    /// <item>the account's changes of address not yet made, ended;</item>
    /// <item>every passkey of the account removed, then the new one saved in the first place;</item>
    /// <item>whatever was made before that could still let anyone in, ended: every pass deleted,
    /// every code not yet redeemed used, every sign-in revoked;</item>
    /// <item>the account's security event, and an audit row in each team the account is a live
    /// member of.</item>
    /// </list>
    /// Nothing signs in: the new passkey is used at the next sign-in.
    /// </summary>
    /// <remarks>
    /// A refusal before the ceremony is used writes nothing; after it, it commits the ceremony's
    /// use and nothing else. Anything the database refuses rolls the whole back.
    /// </remarks>
    /// <param name="link">The SHA-256 of the link's token.</param>
    /// <param name="ceremony">The ceremony the answer is to.</param>
    /// <param name="verify">
    /// The passkey library: given the ceremony's state and what it may ask of the database, the
    /// new passkey and the account it is for, or null when it refuses the answer.
    /// </param>
    /// <returns>What was done, or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<Recovered>> FinishRecoveryAsync(
        byte[] link,
        Guid ceremony,
        Func<string, IPasskeyLookups, Task<VerifiedPasskey?>> verify,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.RecoveryToUse, new RecoveryAt(link)) is not { } found)
                {
                    return Refuse<Recovered>("the link names no recovery that can be used: unknown, used, ended or expired");
                }

                var account = new AccountId(found.UserId);
                if (await transaction.ReadOptionalAsync(SignInSql.HoldAccount, account) is null)
                {
                    return Refuse<Recovered>("the recovery's account is gone");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.SpendRecoveryCeremony, new CeremonyId(ceremony)) is not { } spent)
                {
                    return Refuse<Recovered>("the ceremony is not open: unknown, used, expired or not a recovery's");
                }

                if (spent.RecoveryId != found.Id)
                {
                    return Refuse<Recovered>("the ceremony is another recovery's");
                }

                if (await verify(spent.State, new PasskeyLookups(transaction)) is not { } passkey)
                {
                    return Refuse<Recovered>("the passkey library refused the answer");
                }

                if (passkey.Account != found.UserId)
                {
                    return Refuse<Recovered>("the passkey is for another account than the recovery's");
                }

                if (await transaction.ReadOptionalAsync(SignInSql.UseRecovery, new RecoveryOf(found.Id, found.UserId)) is null)
                {
                    return Refuse<Recovered>("the recovery was used, ended or expired while the answer was verified");
                }

                await transaction.RunAsync(SignInSql.EndRecoveries, account);

                // A change of address asked for before the recovery is ended with it: its link,
                // confirmed after, would give the account an address whose holder could recover it.
                await transaction.RunAsync(SignInSql.EndAddressChanges, account);

                // The passkeys before the passes: a sign-in that moved a passkey's counter first is
                // waited for here, and its pass is then deleted with the others.
                var passkeys = await transaction.ReadAsync(SignInSql.RemovePasskeys, account);
                var credential = Guid.CreateVersion7();
                await transaction.RunAsync(
                    SignInSql.AddFirstPasskey,
                    new FirstPasskey(
                        credential,
                        found.UserId,
                        passkey.CredentialId,
                        passkey.PublicKey,
                        passkey.SignCount,
                        passkey.IsBackupEligible,
                        passkey.Transports
                    )
                );
                var passes = await transaction.ReadAsync(SignInSql.RemovePasses, account);
                var codes = await transaction.ReadAsync(SignInSql.EndCodes, account);

                var signIns = BrowsersOf(await transaction.ReadAsync(SignInSql.EndSignIns, account));

                var made = new Recovered(found.UserId, found.Id, credential, passkeys.Count, passes.Count, codes.Count, signIns, 0);
                var detail =
                    $"by recovery {found.Id}: passkey {credential} saved, {passkeys.Count} passkeys and {passes.Count} passes removed, "
                    + $"{codes.Count} codes and {signIns} sign-ins ended";
                await transaction.RunAsync(SignInSql.RecordRecovery, new SecurityEvent(Guid.CreateVersion7(), found.UserId, detail));
                var memberships = await transaction.ReadAsync(SignInAcrossTeamsSql.LiveMembershipsOfAccount, account);
                foreach (var membership in memberships)
                {
                    await transaction.RunAsync(
                        SignInSql.AuditRecovery,
                        new RecoveryAudit(membership.TeamId, Guid.CreateVersion7(), found.UserId, membership.Id)
                    );
                }

                return new SignInStep<Recovered>.Done(made with { TeamsTold = memberships.Count });
            },
            cancel
        );

    private const string AccountAddressKey = "user_account_email_key";

    public Task<Guid?> AccountOfPassAsync(byte[] pass, CancellationToken cancel) =>
        database.InTransactionAsync<Guid?>(
            Role,
            async transaction =>
                await transaction.ReadOptionalAsync(SignInSql.PassOf, new PassAt(pass)) is { IsOpen: true, TeamId: null } found
                    ? found.UserId
                    : null,
            cancel
        );

    public Task<SignInStep<AccountPage>> ReadAccountAsync(byte[] pass, int most, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                if (await HeldPassAsync(transaction, pass) is not { IsOpen: true, TeamId: null } held)
                {
                    return Refuse<AccountPage>("the pass is not an account's pass that is unexpired");
                }

                return new SignInStep<AccountPage>.Done(await AccountPageAsync(transaction, held.UserId, most));
            },
            cancel
        );

    private static async Task<AccountPage> AccountPageAsync(Transaction transaction, Guid user, int most)
    {
        var account = new AccountId(user);
        var address = await transaction.ReadOneAsync(SignInSql.AddressOfAccount, account);
        var events = await EventsAsync(transaction, user, null, most);
        return new AccountPage(user, address.Email, events.Entries, events.More, await PasskeysAsync(transaction, account));
    }

    /// <summary>The account's newest events, or those older than one of its own, read with the account's pass.</summary>
    public Task<SignInStep<AccountEvents>> ReadAccountEventsAsync(byte[] pass, Guid? before, int most, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
                await HeldPassAsync(transaction, pass) is { IsOpen: true, TeamId: null } held
                    ? new SignInStep<AccountEvents>.Done(await EventsAsync(transaction, held.UserId, before, most))
                    : Refuse<AccountEvents>("the pass is not an account's pass that is unexpired"),
            cancel
        );

    /// <summary>
    /// The account's events older than <paramref name="before"/> (the newest where it is null), newest
    /// first, at most <paramref name="most"/>, and whether there are older ones. An event that is not
    /// the account's own has none older than it.
    /// </summary>
    private static async Task<AccountEvents> EventsAsync(Transaction transaction, Guid account, Guid? before, int most)
    {
        var rows = await transaction.ReadAsync(SignInSql.EventsOfAccount, new EventsOf(account, before, most + 1));
        return new AccountEvents(
            [
                .. rows.Take(most).Select(row =>
                    new AccountEvent(row.Id, row.Kind, new DateTimeOffset(DateTime.SpecifyKind(row.At, DateTimeKind.Utc)), row.Detail)
                ),
            ],
            rows.Count > most
        );
    }

    /// <summary>
    /// An ask for a change of an account's address (#434, "The email address, and recovery";
    /// slice 5), in one transaction: the pass's account's row held (<c>for no key update</c>) and
    /// the pass read again, which must be the account's own (no team) and unexpired; fewer than
    /// <see cref="AddressChangeToMake.PerAccount"/> of the account's changes asked for after
    /// <see cref="AddressChangeToMake.AccountSince"/>, and fewer than
    /// <see cref="AddressChangeToMake.PerEnvironment"/> of every account's from
    /// <see cref="AddressChangeToMake.EnvironmentFrom"/> on. Then the account's changes neither
    /// made nor ended are ended, and the new one is written: where the address can be had, with
    /// it, its link to be mailed to it; where it cannot (an account has it, the asker's own
    /// included, or a team has a pending invitation to it, which would make an account of it; or
    /// it is a test address and the account no test user's, or the other way round),
    /// ended as it is written, with no address, and mailed to nobody.
    /// </summary>
    /// <remarks>
    /// Every ask within the counts is written and ends the ones before it, whatever its address,
    /// so that neither the counts nor an earlier link say whether another account has an address.
    /// Where a count is met, or the pass is not a live one, nothing is written. Whether the address
    /// can be had is asked as make-team asks it: the invitation first, then the account. Asks of
    /// several accounts at once can each find the environment under its count and pass it
    /// together, by as many as run at once.
    /// </remarks>
    /// <returns>The change written, or why none was: for the service's log, never for the page.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<AddressAsking> AskAddressChangeAsync(AddressChangeToMake change, CancellationToken cancel) =>
        database.InTransactionAsync<AddressAsking>(
            Role,
            async transaction =>
            {
                if (await HoldAccountOfPassAsync(transaction, change.Pass, SignInSql.HoldAccount) is not { UserId: var user })
                {
                    return new AddressAsking.PassEnded();
                }

                var ofAccount = new AddressChangesOf(user, change.AccountSince);
                if ((await transaction.ReadOneAsync(SignInSql.AddressChangesOfAccount, ofAccount)).Count >= change.PerAccount)
                {
                    return new AddressAsking.AccountAtItsCap();
                }

                if ((await transaction.ReadOneAsync(SignInSql.AddressChanges, new Since(change.EnvironmentFrom))).Count >= change.PerEnvironment)
                {
                    return new AddressAsking.EnvironmentAtItsCap();
                }

                await transaction.RunAsync(SignInSql.EndAddressChanges, new AccountId(user));
                var id = Guid.CreateVersion7();
                if (
                    (await transaction.ReadOneAsync(SignInSql.AddressOfAccount, new AccountId(user))).IsTest != TestAddresses.Has(change.Address)
                    || await AddressIsHadAsync(transaction, change.Address)
                )
                {
                    await transaction.RunAsync(
                        SignInSql.MakeEndedAddressChange,
                        new NewEndedAddressChange(id, user, change.TokenHash, change.ExpiresAt)
                    );
                    return new AddressAsking.Unavailable(user, id);
                }

                await transaction.RunAsync(
                    SignInSql.MakeAddressChange,
                    new NewAddressChange(id, user, change.Address, change.TokenHash, change.ExpiresAt)
                );
                return new AddressAsking.Made(user, id);
            },
            cancel
        );

    /// <summary>
    /// Confirms a change of an account's address (#434, slice 5), in one transaction, in order:
    /// <list type="number">
    /// <item>the pass's account's row, held whole (<c>for update</c>) before any other row of the
    /// account, and the pass read again: it must be the account's own (no team) and unexpired;</item>
    /// <item>the change the link names, which must be the same account's, neither made nor ended,
    /// and unexpired;</item>
    /// <item>the pass, which must have been made later than the change was asked for (both times
    /// the database's own): confirming takes the passkey again, and neither the pass the ask was
    /// made with nor any made before it confirms; a refusal for it leaves the change as it was,
    /// to be confirmed with a pass made after;</item>
    /// <item>its address, which must still be free (no pending invitation to it, no account with
    /// it): where it is not, the change is ended and the refusal commits;</item>
    /// <item>the change, made by the one update that finds it still usable;</item>
    /// <item>the account's address, the change's, verified now; where another account took it
    /// since (the key on an account's address refuses the second), the whole is rolled back, the
    /// change is ended in a transaction of its own, and the confirmation is refused;</item>
    /// <item>the account's other changes, and every recovery not yet used (its link is in the old
    /// mailbox), ended;</item>
    /// <item>the account's security event, which holds neither address, and an audit row in each
    /// team the account is a live member of, which holds both (#433, ruling 100);</item>
    /// <item><paramref name="beforeCommit"/>, given what was done and the address the account had:
    /// the notice to it is sent there.</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// <para>
    /// Whatever <paramref name="beforeCommit"/> throws rolls everything back and is thrown on, so
    /// that no address is changed whose old address was not told. The one failure it cannot undo
    /// is the commit's own, after it ran: the old address was told of a change that was not made.
    /// </para>
    /// <para>
    /// The transaction follows <paramref name="cancel"/> until <paramref name="beforeCommit"/> is
    /// begun, and not after: from then the caller's going away cuts neither what
    /// <paramref name="beforeCommit"/> does (its own bound is the caller's to give it) nor the
    /// commit, which is bounded by the driver's wait for a statement's answer (its command
    /// timeout, 30 seconds), as every statement is. A caller gone before it is begun rolls the
    /// whole back, and <paramref name="beforeCommit"/> is never run.
    /// </para>
    /// <para>
    /// The account's row is held whole from the start to the end, so that the address's update
    /// (the address has a unique key) raises no lock: every step of the account waits, and so does
    /// any row written that points at the account (a sign-in's pass or event), until the notice is
    /// sent and the change committed or rolled back.
    /// </para>
    /// <para>
    /// Where the address was taken at that instant, the change is ended by a second transaction
    /// that does not follow <paramref name="cancel"/>, so that a caller gone by then does not
    /// leave the change open: it is cut at <see cref="EndingTakes"/> instead, and the cut is
    /// thrown as a <see cref="DatabaseException"/>.
    /// </para>
    /// </remarks>
    /// <param name="pass">The SHA-256 of the account's pass.</param>
    /// <param name="link">The SHA-256 of the link's token.</param>
    /// <param name="cancel">The caller's cancellation, which cuts the transaction only until <paramref name="beforeCommit"/> is begun.</param>
    /// <returns>What was done, or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public async Task<SignInStep<AddressChanged>> ConfirmAddressAsync(
        byte[] pass,
        byte[] link,
        Func<AddressChanged, Task> beforeCommit,
        CancellationToken cancel
    )
    {
        Guid? changing = null;

        // The transaction's own cancellation, which follows the caller's until it is let go.
        using var asker = new CancellationTokenSource();
        using var following = cancel.Register(asker.Cancel);
        try
        {
            return await database.InTransactionAsync(
                Role,
                async transaction =>
                {
                    if (await HoldAccountOfPassAsync(transaction, pass, SignInSql.HoldAccountWhole) is not { UserId: var user } held)
                    {
                        return Refuse<AddressChanged>("the pass is not an account's pass that is unexpired");
                    }

                    if (await transaction.ReadOptionalAsync(SignInSql.AddressChangeToUse, new AddressChangeAt(link)) is not { } found)
                    {
                        return Refuse<AddressChanged>("the link names no change of address that can be made: unknown, made, ended or expired");
                    }

                    if (found.UserId != user)
                    {
                        return Refuse<AddressChanged>("the link names another account's change of address");
                    }

                    if (held.CreatedAt <= found.CreatedAt)
                    {
                        return Refuse<AddressChanged>("the pass was not made after the change was asked for: confirming takes the passkey again");
                    }

                    if (await AddressIsHadAsync(transaction, found.NewEmail))
                    {
                        await transaction.RunAsync(SignInSql.EndAddressChange, new RowId(found.Id));
                        return Refuse<AddressChanged>("the address was taken since it was asked for: an account has it, or a team invited it");
                    }

                    if (await transaction.ReadOptionalAsync(SignInSql.UseAddressChange, new AddressChangeOf(found.Id, user)) is null)
                    {
                        return Refuse<AddressChanged>("the change of address was made, ended or expired while it was confirmed");
                    }

                    var account = new AccountId(user);
                    var old = await transaction.ReadOneAsync(SignInSql.AddressOfAccount, account);
                    changing = found.Id;
                    await transaction.RunAsync(SignInSql.ChangeAddress, new NewAddress(user, found.NewEmail));
                    await transaction.RunAsync(SignInSql.EndAddressChanges, account);
                    await transaction.RunAsync(SignInSql.EndRecoveries, account);
                    await transaction.RunAsync(
                        SignInSql.RecordAddressChange,
                        new SecurityEvent(Guid.CreateVersion7(), user, $"by change {found.Id}")
                    );
                    var told = $"from {old.Email} to {found.NewEmail}";
                    foreach (var membership in await transaction.ReadAsync(SignInAcrossTeamsSql.LiveMembershipsOfAccount, account))
                    {
                        await transaction.RunAsync(
                            SignInSql.AuditAddressChange,
                            new AddressAudit(membership.TeamId, Guid.CreateVersion7(), user, membership.Id, told)
                        );
                    }

                    var made = new AddressChanged(user, found.Id, old.Email);

                    // Let go once and looked at once: either the caller had gone before the
                    // notice, or nothing of the caller's reaches the transaction again.
                    following.Dispose();
                    asker.Token.ThrowIfCancellationRequested();
                    await beforeCommit(made);
                    return new SignInStep<AddressChanged>.Done(made);
                },
                asker.Token
            );
        }
        catch (DatabaseException taken) when (taken.IsUniqueViolationOf(AccountAddressKey) && changing is { } change)
        {
            using var ending = new CancellationTokenSource(EndingTakes);
            try
            {
                await database.InTransactionAsync(
                    Role,
                    async transaction =>
                    {
                        await transaction.RunAsync(SignInSql.EndAddressChange, new RowId(change));
                        return change;
                    },
                    ending.Token
                );
            }
            catch (OperationCanceledException) when (ending.IsCancellationRequested)
            {
                throw new DatabaseException($"the database did not end the change within {EndingTakes.TotalSeconds} seconds");
            }

            return Refuse<AddressChanged>("another account took the address while the change was confirmed");
        }
    }

    internal static readonly TimeSpan EndingTakes = TimeSpan.FromSeconds(5);

    private static async Task<bool> AddressIsHadAsync(Transaction transaction, string address)
    {
        var asked = new Address(address);
        return (await transaction.ReadOneAsync(SignInAcrossTeamsSql.PendingInvitationOfAddress, asked)).IsTaken
            || (await transaction.ReadOneAsync(SignInSql.AccountOfAddress, asked)).IsTaken;
    }

    private static async Task<PassRow?> HoldAccountOfPassAsync(Transaction transaction, byte[] pass, Statement<AccountId, AccountRow> hold)
    {
        var at = new PassAt(pass);
        if (
            await transaction.ReadOptionalAsync(SignInSql.PassOf, at) is not { } named
            || await transaction.ReadOptionalAsync(hold, new AccountId(named.UserId)) is null
            || await transaction.ReadOptionalAsync(SignInSql.PassOf, at) is not { IsOpen: true, TeamId: null } held
        )
        {
            return null;
        }

        return held;
    }

    private static SignInStep<T> Refuse<T>(string why) => new SignInStep<T>.Refused(why);
}

public sealed record RecoveryToMake(
    string Address,
    byte[] TokenHash,
    DateTimeOffset ExpiresAt,
    DateTimeOffset AccountSince,
    int PerAccount,
    DateTimeOffset EnvironmentFrom,
    int PerEnvironment,
    int PerEnvironmentAtMost
);

public abstract record RecoveryAsking
{
    private RecoveryAsking() { }

    public sealed record Made(Guid Account, Guid Recovery) : RecoveryAsking;

    public sealed record NoAccount : RecoveryAsking;

    public sealed record AccountAtItsCap : RecoveryAsking;

    public sealed record EnvironmentAtItsCap(bool First) : RecoveryAsking;
}

public sealed record AccountPage(Guid Account, string Address, IReadOnlyList<AccountEvent> Events, bool MoreEvents, IReadOnlyList<AccountPasskey> Passkeys);

public sealed record AccountEvents(IReadOnlyList<AccountEvent> Entries, bool More);

public sealed record AccountEvent(Guid Id, string Kind, DateTimeOffset At, string? Detail);

public sealed record AddressChangeToMake(
    byte[] Pass,
    string Address,
    byte[] TokenHash,
    DateTimeOffset ExpiresAt,
    DateTimeOffset AccountSince,
    int PerAccount,
    DateTimeOffset EnvironmentFrom,
    int PerEnvironment
);

public abstract record AddressAsking
{
    private AddressAsking() { }

    public sealed record Made(Guid Account, Guid Change) : AddressAsking;

    public sealed record Unavailable(Guid Account, Guid Change) : AddressAsking;

    public sealed record PassEnded : AddressAsking;

    public sealed record AccountAtItsCap : AddressAsking;

    public sealed record EnvironmentAtItsCap : AddressAsking;
}

public sealed record AddressChanged(Guid Account, Guid Change, string OldAddress);

public abstract record RecoveryOpening
{
    private RecoveryOpening() { }

    public sealed record Opened(Guid Ceremony, string OptionsJson, string Address) : RecoveryOpening;

    public sealed record Refused : RecoveryOpening
    {
        private Refused() { }

        public static Refused Instance { get; } = new();
    }
}

public sealed record Recovered(
    Guid Account,
    Guid Recovery,
    Guid Credential,
    int PasskeysRemoved,
    int PassesRemoved,
    int CodesEnded,
    int SignInsEnded,
    int TeamsTold
);

public sealed record SignInCeremony(string OptionsJson, string State);

public sealed record SignInOpening(Guid Ceremony, string OptionsJson);

public sealed record AssertedPasskey(Guid Account, byte[] CredentialId, uint SignCount);

public sealed record PassToMake(byte[] Hash, DateTimeOffset ExpiresAt);

/// <summary>A code to make: the SHA-256 of its token, the PKCE challenge, and when it ends.</summary>
public sealed record CodeToMake(byte[] Hash, byte[] Challenge, DateTimeOffset ExpiresAt, byte[]? ViewHash = null);

/// <summary>A sign-in to make: the SHA-256 of its token, and when it ends.</summary>
public sealed record SessionToMake(byte[] Hash, DateTimeOffset ExpiresAt, byte[]? ViewBindingHash = null, bool IsClient = false);

public sealed record SignedIn(Guid Account, IReadOnlyList<TeamOfAccount> Teams, IReadOnlyList<MarkedTeamOfAccount> Deleting);

public sealed record PassOfTeam(Guid Account, Guid Team);

/// <param name="TeamName">For a linked program alone.</param>
public sealed record SignInMade(Guid SignIn, Guid Account, Guid Team, string? TeamName = null);

public abstract record SignInStep<T>
{
    private SignInStep() { }

    public sealed record Done(T Made) : SignInStep<T>;

    public sealed record Refused(string Why) : SignInStep<T>;
}

public sealed record Declared(DateOnly BirthDate, string Country)
{
    public static readonly DateOnly Earliest = new(1900, 1, 1);
}

public sealed record InvitationKey(Guid Team, byte[] TokenHash);

public sealed record Registrant(Guid Account, string Address, string PersonName);

public sealed record RegistrationCeremony(string OptionsJson, string State);

public sealed record Invited(string TeamName, string Role, string Address, string PersonName, bool GuardianConsent);

public abstract record InvitationOpening
{
    private InvitationOpening() { }

    public sealed record Opened(Guid Ceremony, string OptionsJson, Invited Invited, bool HasAccount) : InvitationOpening;

    public sealed record Refused : InvitationOpening
    {
        private Refused() { }

        public static Refused Instance { get; } = new();
    }

    public sealed record TeamDeleting : InvitationOpening
    {
        private TeamDeleting() { }

        public static TeamDeleting Instance { get; } = new();
    }
}

public sealed record VerifiedPasskey(
    Guid Account,
    byte[] CredentialId,
    byte[] PublicKey,
    uint SignCount,
    bool IsBackupEligible,
    string[]? Transports
);

public abstract record InvitationAcceptance
{
    private InvitationAcceptance() { }

    public sealed record Accepted(Guid Account, Guid Team, Guid Membership, Guid Credential) : InvitationAcceptance;

    public sealed record NotAllowed(string Rule) : InvitationAcceptance;

    public sealed record Refused : InvitationAcceptance
    {
        private Refused() { }

        public static Refused Instance { get; } = new();
    }
}

public sealed record NewTeam(
    string Name,
    string OwnerName,
    string OwnerAddress,
    byte[] TokenHash,
    DateTimeOffset ExpiresAt,
    InvitationCounts? Counts = null,
    Guid? TestTeam = null,
    NewTestMember? TestMember = null
);

/// <summary>A test team's second member, invited as an engineer by the owner's person (#974).</summary>
public sealed record NewTestMember(string Address, byte[] TokenHash);

public sealed record InvitationCounts(DateTimeOffset DayFrom, DateTimeOffset AddressFrom, int PerEnvironment, int PerAddress);

public abstract record TeamMaking
{
    private TeamMaking() { }

    public sealed record Made(Guid Team, Guid Person, Guid Invitation, Guid? MemberInvitation = null) : TeamMaking;

    public sealed record AtACount(bool Environment) : TeamMaking;
}
