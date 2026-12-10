using System.Security.Cryptography;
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

    /// <summary>The hash of a token nobody was given.</summary>
    public static byte[] MadeUp() => SHA256.HashData(Guid.NewGuid().ToByteArray());

    /// <summary>
    /// A team with its owner, signed in, as slice 4's flows make one (#434 B2, B9), each step a
    /// transaction of the sign-in service's: make-team, enrolling by the owner's invitation, and
    /// a sign-in by passkey that ends in the web app's session. So every right those flows rest
    /// on is used here, and a team table gets one row a team.
    /// </summary>
    public static async Task<TeamOf> MakeTeamAsync(TestCluster cluster, string name, CancellationToken cancel)
    {
        var made = new TeamOf(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            MadeUp(),
            Guid.CreateVersion7(),
            RandomNumberGenerator.GetBytes(16)
        );
        var invited = MadeUp();
        await AsSignInAsync(
            cluster,
            async connection =>
            {
                // make-team: the registry row, the anchor row, the owner's person and invitation.
                await connection.RunAsync("insert into operator.team (id, name) values (@team, @name)", cancel, ("team", made.Team), ("name", name));
                await connection.RunAsync("insert into team.team (team_id) values (@team)", cancel, ("team", made.Team));
                await connection.RunAsync(
                    "insert into team.person (team_id, id, name) values (@team, @person, @name)",
                    cancel,
                    ("team", made.Team),
                    ("person", made.Person),
                    ("name", $"Owner of {name}")
                );
                await connection.RunAsync(
                    """
                    insert into team.invitation (team_id, id, email, role, person_id, token_hash, expires_at)
                    values (@team, @id, @email, 'owner', @person, @hash, now() + interval '7 days')
                    """,
                    cancel,
                    ("team", made.Team),
                    ("id", made.Invitation),
                    ("email", $"owner@{name}.example"),
                    ("person", made.Person),
                    ("hash", invited)
                );
            },
            cancel
        );
        await AsSignInAsync(
            cluster,
            async connection =>
            {
                // Enrolling: a registration ceremony bound to the invitation, used once; the
                // account, its address verified by the invitation; its first passkey; the
                // membership the invitation names; the invitation accepted and its address
                // cleared; a security event.
                var ceremony = await connection.ScalarAsync<Guid>(
                    """
                    insert into account.webauthn_ceremony (kind, state, team_id, invitation_id, expires_at)
                    values ('registration', '{}', @team, @invitation, now() + interval '5 minutes') returning id
                    """,
                    cancel,
                    ("team", made.Team),
                    ("invitation", made.Invitation)
                );
                Assert.Equal(
                    made.Invitation,
                    await connection.ScalarAsync<Guid>(
                        """
                        update account.webauthn_ceremony set used_at = now()
                        where id = @id and used_at is null and expires_at > now() returning invitation_id
                        """,
                        cancel,
                        ("id", ceremony)
                    )
                );
                const string Pending = """
                    from team.invitation
                    where team_id = @team and id = @invitation and token_hash = @hash and accepted_at is null and expires_at > now()
                    """;
                (string, object)[] invitation = [("team", made.Team), ("invitation", made.Invitation), ("hash", invited)];
                await connection.RunAsync(
                    $"insert into account.user_account (id, email, email_verified_at, name) select @user, email, now(), @name {Pending}",
                    cancel,
                    [.. invitation, ("user", made.User), ("name", $"Owner of {name}")]
                );
                await connection.RunAsync(
                    """
                    insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
                    values (@user, 1, @credential, @key, 0, true, '{internal,hybrid}')
                    """,
                    cancel,
                    ("user", made.User),
                    ("credential", made.Credential),
                    ("key", RandomNumberGenerator.GetBytes(77))
                );
                await connection.RunAsync(
                    $"insert into team.membership (team_id, id, person_id, user_id, role) select team_id, @id, person_id, @user, role {Pending}",
                    cancel,
                    [.. invitation, ("id", made.Membership), ("user", made.User)]
                );
                await connection.RunAsync(
                    "update team.invitation set accepted_at = now(), email = null where team_id = @team and id = @invitation",
                    cancel,
                    invitation[..2]
                );
                await connection.RunAsync(
                    "insert into account.user_security_event (user_id, kind, detail) values (@user, 'enrolled', @name)",
                    cancel,
                    ("user", made.User),
                    ("name", name)
                );
            },
            cancel
        );
        await AsSignInAsync(
            cluster,
            async connection =>
            {
                // Signing in: an assertion ceremony, which names no user; the passkey found by
                // its id, its counter and last use written; the account's teams; a pass for the
                // account, then one for the account and the team picked, which ends when the
                // first does; the code of the redirect; the code redeemed with the PKCE verifier,
                // which makes the sign-in; a security event.
                var ceremony = await connection.ScalarAsync<Guid>(
                    "insert into account.webauthn_ceremony (kind, state, expires_at) values ('authentication', '{}', now() + interval '5 minutes') returning id",
                    cancel
                );
                await connection.RunAsync(
                    "update account.webauthn_ceremony set used_at = now() where id = @id and used_at is null and expires_at > now()",
                    cancel,
                    ("id", ceremony)
                );
                Assert.Equal(
                    made.User,
                    await connection.ScalarAsync<Guid>(
                        "update account.credential set sign_count = 1, last_used_at = now() where credential_id = @credential returning user_id",
                        cancel,
                        ("credential", made.Credential)
                    )
                );
                Assert.Equal(
                    name,
                    await connection.ScalarAsync<string>(
                        "select string_agg(t.name, ',') from team.membership m join operator.team t on t.id = m.team_id where m.user_id = @user",
                        cancel,
                        ("user", made.User)
                    )
                );
                var (asserted, pass, code, verifier) = (MadeUp(), MadeUp(), MadeUp(), RandomNumberGenerator.GetBytes(32));
                await connection.RunAsync(
                    "insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @pass, now() + interval '5 minutes')",
                    cancel,
                    ("user", made.User),
                    ("pass", asserted)
                );
                Assert.Equal(
                    1,
                    await connection.RunAsync(
                        """
                        insert into account.page_pass (user_id, team_id, pass_hash, expires_at)
                        select user_id, @team, @pass, expires_at from account.page_pass
                        where pass_hash = @asserted and team_id is null and expires_at > now()
                        """,
                        cancel,
                        ("team", made.Team),
                        ("pass", pass),
                        ("asserted", asserted)
                    )
                );
                await connection.RunAsync(
                    """
                    insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at)
                    select user_id, team_id, 'web', @code, @challenge, now() + interval '60 seconds'
                    from account.page_pass where pass_hash = @pass and team_id is not null and expires_at > now()
                    """,
                    cancel,
                    ("code", code),
                    ("challenge", SHA256.HashData(verifier)),
                    ("pass", pass)
                );
                Assert.Equal(
                    1,
                    await connection.RunAsync(
                        """
                        update account.auth_code set used_at = now()
                        where code_hash = @code and used_at is null and expires_at > now() and pkce_challenge = sha256(@verifier)
                        """,
                        cancel,
                        ("code", code),
                        ("verifier", verifier)
                    )
                );
                await connection.RunAsync(
                    """
                    insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at)
                    select @id, user_id, team_id, 'browser', @hash, now() + interval '30 days' from account.auth_code where code_hash = @code
                    """,
                    cancel,
                    ("id", made.SignIn),
                    ("hash", made.Hash),
                    ("code", code)
                );
                await connection.RunAsync(
                    "insert into account.sign_in_use (sign_in_id, last_seen_at) values (@id, now())",
                    cancel,
                    ("id", made.SignIn)
                );
                await connection.RunAsync(
                    "insert into account.user_security_event (user_id, kind, detail) values (@user, 'signed in', @name)",
                    cancel,
                    ("user", made.User),
                    ("name", name)
                );
            },
            cancel
        );
        return made;
    }

    /// <summary>Another member of a team: an account, the team's record of the person, the membership.</summary>
    /// <returns>The membership's id and the account's.</returns>
    public static async Task<(Guid Membership, Guid User)> AddMemberAsync(
        TestCluster cluster,
        TeamOf team,
        string name,
        string role,
        CancellationToken cancel
    )
    {
        var (user, person, membership) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await AsSignInAsync(
            cluster,
            async connection =>
            {
                await connection.RunAsync(
                    "insert into account.user_account (id, email) values (@user, @email)",
                    cancel,
                    ("user", user),
                    ("email", $"member@{user:N}.example")
                );
                await connection.RunAsync(
                    "insert into team.person (team_id, id, name) values (@team, @person, @name)",
                    cancel,
                    ("team", team.Team),
                    ("person", person),
                    ("name", name)
                );
                await connection.RunAsync(
                    "insert into team.membership (team_id, id, person_id, user_id, role) values (@team, @id, @person, @user, @role)",
                    cancel,
                    ("team", team.Team),
                    ("id", membership),
                    ("person", person),
                    ("user", user),
                    ("role", role)
                );
            },
            cancel
        );
        return (membership, user);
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
                    values (@id, @user, @team, 'browser', @hash, now() + interval '30 days')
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
