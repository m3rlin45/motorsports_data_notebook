using System.Security.Cryptography;

namespace InfernoCloud.Data;

/// <summary>
/// What the sign-in service and its commands do in the main database (#434 B2, B9), each a method
/// that is one transaction as the sign-in service's role. It holds the program's
/// <see cref="MainDatabase"/>; the statements are in <see cref="SignInSql"/> and
/// <see cref="SignInAcrossTeamsSql"/>.
/// </summary>
/// <remarks>
/// <para>
/// A method that writes a membership names who acts first (<see cref="Actor"/>; #433, ruling 90):
/// a membership's statement is a <see cref="MembershipWrite{TArguments}"/>, which a transaction
/// that has named no actor refuses to send. An owner's or an admin's step on the members page
/// names the acting member's person in that team, once the pass has named the member.
/// </para>
/// <para>
/// An account's row is what keeps a recovery and the steps of signing in from running beside each
/// other (<see cref="FinishRecoveryAsync"/>), and a transaction that holds it takes it before any
/// other row of the account, so that no two wait on each other:
/// </para>
/// <list type="bullet">
/// <item>a recovery's finish holds it (<c>for no key update</c>) once its link names the account,
/// before it uses its ceremony; an ask for a recovery holds it the same way, as it finds the
/// account;</item>
/// <item>an ask for a change of address (<see cref="AskAddressChangeAsync"/>) holds it the same
/// way once a plain read of the pass has named the account, and reads the pass again after;</item>
/// <item>a confirmation of a change of address (<see cref="ConfirmAddressAsync"/>) holds it whole
/// (<c>for update</c>) at the same point, since it changes the address, which has a unique key, and
/// so would raise a lesser hold: the one lock is taken once, at the start, and keeps off a row
/// written that points at the account as well, until the confirmation ends;</item>
/// <item>a deletion of the account (<see cref="DeleteAccountAsync"/>) holds it as a recovery does,
/// then its passkeys, so that a sign-in under way, which holds its passkey and then shares the
/// account's key for its pass, ends first; it takes the account whole only as it deletes it;</item>
/// <item>a passkey added or removed on the account's page (<see cref="BeginNewPasskeyAsync"/>,
/// <see cref="AddPasskeyAsync"/>, <see cref="RemovePasskeyAsync"/>) holds it as a recovery does,
/// once a plain read of the pass has named the account, and reads the pass again after; a removal
/// then holds the passkeys, as a deletion does; a passkey given another name
/// (<see cref="RenamePasskeyAsync"/>) shares it, as the account's page does;</item>
/// <item>a step that turns a pass or a code into the next thing (<see cref="PickTeamAsync"/>,
/// <see cref="MakeCodeAsync"/>, <see cref="RedeemCodeAsync"/>) shares it (<c>for share</c>) as
/// soon as a plain read has named the account, and reads its pass or uses its code only after;
/// the account's page (<see cref="ReadAccountAsync"/>) and the members page
/// (<see cref="ReadMembersAsync"/>) share it the same way;</item>
/// <item>a step of the members page that changes something takes every account it names in the
/// order of their ids, the pass's own shared and the others held or shared, before the team's lock
/// and any membership (<see cref="HoldMembersStepAsync"/>);</item>
/// <item><see cref="FinishSignInAsync"/> takes none of it: the passkey's own row keeps it from a
/// recovery, which deletes the passkeys before it deletes the passes. A sign-in that moved the
/// passkey's counter first is waited for and its pass is deleted; one that comes second finds no
/// passkey.</item>
/// </list>
/// <para>
/// A row written that points at the account (a pass, a code, an event) takes only the key's share
/// of it, which a hold does not keep off and a confirmation's does: such a row waits for the
/// confirmation, its notice's send included. No holder of that share waits on a row a
/// confirmation holds, so the two do not wait on each other.
/// </para>
/// </remarks>
/// <param name="database">The main database, signed in to as the sign-in service's login.</param>
public sealed partial class SignInDatabase(MainDatabase database)
{
    /// <summary>The role the sign-in service's login takes in every transaction (Schema/Roles.cs).</summary>
    internal const string Role = "signin_role";

    /// <summary>The audit row's action for a team the operator made.</summary>
    internal const string TeamMadeAction = "team made";

    /// <summary>
    /// make-team (#434 B9): a new team's registry row, its anchor row, the owner's person, the
    /// owner's invitation and the team's audit row for it, in one transaction: all of them or none,
    /// the operator named as who acts. Its ids are made here. The sign-in service's login may make
    /// a team; that it is never done by a request is kept by its callers: the command alone calls
    /// this.
    /// <para>
    /// <paramref name="beforeCommit"/> runs once every row is written and before the transaction
    /// commits, given the ids made (the command mails the owner's invitation there, #434 slice 5):
    /// whatever it throws rolls everything back and is thrown on, so that no team is left whose
    /// invitation was not sent. It is given no part of the transaction. The one failure it cannot
    /// undo is the commit's own, after it has run: the command reports that, since the database
    /// keeps only the hash of the invitation's token and no link can be sent again.
    /// </para>
    /// </summary>
    /// <remarks>
    /// The address may be an account's, or invited by other teams (#434 slice 6): an account joins
    /// a second team by an invitation to its own address (#433, ruling 97), which it accepts with
    /// its passkey, and of two invitations to an address that has no account the first accepted
    /// makes the account and the second is accepted by it.
    /// Where it is given counts, the owner's invitation is held to the environment's day of
    /// invitations and the address's window, as a member's is (#433, ruling 98); runs at once can
    /// pass them together, by as many as run.
    /// </remarks>
    /// <param name="team">The team, its owner and the invitation's token's hash.</param>
    /// <param name="beforeCommit">What is done with the team made before it is committed.</param>
    /// <returns>The team made.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached, before or at the commit.</exception>
    public Task<TeamMaking> MakeTeamAsync(NewTeam team, Func<TeamMaking.Made, Task> beforeCommit, CancellationToken cancel) =>
        database.InTransactionAsync<TeamMaking>(
            Role,
            async transaction =>
            {
                if (team.Counts is { } counts)
                {
                    if ((await transaction.ReadOneAsync(SignInAcrossTeamsSql.Invitations, new Since(counts.DayFrom))).Count >= counts.PerEnvironment)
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

                var made = new TeamMaking.Made(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
                await transaction.RunAsync(SignInSql.MakeRegistryRow, new RegistryRow(made.Team, team.Name));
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
                await beforeCommit(made);
                return made;
            },
            cancel,
            Actor.Operator
        );

    /// <summary>
    /// Opens an invitation (#434 B2, B7; slice 6): the invitation the link names, if it can be
    /// accepted now, and a ceremony bound to it, of the kind its address asks. Where no account has
    /// the address, a registration: the new account's id is made here and handed to
    /// <paramref name="beginRegistration"/>, which makes the passkey library's options and its
    /// state. Where an account has it, an assertion for that account's passkey (#433, ruling 97):
    /// <paramref name="beginSignIn"/> makes options that name no account and list no passkey, as a
    /// sign-in's do, so that the page learns of the account only that there is one. The ceremony
    /// keeps the state, single use, until <paramref name="ends"/>.
    /// </summary>
    /// <param name="invitation">The invitation, as its link names it.</param>
    /// <param name="ends">When the ceremony can no longer be answered.</param>
    /// <param name="beginRegistration">The passkey library, given the account to be and what it may ask of the database.</param>
    /// <param name="beginSignIn">The passkey library, given what it may ask of the database: an assertion for nobody named.</param>
    /// <returns>
    /// The ceremony with the library's options, what the page shows and whether an account has the
    /// address; or a refusal that says nothing of why (unknown, accepted, expired, revoked, naming
    /// no person), and nothing is written.
    /// </returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>
    /// Accepts an invitation (#434 B2, B4: a step that touches an account and a team, one
    /// transaction of the sign-in service's). The ceremony is used first, by the one update that
    /// finds it unused and unexpired, before anything is verified; it must be the link's
    /// invitation's, which must still be acceptable. Then by the ceremony's kind:
    /// <list type="bullet">
    /// <item>a registration (no account had the address): <paramref name="declared"/> must be
    /// given, a country where the service is offered (<see cref="Countries"/>) and a birth date of
    /// someone the invitation may take (<see cref="Ages"/>: 13; 18 for an owner's; 16 where it
    /// carries no guardian's consent), else it is refused before anything else is read; no account
    /// may have the address now;
    /// <paramref name="verifyRegistration"/> (the passkey library) must accept the answer against
    /// the ceremony's state; the account, which the passkey names, is named as who acts, the
    /// invitation is closed and its address cleared, by the one update that finds it pending, and
    /// the account (its address the invitation's, verified now, with the date and the country it
    /// declared; refused whole where another invitation to the address made an account
    /// meanwhile), its first passkey, the membership and the account's event 'enrolled' are
    /// written;</item>
    /// <item>an assertion (an account had the address; #433, ruling 97):
    /// <see cref="AcceptWithAccountAsync"/>.</item>
    /// </list>
    /// The membership is scoped where the invitation says so, and carries its guardian's consent,
    /// confirmed by whoever invited. Its audit row is the trigger's, naming the account. Last, the account's pass
    /// (no team), as <see cref="FinishSignInAsync"/> makes one, so that the page can go on to the
    /// team and the web app's code by the same steps as a sign-in (#433 rulings 88, 101), and the
    /// team's pass is made only where <see cref="PickTeamAsync"/> finds the membership live.
    /// </summary>
    /// <remarks>
    /// A refusal commits what was written before it, which is the ceremony used and nothing else:
    /// an answer that fails uses its ceremony too, and makes no pass. A refusal found after
    /// something else was written gives the transaction up (<see cref="Transaction.Abandon"/>), the
    /// ceremony's use included. Anything the database refuses rolls the whole back as well.
    /// </remarks>
    /// <param name="invitation">The invitation, as its link names it.</param>
    /// <param name="ceremony">The ceremony the answer is to.</param>
    /// <param name="declared">What a new account declares; none for an account that exists, which is not asked.</param>
    /// <param name="today">Today's date (UTC), from which the ages are worked out.</param>
    /// <param name="verifyRegistration">
    /// The passkey library, for a registration: given the ceremony's state and what it may ask of
    /// the database, the passkey and the account it is for, or null when it refuses the answer.
    /// </param>
    /// <param name="verifySignIn">
    /// The passkey library, for an assertion: given the ceremony's state and what it may ask of the
    /// database, the passkey with its new counter and the account it is of, or null when it refuses
    /// the answer.
    /// </param>
    /// <param name="pass">The account's pass to make: the SHA-256 of its token, and when it ends.</param>
    /// <returns>What was made, or a refusal that says nothing of why.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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
                    // An account that exists is not asked (#433, ruling 94): its stored date decides.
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

                // The team's row in the registry, shared, and the team active as it is then: a
                // mark of the team (#433, ruling 107) waits for this acceptance, or this waits for
                // the mark and is refused. Taken before the invitation is held, as every step that
                // holds both takes the registry's row first.
                if (await transaction.ReadOptionalAsync(SignInSql.ShareRegistryRow, new TeamAt(invitation.Team)) is not { IsTaken: true })
                {
                    return InvitationAcceptance.Refused.Instance;
                }

                // The account acts for itself, and is known from here: the passkey is its.
                await transaction.ActAsAsync(Actor.User(passkey.Account));
                var closing = new InvitationOf(invitation.Team, found.Id);
                if (await transaction.ReadOptionalAsync(SignInSql.CloseInvitation, closing) is not { } closed)
                {
                    return InvitationAcceptance.Refused.Instance;
                }

                if (await transaction.ReadOptionalAsync(SignInSql.MakeAccount, new NewAccount(passkey.Account, closed.Email, born, declared.Country)) is null)
                {
                    // Another invitation to the address made its account meanwhile: that account
                    // accepts this one by its passkey, from a fresh opening.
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

    /// <summary>
    /// The membership an invitation makes: its role and person, scoped where it says so (#433,
    /// ruling 96), and the guardian's consent it carries, confirmed by whoever invited (ruling 95).
    /// </summary>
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

    /// <summary>
    /// An invitation accepted by the passkey of the account that has its address (#434 slice 6;
    /// #433, ruling 97), once its ceremony is used and the invitation found acceptable. In order:
    /// <paramref name="verify"/> (the passkey library) must accept the answer against the
    /// ceremony's state and the passkey the database holds; the account the passkey names is
    /// shared (<see cref="SignInSql.ShareAccount"/>), before any other row of it and of the team, so
    /// that its recovery and a confirmation of a change of its address run before or after and
    /// never beside; its address, read under that hold, must be the invitation's; its ages, by its
    /// stored birth date, a bool each (<see cref="SignInSql.AccountWasBornBy"/>), must be those the
    /// invitation asks (<see cref="Ages"/>; none stored is none); then the team's
    /// lock (<see cref="SignInSql.HoldTeam"/>), asked once more where the owner changed while it
    /// waited, which puts the acceptance in line with every step of the members page of the team;
    /// an owner's invitation (make-team's) takes none, its team having no owner yet; the team must
    /// have no membership of the account or of the invitation's person, live or ended; the
    /// passkey's counter must rise (or stay at zero), which reads the passkey again under the
    /// hold, since a recovery deletes passkeys; the account is named as who acts, and the
    /// invitation closed, by the one update that finds it pending; then the membership with the
    /// invitation's role and person, the account's events 'passkey used' and 'joined' (naming the
    /// team), and the account's pass. Nothing of the account's other teams, its sign-ins or its
    /// passkeys but this one's counter is touched, and nothing of an earlier membership of the
    /// team: a member removed and invited back has a new membership, and the sign-ins the removal
    /// ended stay ended. A refusal commits what came before it and nothing more.
    /// </summary>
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

        // The team's row in the registry, shared, and the team active as it is then, before the
        // team's lock: a mark of the team (#433, ruling 107), which holds the row and then the
        // team's lock, waits for this acceptance, or this waits for the mark and is refused.
        if (await transaction.ReadOptionalAsync(SignInSql.ShareRegistryRow, new TeamAt(team)) is not { IsTaken: true })
        {
            return InvitationAcceptance.Refused.Instance;
        }

        // The ages, by the stored birth date, a bool each (#433, ruling 94): an account with none
        // is under every age. Its country is not asked: one it declared was taken then, and one
        // made before countries were asked has none.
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

        // A recovery that deleted the passkey since the library read it leaves no row here. Moved
        // before the invitation is closed, so that every refusal commits what came before it (the
        // ceremony used; past this point, the counter the verified answer carried) and nothing more.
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

    /// <summary>
    /// Opens an assertion ceremony for signing in (#434 B2): <paramref name="begin"/> (the passkey
    /// library) makes the options and its state; the ceremony keeps the state, single use, until
    /// <paramref name="ends"/>. It names no account, no team and no invitation.
    /// </summary>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>
    /// Finishes a sign-in by passkey (#434 B2), in order: the ceremony is used, by the one update
    /// that finds it unused and unexpired, before anything is verified; <paramref name="verify"/>
    /// (the passkey library) must accept the answer against the ceremony's state and the passkey
    /// the database holds; the passkey's counter must rise, or stay at zero where the
    /// authenticator keeps none, whatever the library held it to, and is written with the
    /// passkey's last use; then the account's security event, the account's pass (no team) and
    /// the teams the account has a live membership of.
    /// </summary>
    /// <remarks>
    /// A refusal commits what was written before it, which is the ceremony used and nothing else,
    /// and writes no event: nothing names the account of an answer that was not verified.
    /// </remarks>
    /// <param name="ceremony">The ceremony the answer is to.</param>
    /// <param name="verify">
    /// The passkey library: given the ceremony's state and what it may ask of the database, the
    /// passkey with its new counter and the account it is of, or null when it refuses the answer.
    /// </param>
    /// <param name="pass">The pass to make: the SHA-256 of its token, and when it ends.</param>
    /// <returns>The account and its teams, or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

                // A recovery that deleted the passkey since the library read it leaves no row here.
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

    /// <summary>
    /// The team picked on the sign-in host (#434 B2): the pass's account's row is shared (see the
    /// class's remarks), then the account's pass, unexpired, must be one that names no team, and
    /// the account must have a live membership of <paramref name="team"/>; then a second pass for
    /// the account and the team, which ends when the first does. A pass is never changed.
    /// </summary>
    /// <param name="pass">The SHA-256 of the account's pass.</param>
    /// <param name="team">The team picked.</param>
    /// <param name="teamPass">The SHA-256 of the team's pass to make.</param>
    /// <returns>The account and the team, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>
    /// The one-time code of the redirect to the web app (#434 B2): the pass's account's row is
    /// shared (see the class's remarks), then the pass, unexpired, must be a team's; the code is
    /// for its account and its team, holds the PKCE challenge, and can be redeemed once until it
    /// ends.
    /// </summary>
    /// <param name="pass">The SHA-256 of the team's pass.</param>
    /// <param name="code">The code to make: the SHA-256 of its token, the PKCE challenge (32 bytes), and when it ends.</param>
    /// <returns>The account and the team, or a refusal with its reason for the log; nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

    /// <summary>
    /// The web app's code redeemed (#434 B2), in order: the code's account's row is shared (see
    /// the class's remarks); the code is used, by the one update that finds it unused and
    /// unexpired, before the verifier is compared; the SHA-256 of the verifier must be the code's
    /// challenge (compared in constant time); the account must still have a live membership of
    /// the code's team; then the sign-in, its last use and the account's security event.
    /// </summary>
    /// <remarks>
    /// A refusal commits what was written before it, which is the code used and nothing else: a
    /// wrong verifier spends the code.
    /// </remarks>
    /// <param name="code">The SHA-256 of the code.</param>
    /// <param name="verifier">The SHA-256 of the PKCE verifier.</param>
    /// <param name="session">The sign-in to make: the SHA-256 of its token, and when it ends.</param>
    /// <returns>The sign-in made, or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<SignInMade>> RedeemCodeAsync(byte[] code, byte[] verifier, SessionToMake session, CancellationToken cancel) =>
        database.InTransactionAsync(
            Role,
            async transaction =>
            {
                // The account's row first, shared (see the class's remarks), then the code is used:
                // a recovery that ran meanwhile has used it already.
                var at = new CodeAt(code);
                if (
                    await transaction.ReadOptionalAsync(SignInSql.AccountOfCode, at) is not { } owner
                    || await transaction.ReadOptionalAsync(SignInSql.ShareAccount, new AccountId(owner.UserId)) is null
                    || await transaction.ReadOptionalAsync(SignInSql.SpendCode, at) is not { } spent
                )
                {
                    return Refuse<SignInMade>("the code is not open: unknown, used or expired");
                }

                if (!CryptographicOperations.FixedTimeEquals(spent.PkceChallenge, verifier))
                {
                    return Refuse<SignInMade>("the verifier does not answer the code's challenge");
                }

                if (!(await transaction.ReadOneAsync(SignInSql.LiveMembership, new MemberAt(spent.TeamId, spent.UserId))).IsTaken)
                {
                    return Refuse<SignInMade>("the account has no live membership of the code's team");
                }

                var made = new SignInMade(Guid.CreateVersion7(), spent.UserId, spent.TeamId);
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

    /// <summary>
    /// A sign-in ended by its token (#434 B2, sign-out), with the account's security event, if
    /// the token's hash names one not already ended.
    /// </summary>
    /// <param name="token">The SHA-256 of the sign-in's token.</param>
    /// <returns>The sign-in ended, or null when the hash names none that was not ended already.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<Guid?> EndSignInAsync(byte[] token, CancellationToken cancel) =>
        database.InTransactionAsync<Guid?>(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.EndSignIn, new TokenAt(token)) is not { } ended)
                {
                    return null;
                }

                await transaction.RunAsync(
                    SignInSql.RecordSignOut,
                    new SecurityEvent(Guid.CreateVersion7(), ended.UserId, $"sign-in {ended.Id} to team {ended.TeamId}")
                );
                return ended.Id;
            },
            cancel
        );

    /// <summary>
    /// A pass by its hash, read after its account's row is shared (see the class's remarks): a
    /// plain read names the account, and the pass is read again once the row is had, as a
    /// recovery that ran meanwhile has deleted it. Null when no pass has the hash.
    /// </summary>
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

    // --- Recovery by email (#434, "The email address, and recovery"; slice 5) ------------------

    /// <summary>
    /// A recovery of the account an address names (#434, slice 5), if it may have one now: the
    /// account, its address verified, found and its row held (so that two asks for one account
    /// are counted one after the other); fewer than <see cref="RecoveryToMake.PerAccount"/> of
    /// the account's recoveries made after <see cref="RecoveryToMake.AccountSince"/>; and of
    /// every account's made from <see cref="RecoveryToMake.EnvironmentFrom"/> on, fewer than
    /// <see cref="RecoveryToMake.PerEnvironmentAtMost"/> where the account has none of its own
    /// in its window, fewer than <see cref="RecoveryToMake.PerEnvironment"/> where it has. Then the
    /// account's recoveries neither used nor ended are ended, and the new one is made: only the
    /// latest link works.
    /// </summary>
    /// <remarks>
    /// Where no account may have one, nothing is written. Asks for several accounts at once can
    /// each find the environment under its count and pass it together, by as many as run at once.
    /// </remarks>
    /// <returns>The recovery made, or why none was: for the service's log, never for the page.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

                // The account's first link of its window is held to the higher count, its others
                // to the lower.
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

    /// <summary>
    /// Opens a recovery's link (#434, slice 5): the recovery it names, if it can be used now, and
    /// a registration ceremony bound to it, for a new passkey of the recovery's account.
    /// <paramref name="begin"/> (the passkey library) is given the account (its id, its address as
    /// its name and as the name shown) and makes the options and its state; the ceremony keeps
    /// the state, single use, until <paramref name="ends"/>. Nothing else is written.
    /// </summary>
    /// <param name="link">The SHA-256 of the link's token.</param>
    /// <returns>The ceremony with the library's options and the account's address; or a refusal (unknown, used, ended or expired), and nothing is written.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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

                // Every sign-in of the account. The linked analyzers of slice 8 end here too,
                // with the account's sign-ins; a team's upload helpers are the team's and are not
                // the account's to end.
                var signIns = await transaction.ReadAsync(SignInSql.EndSignIns, account);

                var made = new Recovered(found.UserId, found.Id, credential, passkeys.Count, passes.Count, codes.Count, signIns.Count, 0);
                var detail =
                    $"by recovery {found.Id}: passkey {credential} saved, {passkeys.Count} passkeys and {passes.Count} passes removed, "
                    + $"{codes.Count} codes and {signIns.Count} sign-ins ended";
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

    /// <summary>The unique key on an account's address, which a change of address can meet.</summary>
    private const string AccountAddressKey = "user_account_email_key";

    /// <summary>
    /// The account a pass is of, if it is an account's pass (no team) and unexpired: by a plain
    /// read, holding nothing. What a step that answers at once asks before it is taken in hand.
    /// </summary>
    /// <param name="pass">The SHA-256 of the pass.</param>
    /// <returns>The account, or null.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<Guid?> AccountOfPassAsync(byte[] pass, CancellationToken cancel) =>
        database.InTransactionAsync<Guid?>(
            Role,
            async transaction =>
                await transaction.ReadOptionalAsync(SignInSql.PassOf, new PassAt(pass)) is { IsOpen: true, TeamId: null } found
                    ? found.UserId
                    : null,
            cancel
        );

    /// <summary>
    /// The account's page (#434 B2, slice 5): the account's address, its latest security events,
    /// newest first, at most <paramref name="most"/>, and its passkeys, for an account's pass (no
    /// team) that is unexpired. The account's row is shared first, as a step of signing in shares it, and
    /// the pass read again after: what is read is the account as it was after any recovery or
    /// change of address that ran beside it.
    /// </summary>
    /// <param name="pass">The SHA-256 of the pass.</param>
    /// <param name="most">How many events at most.</param>
    /// <returns>The address and the events, or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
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
        return new AccountPage(user, address.Email, await EventsAsync(transaction, user, most), await PasskeysAsync(transaction, account));
    }

    /// <summary>The account's newest events, at most <paramref name="most"/>, as its page shows them.</summary>
    private static async Task<IReadOnlyList<AccountEvent>> EventsAsync(Transaction transaction, Guid account, int most) =>
        [
            .. (await transaction.ReadAsync(SignInSql.EventsOfAccount, new EventsOf(account, most))).Select(row =>
                new AccountEvent(row.Kind, new DateTimeOffset(DateTime.SpecifyKind(row.At, DateTimeKind.Utc)), row.Detail)
            ),
        ];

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
    /// included, or a team has a pending invitation to it, which would make an account of it),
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
                if (await AddressIsHadAsync(transaction, change.Address))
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

    /// <summary>
    /// The longest the transaction that ends a change whose address was taken as it was confirmed
    /// may take: it does not follow the caller, who may have gone, and is cut at this instead, as
    /// a database that failed (the change is left as it was).
    /// </summary>
    internal static readonly TimeSpan EndingTakes = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Whether an address cannot be given to an account: a team has a pending invitation to it
    /// (accepting it makes an account of the address, or is done by the account that has it, #433
    /// ruling 97: an account that took it would join that team), or an account has it.
    /// </summary>
    private static async Task<bool> AddressIsHadAsync(Transaction transaction, string address)
    {
        var asked = new Address(address);
        return (await transaction.ReadOneAsync(SignInAcrossTeamsSql.PendingInvitationOfAddress, asked)).IsTaken
            || (await transaction.ReadOneAsync(SignInSql.AccountOfAddress, asked)).IsTaken;
    }

    /// <summary>
    /// The pass, its account's row held by <paramref name="hold"/> once a plain read has named it
    /// and the pass read again after: the pass as then read, where it is still the account's own
    /// (no team) and unexpired, else null.
    /// </summary>
    /// <param name="hold"><see cref="SignInSql.HoldAccount"/> or <see cref="SignInSql.HoldAccountWhole"/>.</param>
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

/// <summary>A recovery to ask for (#434, slice 5): whose, its link's token's hash, when it ends, and the limits it is held to.</summary>
/// <param name="Address">The address, lower-case, as an account keeps it.</param>
/// <param name="TokenHash">The SHA-256 of the link's token, which is never stored.</param>
/// <param name="ExpiresAt">When the link can no longer be used.</param>
/// <param name="AccountSince">The account's recoveries made after this are counted.</param>
/// <param name="PerAccount">How many of those there may be before another is refused.</param>
/// <param name="EnvironmentFrom">Every account's recoveries made from this on are counted.</param>
/// <param name="PerEnvironment">How many of those there may be before an account that has one since <paramref name="AccountSince"/> is refused another.</param>
/// <param name="PerEnvironmentAtMost">How many of those there may be before any account is refused one, its first since <paramref name="AccountSince"/> included.</param>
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

/// <summary>What became of an ask for a recovery. Only the service's log is told which.</summary>
public abstract record RecoveryAsking
{
    private RecoveryAsking() { }

    /// <summary>A recovery of the account is made, and its link is to be mailed.</summary>
    public sealed record Made(Guid Account, Guid Recovery) : RecoveryAsking;

    /// <summary>No account has the address with the address verified: nothing is written.</summary>
    public sealed record NoAccount : RecoveryAsking;

    /// <summary>The account has had as many recoveries as it may in the window: nothing is written.</summary>
    public sealed record AccountAtItsCap : RecoveryAsking;

    /// <summary>
    /// The environment has made as many recoveries as it may in the day: nothing is written.
    /// <paramref name="First"/>: the account had none in its window, so the higher count was met
    /// (<see cref="RecoveryToMake.PerEnvironmentAtMost"/>); else the lower
    /// (<see cref="RecoveryToMake.PerEnvironment"/>).
    /// </summary>
    public sealed record EnvironmentAtItsCap(bool First) : RecoveryAsking;
}

/// <summary>An account's page: its address, its latest security events, newest first, and its passkeys, in the order of their places.</summary>
public sealed record AccountPage(Guid Account, string Address, IReadOnlyList<AccountEvent> Events, IReadOnlyList<AccountPasskey> Passkeys);

/// <summary>A security event of an account, as its page shows it.</summary>
/// <param name="Kind">What happened, in a few words of ours.</param>
/// <param name="At">When.</param>
/// <param name="Detail">What it concerned, in ids of ours; null where there is nothing more.</param>
public sealed record AccountEvent(string Kind, DateTimeOffset At, string? Detail);

/// <summary>A change of address to ask for (#434, slice 5): whose pass asks, the address, its link's token's hash, when it ends, and the counts it is held to.</summary>
/// <param name="Pass">The SHA-256 of the account's pass.</param>
/// <param name="Address">The address asked for, lower-case, as an account keeps it.</param>
/// <param name="TokenHash">The SHA-256 of the link's token, which is never stored.</param>
/// <param name="ExpiresAt">When the link can no longer be confirmed.</param>
/// <param name="AccountSince">The account's changes asked for after this are counted.</param>
/// <param name="PerAccount">How many of those there may be before another is refused.</param>
/// <param name="EnvironmentFrom">Every account's changes asked for from this on are counted.</param>
/// <param name="PerEnvironment">How many of those there may be before any account is refused one.</param>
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

/// <summary>What became of an ask for a change of address. Only the service's log is told which.</summary>
public abstract record AddressAsking
{
    private AddressAsking() { }

    /// <summary>The change is written, and its link is to be mailed to the address asked for.</summary>
    public sealed record Made(Guid Account, Guid Change) : AddressAsking;

    /// <summary>The address cannot be had (an account has it, or a team invited it): the change is written ended, with no address, and nothing is mailed.</summary>
    public sealed record Unavailable(Guid Account, Guid Change) : AddressAsking;

    /// <summary>The pass is no longer an account's live pass: nothing is written.</summary>
    public sealed record PassEnded : AddressAsking;

    /// <summary>The account has asked for as many changes as it may in the window: nothing is written.</summary>
    public sealed record AccountAtItsCap : AddressAsking;

    /// <summary>The environment's accounts have asked for as many changes as they may in the day: nothing is written.</summary>
    public sealed record EnvironmentAtItsCap : AddressAsking;
}

/// <summary>A change of address made: the account, the change, and the address the account had, to which the notice goes.</summary>
public sealed record AddressChanged(Guid Account, Guid Change, string OldAddress);

/// <summary>What became of a recovery's link opened.</summary>
public abstract record RecoveryOpening
{
    private RecoveryOpening() { }

    /// <summary>A ceremony is open for it: the library's options, and the account's address, which the page shows.</summary>
    public sealed record Opened(Guid Ceremony, string OptionsJson, string Address) : RecoveryOpening;

    /// <summary>It cannot be used, for a reason not said; nothing is written.</summary>
    public sealed record Refused : RecoveryOpening
    {
        private Refused() { }

        /// <summary>The refusal.</summary>
        public static Refused Instance { get; } = new();
    }
}

/// <summary>A recovery finished: what was saved, removed and ended, and how many teams were told.</summary>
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

/// <summary>What the passkey library made for an assertion.</summary>
/// <param name="OptionsJson">The options the page hands the browser.</param>
/// <param name="State">The library's state, which the ceremony keeps and the page never sees.</param>
public sealed record SignInCeremony(string OptionsJson, string State);

/// <summary>An assertion ceremony opened, and the library's options for it.</summary>
public sealed record SignInOpening(Guid Ceremony, string OptionsJson);

/// <summary>A passkey the library verified an assertion by, its new counter, and the account it is of.</summary>
public sealed record AssertedPasskey(Guid Account, byte[] CredentialId, uint SignCount);

/// <summary>A pass to make: the SHA-256 of its token, and when it ends.</summary>
public sealed record PassToMake(byte[] Hash, DateTimeOffset ExpiresAt);

/// <summary>A code to make: the SHA-256 of its token, the PKCE challenge, and when it ends.</summary>
public sealed record CodeToMake(byte[] Hash, byte[] Challenge, DateTimeOffset ExpiresAt, byte[]? ViewHash = null);

/// <summary>A sign-in to make: the SHA-256 of its token, and when it ends.</summary>
public sealed record SessionToMake(byte[] Hash, DateTimeOffset ExpiresAt, byte[]? ViewBindingHash = null);

/// <summary>An account signed in on the sign-in host, and the teams it may pick.</summary>
/// <param name="Deleting">The teams the account is a live member of that are marked for deletion (#433, ruling 107), which cannot be picked.</param>
public sealed record SignedIn(Guid Account, IReadOnlyList<TeamOfAccount> Teams, IReadOnlyList<MarkedTeamOfAccount> Deleting);

/// <summary>A pass's account and team.</summary>
public sealed record PassOfTeam(Guid Account, Guid Team);

/// <summary>A sign-in made: its id, its account and its team.</summary>
public sealed record SignInMade(Guid SignIn, Guid Account, Guid Team);

/// <summary>
/// What became of a step of signing in: done, with what it made, or refused. The reason of a
/// refusal is for the service's log; the page is told nothing of it.
/// </summary>
public abstract record SignInStep<T>
{
    private SignInStep() { }

    /// <summary>The step is done.</summary>
    public sealed record Done(T Made) : SignInStep<T>;

    /// <summary>The step is refused, for <paramref name="Why"/>.</summary>
    public sealed record Refused(string Why) : SignInStep<T>;
}

/// <summary>
/// What a new account declares when it accepts an invitation (#434 B7; #433, ruling 94): its
/// birth date and its country of residence, two upper-case letters of ISO 3166-1.
/// </summary>
public sealed record Declared(DateOnly BirthDate, string Country)
{
    /// <summary>The earliest birth date taken, as the table's check has it.</summary>
    public static readonly DateOnly Earliest = new(1900, 1, 1);
}

/// <summary>An invitation as its link names it: its team, and the SHA-256 of its token.</summary>
public sealed record InvitationKey(Guid Team, byte[] TokenHash);

/// <summary>The account an invitation is to make, as the passkey library is told of it.</summary>
/// <param name="Account">The new account's id: the WebAuthn user handle.</param>
/// <param name="Address">The invitation's address, which becomes the account's.</param>
/// <param name="PersonName">The name the team wrote for the person the invitation names.</param>
public sealed record Registrant(Guid Account, string Address, string PersonName);

/// <summary>What the passkey library made for a registration.</summary>
/// <param name="OptionsJson">The options the page hands the browser.</param>
/// <param name="State">The library's state, which the ceremony keeps and the page never sees.</param>
public sealed record RegistrationCeremony(string OptionsJson, string State);

/// <summary>What an invitation's page shows.</summary>
/// <param name="GuardianConsent">Whether the invitation carries a guardian's consent, which decides who under 16 may join by it.</param>
public sealed record Invited(string TeamName, string Role, string Address, string PersonName, bool GuardianConsent);

/// <summary>What became of an invitation opened.</summary>
public abstract record InvitationOpening
{
    private InvitationOpening() { }

    /// <summary>A ceremony is open for it: a registration, or where an account has the address (<c>HasAccount</c>) an assertion for that account's passkey.</summary>
    public sealed record Opened(Guid Ceremony, string OptionsJson, Invited Invited, bool HasAccount) : InvitationOpening;

    /// <summary>It cannot be accepted, for a reason not said; nothing is written.</summary>
    public sealed record Refused : InvitationOpening
    {
        private Refused() { }

        /// <summary>The refusal.</summary>
        public static Refused Instance { get; } = new();
    }

    /// <summary>
    /// It could be accepted but for its team, which is marked for deletion (#433, ruling 107):
    /// the team cannot be joined now. Nothing is written.
    /// </summary>
    public sealed record TeamDeleting : InvitationOpening
    {
        private TeamDeleting() { }

        /// <summary>The answer.</summary>
        public static TeamDeleting Instance { get; } = new();
    }
}

/// <summary>A passkey the library accepted, and the account it is for.</summary>
public sealed record VerifiedPasskey(
    Guid Account,
    byte[] CredentialId,
    byte[] PublicKey,
    uint SignCount,
    bool IsBackupEligible,
    string[]? Transports
);

/// <summary>What became of an answer to an invitation's ceremony.</summary>
public abstract record InvitationAcceptance
{
    private InvitationAcceptance() { }

    /// <summary>The membership is made, and the account with its first passkey where it was new; <c>Credential</c> is the passkey made or used.</summary>
    public sealed record Accepted(Guid Account, Guid Team, Guid Membership, Guid Credential) : InvitationAcceptance;

    /// <summary>
    /// The person may not join by it (#434 B7; #433, rulings 16, 94 and 95): too young for it, or
    /// living where the service is not offered. Refused as any other, nothing but the ceremony's
    /// use written; <paramref name="Rule"/> says which, for the log, and never holds the date or
    /// the country.
    /// </summary>
    public sealed record NotAllowed(string Rule) : InvitationAcceptance;

    /// <summary>It is refused, for a reason not said; nothing but the ceremony's use is written.</summary>
    public sealed record Refused : InvitationAcceptance
    {
        private Refused() { }

        /// <summary>The refusal.</summary>
        public static Refused Instance { get; } = new();
    }
}

/// <summary>A team to make, its owner's address checked and lower-case.</summary>
/// <param name="Name">The team's name, in the registry.</param>
/// <param name="OwnerName">The owner's name, on the team's record of the owner (<c>team.person</c>).</param>
/// <param name="OwnerAddress">The address the owner's invitation is for.</param>
/// <param name="TokenHash">The SHA-256 of the invitation's token, which is never stored.</param>
/// <param name="ExpiresAt">When the invitation can no longer be accepted.</param>
/// <param name="Counts">
/// The invitations' counts the owner's is held to, the environment's and the address's (#433,
/// ruling 98: make-team's among them); null where none is, as for a test's team.
/// </param>
public sealed record NewTeam(
    string Name,
    string OwnerName,
    string OwnerAddress,
    byte[] TokenHash,
    DateTimeOffset ExpiresAt,
    InvitationCounts? Counts = null
);

/// <summary>The counts an invitation across teams is held to (#433, ruling 98).</summary>
/// <param name="DayFrom">The start of the UTC day the environment's count is taken from.</param>
/// <param name="AddressFrom">The start of the address's window.</param>
/// <param name="PerEnvironment">How many invitations the environment makes in a UTC day.</param>
/// <param name="PerAddress">How many invitations an address is sent in its window.</param>
public sealed record InvitationCounts(DateTimeOffset DayFrom, DateTimeOffset AddressFrom, int PerEnvironment, int PerAddress);

/// <summary>What became of a team to make.</summary>
public abstract record TeamMaking
{
    private TeamMaking() { }

    /// <summary>It is made: the team, the owner's person, the owner's invitation.</summary>
    public sealed record Made(Guid Team, Guid Person, Guid Invitation) : TeamMaking;

    /// <summary>A count is reached, the environment's day or the address's window: nothing is made.</summary>
    /// <param name="Environment">Whether it is the environment's day; else the address's window.</param>
    public sealed record AtACount(bool Environment) : TeamMaking;
}
