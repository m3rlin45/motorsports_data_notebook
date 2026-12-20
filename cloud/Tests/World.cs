using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>A team as the tests make one: its owner, enrolled by the owner's invitation, and signed in.</summary>
/// <param name="Team">The team's id.</param>
/// <param name="User">The owner's account.</param>
/// <param name="Person">The team's record of the owner.</param>
/// <param name="Membership">The owner's membership.</param>
/// <param name="SignIn">The owner's sign-in to the team.</param>
/// <param name="Hash">The hash of the sign-in's token, which is what the server hands the guard.</param>
/// <param name="Invitation">The owner's invitation, accepted.</param>
/// <param name="Credential">The owner's passkey, by the id the passkey library finds it by.</param>
internal sealed record TeamOf(Guid Team, Guid User, Guid Person, Guid Membership, Guid SignIn, byte[] Hash, Guid Invitation, byte[] Credential);

/// <summary>
/// The database as a deploy leaves it, with teams in it: what the tests of the guard, of the
/// policies and of the tables' own rules start from. Everything is written as the sign-in
/// service would write it, under its login and its role, so that a grant it lacks fails here.
/// </summary>
internal static class World
{
    /// <summary>A new instance after its first deploy: the guard, then every shipped file.</summary>
    /// <param name="reader">
    /// Whether the support reader's login was made before the deploy, which dresses it
    /// (<see cref="TestCluster.AddReaderAsync"/>).
    /// </param>
    public static async Task DeployAsync(TestCluster cluster, CancellationToken cancel, bool reader = false)
    {
        if (await cluster.RestoreDeployAsync(reader, cancel))
        {
            return;
        }

        await DeployFreshAsync(cluster, cancel, reader);
        await cluster.SaveDeployAsync(reader, cancel);
    }

    /// <summary>Runs the first deploy for tests that need to exercise it directly.</summary>
    public static async Task DeployFreshAsync(TestCluster cluster, CancellationToken cancel, bool reader = false)
    {
        await cluster.ResetAsync(cancel);
        if (reader)
        {
            await cluster.AddReaderAsync(cancel);
        }

        await using (var setup = cluster.As(TestCluster.Logins.Setup))
        {
            Assert.True(await Guard.RunAsync(setup, TestCluster.Logins, TestCluster.Admin, _ => { }, cancel));
        }

        await using var migrator = cluster.As(TestCluster.Logins.Migrator, TimeSpan.Zero, errorDetail: true);
        await Migrator.RunAsync(migrator, MigrationFile.Shipped(), TestCluster.Logins, TestCluster.Admin, _ => { }, cancel);
    }

    /// <summary>
    /// make-team's step before its commit where nothing is mailed: the tests' teams have no
    /// invitation to send, their token's hash being made up (<see cref="MadeUp"/>) or their link
    /// read by the test.
    /// </summary>
    public static readonly Func<TeamMaking.Made, Task> Unmailed = _ => Task.CompletedTask;

    /// <summary>The passkey library's assertion for an invitation, where no account has the invitation's address: never asked.</summary>
    public static readonly Func<IPasskeyLookups, Task<SignInCeremony>> NoSignIn = _ =>
        throw new InvalidOperationException("An account has the invitation's address, which this test does not make.");

    /// <summary>The passkey library's check of an answer to an invitation's assertion, where no account has the invitation's address: never asked.</summary>
    public static readonly Func<string, IPasskeyLookups, Task<AssertedPasskey?>> NoAssertion = (_, _) =>
        throw new InvalidOperationException("An invitation's assertion was answered, which this test does not open.");

    /// <summary>
    /// What a made-up adult declares when a test makes a new account and is not about it: 18 and
    /// over, by any test's clock, and living where the service is offered.
    /// </summary>
    public static readonly Declared Adult = new(new DateOnly(1985, 7, 21), "JP");

    /// <summary>Today's date (UTC), as the sign-in service works out ages from it.</summary>
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>The hash of a token nobody was given.</summary>
    public static byte[] MadeUp() => SHA256.HashData(Guid.NewGuid().ToByteArray());

    /// <summary>
    /// A team with its owner, signed in, as slice 4's flows make one (#434 B2, B9): make-team and
    /// enrolling by the owner's invitation, by the data layer's own methods, which production's
    /// command and the sign-in service's routes call; then a sign-in by passkey that ends in the web
    /// app's session; each a transaction of the sign-in service's. So every right those flows rest on is used here, and
    /// a team table gets one row a team, but the audit outbox, which gets the operator's row for
    /// the team made and the trigger's for the owner's membership.
    /// </summary>
    public static async Task<TeamOf> MakeTeamAsync(TestCluster cluster, string name, CancellationToken cancel)
    {
        var invited = MadeUp();
        TeamMaking.Made team;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            team = Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam(name, $"Owner of {name}", OwnerAddress(name), invited, DateTimeOffset.UtcNow.AddDays(7)),
                    Unmailed,
                    cancel
                )
            );
        }

        // Enrolling, by the data layer's own methods, which the sign-in service's routes call: a
        // registration ceremony bound to the invitation, used once; the account, its address
        // verified by the invitation; its first passkey; the membership the invitation names; the
        // invitation accepted and its address cleared; a security event; the account's pass. The
        // passkey library is stood in for: the state is the account's id, and the answer is taken
        // as it is.
        var credential = RandomNumberGenerator.GetBytes(16);
        InvitationAcceptance.Accepted enrolled;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            var signIn = new SignInDatabase(database);
            var key = new InvitationKey(team.Team, invited);
            var opened = Assert.IsType<InvitationOpening.Opened>(
                await signIn.OpenInvitationAsync(
                    key,
                    DateTimeOffset.UtcNow.AddMinutes(5),
                    (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                    NoSignIn,
                    cancel
                )
            );
            enrolled = Assert.IsType<InvitationAcceptance.Accepted>(
                await signIn.AcceptInvitationAsync(
                    key,
                    opened.Ceremony,
                    World.Adult,
                    World.Today,
                    (state, _) =>
                        Task.FromResult<VerifiedPasskey?>(
                            new VerifiedPasskey(Guid.Parse(state), credential, RandomNumberGenerator.GetBytes(77), 0, true, ["internal", "hybrid"])
                        ),
                    NoAssertion,
                    new PassToMake(MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                    cancel
                )
            );
        }

        // Signing in, by the data layer's own methods, which the sign-in service's routes call: an
        // assertion ceremony, which names nobody, used once; the passkey's counter and last use;
        // a security event; the account's pass and its teams; a pass for the team picked, which
        // ends when the first does; the code of the redirect, with the PKCE challenge; the code
        // redeemed with the verifier, which makes the sign-in, its last use and a security event.
        // The passkey library is stood in for: the answer is taken as the owner's passkey with a
        // counter of 1.
        var hash = MadeUp();
        SignInMade signedIn;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            var signIn = new SignInDatabase(database);
            var opened = await signIn.OpenSignInAsync(
                DateTimeOffset.UtcNow.AddMinutes(5),
                _ => Task.FromResult(new SignInCeremony("{}", "{}")),
                cancel
            );
            var (pass, teamPass, code, challenge) = (MadeUp(), MadeUp(), MadeUp(), SHA256.HashData(RandomNumberGenerator.GetBytes(32)));
            var finished = Assert.IsType<SignInStep<SignedIn>.Done>(
                await signIn.FinishSignInAsync(
                    opened.Ceremony,
                    (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(enrolled.Account, credential, 1)),
                    new PassToMake(pass, DateTimeOffset.UtcNow.AddMinutes(5)),
                    cancel
                )
            );
            var only = Assert.Single(finished.Made.Teams);
            Assert.Equal((team.Team, name, "owner"), (only.Id, only.Name, only.Role));

            // The account's page, as the pass shows it: the address and the events so far.
            var page = Assert.IsType<SignInStep<AccountPage>.Done>(await signIn.ReadAccountAsync(pass, SignIn.SignInApi.EventsShown, cancel)).Made;
            Assert.Equal((OwnerAddress(name), "passkey used, enrolled"), (page.Address, string.Join(", ", page.Events.Select(each => each.Kind))));
            Assert.IsType<SignInStep<PassOfTeam>.Done>(await signIn.PickTeamAsync(pass, team.Team, teamPass, cancel));
            Assert.IsType<SignInStep<PassOfTeam>.Done>(
                await signIn.MakeCodeAsync(teamPass, new CodeToMake(code, challenge, DateTimeOffset.UtcNow.AddSeconds(60)), cancel)
            );
            signedIn = Assert.IsType<SignInStep<SignInMade>.Done>(
                    await signIn.RedeemCodeAsync(code, challenge, new SessionToMake(hash, DateTimeOffset.UtcNow.AddDays(90)), cancel)
                )
                .Made;
        }

        var made = new TeamOf(
            team.Team,
            enrolled.Account,
            team.Person,
            enrolled.Membership,
            signedIn.SignIn,
            hash,
            team.Invitation,
            credential
        );
        return made;
    }

    /// <summary>Another member of a team: an account (of age, as <see cref="Adult"/>), the team's record of the person, the membership.</summary>
    /// <returns>The membership's id and the account's.</returns>
    public static async Task<(Guid Membership, Guid User)> AddMemberAsync(
        TestCluster cluster,
        TeamOf team,
        string name,
        string role,
        CancellationToken cancel
    )
    {
        var user = Guid.CreateVersion7();
        await AsSignInAsync(
            cluster,
            connection =>
                connection.RunAsync(
                    "insert into account.user_account (id, email, birth_date, country) values (@user, @email, @born, @country)",
                    cancel,
                    ("user", user),
                    ("email", $"member@{user:N}.example"),
                    ("born", Adult.BirthDate),
                    ("country", Adult.Country)
                ),
            cancel
        );
        return (await JoinAsync(cluster, team.Team, user, name, role, cancel), user);
    }

    /// <summary>An account made a member of a team: the team's record of the person, the membership.</summary>
    /// <returns>The membership's id.</returns>
    public static async Task<Guid> JoinAsync(TestCluster cluster, Guid team, Guid user, string name, string role, CancellationToken cancel)
    {
        var (person, membership) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await AsSignInAsync(
            cluster,
            async connection =>
            {
                await connection.RunAsync(
                    "insert into team.person (team_id, id, name) values (@team, @person, @name)",
                    cancel,
                    ("team", team),
                    ("person", person),
                    ("name", name)
                );
                await connection.RunAsync(
                    "insert into team.membership (team_id, id, person_id, user_id, role) values (@team, @id, @person, @user, @role)",
                    cancel,
                    ("team", team),
                    ("id", membership),
                    ("person", person),
                    ("user", user),
                    ("role", role)
                );
            },
            cancel
        );
        return membership;
    }

    /// <summary>The address of a team's owner as <see cref="MakeTeamAsync"/> makes it.</summary>
    public static string OwnerAddress(string team) => $"owner@{team}.example";

    /// <summary>
    /// A recovery asked for an address (#434, slice 5), by the data layer's own method, which the
    /// sign-in service's route calls, with production's limits unless given others.
    /// </summary>
    /// <returns>What came of it, and the hash of the link's token (the token itself is never needed by the data layer).</returns>
    public static async Task<(RecoveryAsking Asking, byte[] Link)> AskRecoveryAsync(
        TestCluster cluster,
        string address,
        CancellationToken cancel,
        int? perDay = null,
        int? perDayAtMost = null,
        DateTimeOffset? accountSince = null,
        DateTimeOffset? dayFrom = null
    )
    {
        var (link, now) = (MadeUp(), DateTimeOffset.UtcNow);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var asking = await new SignInDatabase(database).AskRecoveryAsync(
            new RecoveryToMake(
                address,
                link,
                now + SignIn.Recovery.Lifetime,
                accountSince ?? now - SignIn.Recovery.Window,
                SignIn.Recovery.PerAddress,
                dayFrom ?? SignIn.Asks.DayOf(now),
                perDay ?? SignIn.MailDay.Production.Recoveries,
                perDayAtMost ?? SignIn.MailDay.Production.RecoveriesAtMost
            ),
            cancel
        );
        return (asking, link);
    }

    /// <summary>
    /// Recoveries of <paramref name="user"/> made now and ended, as if asked for and each replaced
    /// by the next: what the account's window and the environment's day count.
    /// </summary>
    public static async Task PlantRecoveriesAsync(TestCluster cluster, Guid user, int count, CancellationToken cancel)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            """
            insert into account.recovery (user_id, token_hash, expires_at, ended_at)
            select @user, sha256(convert_to(gen_random_uuid()::text, 'UTF8')), now() + interval '30 minutes', now()
            from generate_series(1, @count)
            """,
            cancel,
            ("user", user),
            ("count", count)
        );
    }

    /// <summary>
    /// A recovery's link opened, by the data layer's own method. The passkey library is stood in
    /// for: the state is the account's id.
    /// </summary>
    public static async Task<RecoveryOpening> OpenRecoveryAsync(TestCluster cluster, byte[] link, CancellationToken cancel)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).OpenRecoveryAsync(
            link,
            DateTimeOffset.UtcNow.AddMinutes(5),
            (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
            cancel
        );
    }

    /// <summary>
    /// A recovery finished, by the data layer's own method. The passkey library is stood in for
    /// unless <paramref name="verify"/> is given: the answer is taken as a new passkey with the id
    /// <paramref name="credential"/> for the account the state names.
    /// </summary>
    public static async Task<SignInStep<Recovered>> FinishRecoveryAsync(
        TestCluster cluster,
        byte[] link,
        Guid ceremony,
        byte[] credential,
        CancellationToken cancel,
        Func<string, IPasskeyLookups, Task<VerifiedPasskey?>>? verify = null
    )
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).FinishRecoveryAsync(
            link,
            ceremony,
            verify ?? ((state, _) => Task.FromResult<VerifiedPasskey?>(NewPasskey(Guid.Parse(state), credential))),
            cancel
        );
    }

    /// <summary>A passkey as the stood-in library answers one: the id given, a made-up key, a counter of 0.</summary>
    public static VerifiedPasskey NewPasskey(Guid account, byte[] credential) =>
        new(account, credential, RandomNumberGenerator.GetBytes(77), 0, true, ["internal", "hybrid"]);

    /// <summary>
    /// An account recovered the whole way (asked, opened, finished) by the data layer's own
    /// methods, with a new passkey of the id <paramref name="credential"/>.
    /// </summary>
    public static async Task<Recovered> RecoverAsync(TestCluster cluster, string address, byte[] credential, CancellationToken cancel)
    {
        var (asking, link) = await AskRecoveryAsync(cluster, address, cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        var opened = Assert.IsType<RecoveryOpening.Opened>(await OpenRecoveryAsync(cluster, link, cancel));
        return Assert.IsType<SignInStep<Recovered>.Done>(await FinishRecoveryAsync(cluster, link, opened.Ceremony, credential, cancel)).Made;
    }

    /// <summary>
    /// An account signed in on the sign-in host by the data layer's own methods (an assertion
    /// ceremony, the passkey's counter moved one above the stored one), which gives the account's
    /// pass (no team), unexpired for <paramref name="lasts"/> (five minutes unless given).
    /// </summary>
    /// <returns>The hash of the pass.</returns>
    public static async Task<byte[]> AccountPassAsync(
        TestCluster cluster,
        Guid user,
        byte[] credential,
        CancellationToken cancel,
        TimeSpan? lasts = null
    )
    {
        long count;
        await using (var look = cluster.AsSuperuser())
        {
            count = await look.ScalarAsync<long>(
                "select sign_count from account.credential where user_id = @user and credential_id = @credential",
                cancel,
                ("user", user),
                ("credential", credential)
            );
        }

        var pass = MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        var opened = await signIn.OpenSignInAsync(DateTimeOffset.UtcNow.AddMinutes(5), _ => Task.FromResult(new SignInCeremony("{}", "{}")), cancel);
        Assert.IsType<SignInStep<SignedIn>.Done>(
            await signIn.FinishSignInAsync(
                opened.Ceremony,
                (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(user, credential, (uint)(count + 1))),
                new PassToMake(pass, DateTimeOffset.UtcNow + (lasts ?? SignIn.SignInApi.PassLifetime)),
                cancel
            )
        );
        return pass;
    }

    /// <summary>
    /// A passkey added to an account the whole way by the data layer's own methods, which the
    /// sign-in service's routes call: a fresh pass by the account's passkey <paramref name="by"/>,
    /// the ceremony begun with the account's address, and its answer taken as a new passkey of
    /// the id <paramref name="credential"/>, named <paramref name="label"/>.
    /// </summary>
    public static async Task<SignInStep<PasskeyAdded>> AddPasskeyAsync(
        TestCluster cluster,
        Guid user,
        byte[] by,
        byte[] credential,
        CancellationToken cancel,
        string? label = null
    )
    {
        var pass = await AccountPassAsync(cluster, user, by, cancel);
        string address;
        await using (var look = cluster.AsSuperuser())
        {
            address = await look.ScalarAsync<string>("select email from account.user_account where id = @user", cancel, ("user", user));
        }

        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        var opened = Assert.IsType<SignInStep<NewPasskeyOpening>.Done>(
            await signIn.BeginNewPasskeyAsync(
                pass,
                address,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                cancel
            )
        );
        return await signIn.AddPasskeyAsync(
            pass,
            opened.Made.Ceremony,
            label,
            (state, _) => Task.FromResult<VerifiedPasskey?>(NewPasskey(Guid.Parse(state), credential)),
            cancel
        );
    }

    /// <summary>
    /// A change of address asked for with an account's pass (#434, slice 5), by the data layer's
    /// own method, which the sign-in service's route calls, with this release's counts unless
    /// given others.
    /// </summary>
    /// <returns>What came of it, and the hash of the link's token.</returns>
    public static async Task<(AddressAsking Asking, byte[] Link)> AskAddressChangeAsync(
        TestCluster cluster,
        byte[] pass,
        string address,
        CancellationToken cancel,
        int? perDay = null,
        DateTimeOffset? accountSince = null,
        DateTimeOffset? dayFrom = null
    )
    {
        var (link, now) = (MadeUp(), DateTimeOffset.UtcNow);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var asking = await new SignInDatabase(database).AskAddressChangeAsync(
            new AddressChangeToMake(
                pass,
                address,
                link,
                now + SignIn.AddressChange.Lifetime,
                accountSince ?? now - SignIn.AddressChange.Window,
                SignIn.AddressChange.PerAccount,
                dayFrom ?? SignIn.Asks.DayOf(now),
                perDay ?? SignIn.MailDay.Production.AddressChanges
            ),
            cancel
        );
        return (asking, link);
    }

    /// <summary>
    /// A change of address confirmed with an account's pass, by the data layer's own method. No
    /// notice is sent: the step before the commit does nothing unless <paramref name="beforeCommit"/>
    /// is given.
    /// </summary>
    public static async Task<SignInStep<AddressChanged>> ConfirmAddressAsync(
        TestCluster cluster,
        byte[] pass,
        byte[] link,
        CancellationToken cancel,
        Func<AddressChanged, Task>? beforeCommit = null
    )
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).ConfirmAddressAsync(pass, link, beforeCommit ?? (_ => Task.CompletedTask), cancel);
    }

    /// <summary>
    /// A team's owner's address changed the whole way (signed in, asked, confirmed) by the data
    /// layer's own methods, as the account's page and the change's link do it.
    /// </summary>
    public static async Task<AddressChanged> ChangeAddressAsync(TestCluster cluster, TeamOf team, string address, CancellationToken cancel)
    {
        var pass = await AccountPassAsync(cluster, team.User, team.Credential, cancel);
        var (asking, link) = await AskAddressChangeAsync(cluster, pass, address, cancel);
        Assert.IsType<AddressAsking.Made>(asking);
        var confirming = await AccountPassAsync(cluster, team.User, team.Credential, cancel);
        return Assert.IsType<SignInStep<AddressChanged>.Done>(await ConfirmAddressAsync(cluster, confirming, link, cancel)).Made;
    }

    /// <summary>
    /// Changes of address of <paramref name="user"/> asked for now and ended, as if each was
    /// replaced by the next: what the account's window and the environment's day count.
    /// </summary>
    public static async Task PlantAddressChangesAsync(TestCluster cluster, Guid user, int count, CancellationToken cancel)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            """
            insert into account.address_change (user_id, new_email, token_hash, expires_at, ended_at)
            select @user, 'planted' || n || '@example.com', sha256(convert_to(gen_random_uuid()::text, 'UTF8')), now() + interval '30 minutes', now()
            from generate_series(1, @count) n
            """,
            cancel,
            ("user", user),
            ("count", count)
        );
    }

    /// <summary>A sign-in of an account to a team, as the sign-in service writes one.</summary>
    /// <returns>The hash of its token.</returns>
    public static async Task<byte[]> SignInAsync(TestCluster cluster, Guid team, Guid user, CancellationToken cancel)
    {
        var (id, hash) = (Guid.CreateVersion7(), MadeUp());
        await AsSignInAsync(
            cluster,
            async connection =>
            {
                await connection.RunAsync(
                    """
                    insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at)
                    values (@id, @user, @team, 'browser', @hash, now() + interval '90 days')
                    """,
                    cancel,
                    ("id", id),
                    ("user", user),
                    ("team", team),
                    ("hash", hash)
                );
                await connection.RunAsync("insert into account.sign_in_use (sign_in_id, last_seen_at) values (@id, now())", cancel, ("id", id));
            },
            cancel
        );
        return hash;
    }

    /// <summary>One transaction as the sign-in service: its login, become its role.</summary>
    public static Task AsSignInAsync(TestCluster cluster, Func<NpgsqlConnection, Task> work, CancellationToken cancel) =>
        AsAsync(cluster, TestCluster.Logins.SignIn, Roles.SignIn, work, cancel);

    /// <summary>One transaction, committed, under a login that has become a role of its own.</summary>
    public static async Task AsAsync(
        TestCluster cluster,
        string login,
        string role,
        Func<NpgsqlConnection, Task> work,
        CancellationToken cancel
    )
    {
        await using var database = cluster.As(login, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await connection.RunAsync($"set local role {role}", cancel);
        await work(connection);
        await transaction.CommitAsync(cancel);
    }

    /// <summary>
    /// One transaction as the web server would run a request, without a statement of the
    /// server's own: its login, become its role, hand the guard the token's hash. Rolled back.
    /// </summary>
    /// <param name="hash">The hash to enter with; null to enter nothing.</param>
    public static async Task<T> AsServerAsync<T>(
        TestCluster cluster,
        byte[]? hash,
        Func<NpgsqlConnection, Task<T>> work,
        CancellationToken cancel
    )
    {
        await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await EnterAsync(connection, hash, cancel);
        return await work(connection);
    }

    /// <summary>
    /// One transaction of the support reader's, on the one connection its login may hold: become
    /// its role, do the work, then commit or roll back.
    /// </summary>
    public static async Task<T> AsReaderAsync<T>(
        NpgsqlConnection reader,
        Func<NpgsqlConnection, Task<T>> work,
        CancellationToken cancel,
        bool commit = false,
        System.Data.IsolationLevel level = System.Data.IsolationLevel.ReadCommitted
    )
    {
        await using var transaction = await reader.BeginTransactionAsync(level, cancel);
        await reader.RunAsync($"set local role {Roles.Support}", cancel);
        var done = await work(reader);
        if (commit)
        {
            await transaction.CommitAsync(cancel);
        }
        else
        {
            await transaction.RollbackAsync(cancel);
        }

        return done;
    }

    /// <summary>The support reader enters a team, and commits the entry.</summary>
    public static Task EnterAsReaderAsync(NpgsqlConnection reader, Guid team, CancellationToken cancel, string reason = "Looking into a report from the team") =>
        AsReaderAsync(
            reader,
            connection => connection.RunAsync("select guard.support_enter(@team, @reason)", cancel, ("team", team), ("reason", reason)),
            cancel,
            commit: true
        );

    /// <summary>The first statements of a request, inside a transaction already begun.</summary>
    public static async Task EnterAsync(NpgsqlConnection connection, byte[]? hash, CancellationToken cancel)
    {
        await connection.RunAsync($"set local role {Roles.Team}", cancel);
        if (hash is not null)
        {
            await connection.RunAsync("select * from guard.enter(@hash)", cancel, ("hash", hash));
        }
    }

    /// <summary>Every team table, by name.</summary>
    public static async Task<string[]> TeamTablesAsync(NpgsqlDataSource look, CancellationToken cancel) =>
        await look.ScalarAsync<string[]>(
            """
            select array_agg(c.relname::text order by c.relname)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'team' and c.relkind in ('r', 'p')
            """,
            cancel
        );

    public static async Task<int> RunAsync(
        this NpgsqlConnection connection,
        string statement,
        CancellationToken cancel,
        params (string Name, object Value)[] parameters
    )
    {
        await using var command = new NpgsqlCommand(statement, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(cancel);
    }

    public static async Task<T> ScalarAsync<T>(
        this NpgsqlConnection connection,
        string query,
        CancellationToken cancel,
        params (string Name, object Value)[] parameters
    )
    {
        await using var command = new NpgsqlCommand(query, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(cancel))!;
    }
}
