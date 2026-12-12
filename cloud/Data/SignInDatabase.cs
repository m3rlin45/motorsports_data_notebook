using System.Security.Cryptography;

namespace InfernoCloud.Data;

/// <summary>
/// What the sign-in service and its commands do in the main database (#434 B2, B9), each a method
/// that is one transaction as the sign-in service's role. It holds the program's
/// <see cref="MainDatabase"/>; the statements are in <see cref="SignInSql"/> and
/// <see cref="SignInAcrossTeamsSql"/>.
/// </summary>
/// <param name="database">The main database, signed in to as the sign-in service's login.</param>
public sealed class SignInDatabase(MainDatabase database)
{
    /// <summary>The role the sign-in service's login takes in every transaction (Schema/Roles.cs).</summary>
    internal const string Role = "signin_role";

    /// <summary>The audit row's action for a team the operator made.</summary>
    internal const string TeamMadeAction = "team made";

    /// <summary>
    /// make-team (#434 B9): a new team's registry row, its anchor row, the owner's person, the
    /// owner's invitation and the team's audit row for it, in one transaction: all of them or none.
    /// Its ids are made here. The sign-in service's login may make a team; that it is never done
    /// by a request is kept by its callers: the command alone calls this.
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
    /// The address must be free: no team has a pending invitation to it that has not expired, and
    /// no account has it (a second team for an account comes with #434's slice 6). Both are asked
    /// inside the transaction, at the database's default isolation (read committed), before
    /// anything is written, the invitation first: an enrolment that accepts the address's
    /// invitation and makes its account between the two questions is then seen by one of them.
    /// Two runs at once for one address can both find it free and both invite it: no key holds an
    /// invitation's address unique, and only the key on an account's address refuses a second
    /// account, when the second invitation is accepted.
    /// </remarks>
    /// <param name="team">The team, its owner and the invitation's token's hash.</param>
    /// <param name="beforeCommit">What is done with the team made before it is committed; not run when the address is not free.</param>
    /// <returns>The team made, or why it was not: nothing is written then.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached, before or at the commit.</exception>
    public Task<TeamMaking> MakeTeamAsync(NewTeam team, Func<TeamMaking.Made, Task> beforeCommit, CancellationToken cancel) =>
        database.InTransactionAsync<TeamMaking>(
            Role,
            async transaction =>
            {
                var address = new Address(team.OwnerAddress);
                if ((await transaction.ReadOneAsync(SignInAcrossTeamsSql.PendingInvitationOfAddress, address)).IsTaken)
                {
                    return new TeamMaking.AddressIsInvited();
                }

                if ((await transaction.ReadOneAsync(SignInSql.AccountOfAddress, address)).IsTaken)
                {
                    return new TeamMaking.AddressHasAnAccount();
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
            cancel
        );

    /// <summary>
    /// Opens an invitation for enrolling (#434 B2, B7): the invitation the link names, if it can
    /// be accepted now, and a registration ceremony bound to it. The new account's id is made
    /// here and handed to <paramref name="begin"/>, which makes the passkey library's options and
    /// its state; the ceremony keeps the state, single use, until <paramref name="ends"/>.
    /// </summary>
    /// <param name="invitation">The invitation, as its link names it.</param>
    /// <param name="ends">When the ceremony can no longer be answered.</param>
    /// <param name="begin">The passkey library, given the account to be and what it may ask of the database.</param>
    /// <returns>
    /// The ceremony with the library's options and what the page shows; or a refusal that says
    /// nothing of why (unknown, accepted, expired, naming no person, an address that has an
    /// account), and nothing is written.
    /// </returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<InvitationOpening> OpenInvitationAsync(
        InvitationKey invitation,
        DateTimeOffset ends,
        Func<Registrant, IPasskeyLookups, Task<RegistrationCeremony>> begin,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync<InvitationOpening>(
            Role,
            async transaction =>
            {
                var at = new InvitationAt(invitation.Team, invitation.TokenHash);
                if (await transaction.ReadOptionalAsync(SignInSql.InvitationToAccept, at) is not { } found)
                {
                    return InvitationOpening.Refused.Instance;
                }

                var ceremony = await begin(
                    new Registrant(Guid.CreateVersion7(), found.Email, found.PersonName),
                    new PasskeyLookups(transaction)
                );
                var id = Guid.CreateVersion7();
                await transaction.RunAsync(
                    SignInSql.BeginRegistration,
                    new NewRegistration(invitation.Team, id, ceremony.State, found.Id, ends)
                );
                return new InvitationOpening.Opened(
                    id,
                    ceremony.OptionsJson,
                    new Invited(found.TeamName, found.Role, found.Email, found.PersonName)
                );
            },
            cancel
        );

    /// <summary>
    /// Accepts an invitation (#434 B2, B4: a step that touches an account and a team, one
    /// transaction of the sign-in service's). In order: the ceremony is used, by the one update
    /// that finds it unused and unexpired, before anything is verified; it must be the link's
    /// invitation's, which must still be acceptable; <paramref name="verify"/> (the passkey
    /// library) must accept the answer against the ceremony's state; then the invitation is
    /// closed and its address cleared, by the one update that finds it pending, and the account
    /// (its address the invitation's, verified now), its first passkey, the membership (its audit
    /// row is the trigger's) and the account's security event are written.
    /// </summary>
    /// <remarks>
    /// A refusal commits what was written before it, which is the ceremony used and nothing else:
    /// an answer that fails uses its ceremony too. Anything the database refuses rolls the whole
    /// back, the ceremony's use included.
    /// </remarks>
    /// <param name="invitation">The invitation, as its link names it.</param>
    /// <param name="ceremony">The ceremony the answer is to.</param>
    /// <param name="verify">
    /// The passkey library: given the ceremony's state and what it may ask of the database, the
    /// passkey and the account it is for, or null when it refuses the answer.
    /// </param>
    /// <returns>What was made, or a refusal that says nothing of why.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<InvitationAcceptance> AcceptInvitationAsync(
        InvitationKey invitation,
        Guid ceremony,
        Func<string, IPasskeyLookups, Task<VerifiedPasskey?>> verify,
        CancellationToken cancel
    ) =>
        database.InTransactionAsync<InvitationAcceptance>(
            Role,
            async transaction =>
            {
                if (await transaction.ReadOptionalAsync(SignInSql.SpendRegistration, new CeremonyId(ceremony)) is not { } spent)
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

                if (await verify(spent.State, new PasskeyLookups(transaction)) is not { } passkey)
                {
                    return InvitationAcceptance.Refused.Instance;
                }

                var closing = new InvitationOf(invitation.Team, found.Id);
                if (await transaction.ReadOptionalAsync(SignInSql.CloseInvitation, closing) is not { } closed)
                {
                    return InvitationAcceptance.Refused.Instance;
                }

                await transaction.RunAsync(SignInSql.MakeAccount, new NewAccount(passkey.Account, closed.Email));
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
                await transaction.RunAsync(
                    SignInSql.MakeMembership,
                    new NewMembership(invitation.Team, membership, closed.PersonId, passkey.Account, closed.Role)
                );
                await transaction.RunAsync(
                    SignInSql.RecordEnrolment,
                    new SecurityEvent(
                        Guid.CreateVersion7(),
                        passkey.Account,
                        $"by invitation {found.Id} of team {invitation.Team}, passkey {credential}"
                    )
                );
                return new InvitationAcceptance.Accepted(passkey.Account, invitation.Team, membership, credential);
            },
            cancel
        );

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

                var use = new PasskeyUse(passkey.Account, passkey.CredentialId, passkey.SignCount);
                if (await transaction.ReadOptionalAsync(SignInSql.MovePasskeyCount, use) is not { } moved)
                {
                    return Refuse<SignedIn>("the passkey's counter did not rise above the one stored");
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
                return new SignInStep<SignedIn>.Done(new SignedIn(passkey.Account, teams));
            },
            cancel
        );

    /// <summary>
    /// The team picked on the sign-in host (#434 B2): the account's pass, unexpired, must be one
    /// that names no team, and the account must have a live membership of <paramref name="team"/>;
    /// then a second pass for the account and the team, which ends when the first does. A pass is
    /// never changed.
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
                var found = await transaction.ReadOptionalAsync(SignInSql.PassOf, new PassAt(pass));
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
    /// The one-time code of the redirect to the web app (#434 B2): the pass, unexpired, must be a
    /// team's; the code is for its account and its team, holds the PKCE challenge, and can be
    /// redeemed once until it ends.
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
                var found = await transaction.ReadOptionalAsync(SignInSql.PassOf, new PassAt(pass));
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
                    new NewCode(Guid.CreateVersion7(), found.UserId, team, code.Hash, code.Challenge, code.ExpiresAt)
                );
                return new SignInStep<PassOfTeam>.Done(new PassOfTeam(found.UserId, team));
            },
            cancel
        );

    /// <summary>
    /// The web app's code redeemed (#434 B2), in order: the code is used, by the one update that
    /// finds it unused and unexpired, before the verifier is compared; the SHA-256 of the verifier
    /// must be the code's challenge (compared in constant time); the account must still have a
    /// live membership of the code's team; then the sign-in, its last use and the account's
    /// security event.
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
                if (await transaction.ReadOptionalAsync(SignInSql.SpendCode, new CodeAt(code)) is not { } spent)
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
                await transaction.RunAsync(
                    SignInSql.MakeSignIn,
                    new NewSignIn(made.SignIn, made.Account, made.Team, session.Hash, session.ExpiresAt)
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

    private static SignInStep<T> Refuse<T>(string why) => new SignInStep<T>.Refused(why);
}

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
public sealed record CodeToMake(byte[] Hash, byte[] Challenge, DateTimeOffset ExpiresAt);

/// <summary>A sign-in to make: the SHA-256 of its token, and when it ends.</summary>
public sealed record SessionToMake(byte[] Hash, DateTimeOffset ExpiresAt);

/// <summary>An account signed in on the sign-in host, and the teams it may pick.</summary>
public sealed record SignedIn(Guid Account, IReadOnlyList<TeamOfAccount> Teams);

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
public sealed record Invited(string TeamName, string Role, string Address, string PersonName);

/// <summary>What became of an invitation opened.</summary>
public abstract record InvitationOpening
{
    private InvitationOpening() { }

    /// <summary>A ceremony is open for it.</summary>
    public sealed record Opened(Guid Ceremony, string OptionsJson, Invited Invited) : InvitationOpening;

    /// <summary>It cannot be accepted, for a reason not said; nothing is written.</summary>
    public sealed record Refused : InvitationOpening
    {
        private Refused() { }

        /// <summary>The refusal.</summary>
        public static Refused Instance { get; } = new();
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

    /// <summary>The account is made, with its passkey and its membership.</summary>
    public sealed record Accepted(Guid Account, Guid Team, Guid Membership, Guid Credential) : InvitationAcceptance;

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
public sealed record NewTeam(string Name, string OwnerName, string OwnerAddress, byte[] TokenHash, DateTimeOffset ExpiresAt);

/// <summary>What became of a team to make.</summary>
public abstract record TeamMaking
{
    private TeamMaking() { }

    /// <summary>It is made: the team, the owner's person, the owner's invitation.</summary>
    public sealed record Made(Guid Team, Guid Person, Guid Invitation) : TeamMaking;

    /// <summary>An account has the owner's address: nothing is made.</summary>
    public sealed record AddressHasAnAccount : TeamMaking;

    /// <summary>A team has a pending invitation to the owner's address: nothing is made.</summary>
    public sealed record AddressIsInvited : TeamMaking;
}
