using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The <c>guard</c> step on a real PostgreSQL 18 (#434 B10; #433, ruling 73): the roles script
/// sets a new instance up, changes nothing when nothing differs, and puts back and reports what
/// was changed by hand.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class GuardTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    private const string RolesUnchanged = "The roles are as the script says. Nothing changed.";
    private const string PoliciesNotYetRun = "The policy script is new to this database: the migrate step applies it.";
    private const string PoliciesUnchanged = "The grants and policies are as the policy script says. Nothing changed.";

    private async Task Migrate()
    {
        await using var migrator = cluster.As(Logins.Migrator, TimeSpan.Zero);
        await Migrator.RunAsync(migrator, [], Logins, TestCluster.Admin, _ => { }, Cancel);
    }

    /// <summary>A run of the guard: whether it passed, and what it said after what it found.</summary>
    private async Task<(bool Passed, List<string> Lines, List<string> Found)> RunGuard()
    {
        var said = new List<string>();
        await using var setup = cluster.As(Logins.Setup, errorDetail: true);
        var passed = await Guard.RunAsync(setup, Logins, TestCluster.Admin, said.Add, Cancel);
        return (
            passed,
            [.. said.Where(line => !line.StartsWith("found: ", StringComparison.Ordinal))],
            [.. said.Where(line => line.StartsWith("found: ", StringComparison.Ordinal))]
        );
    }

    [Fact]
    public async Task AFirstRunSetsANewInstanceUpAndPasses()
    {
        await cluster.ResetAsync(Cancel);

        var result = await RunGuard();

        Assert.True(result.Passed);
        Assert.StartsWith("The roles script is new to this database", result.Lines[^2]);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "f,f,f,f,f,f,f,-1",
            await look.ScalarAsync<string>(
                $"""
                select concat_ws(',', rolcanlogin, rolinherit, rolcreaterole, rolcreatedb, rolsuper,
                    rolreplication, rolbypassrls, rolconnlimit)
                from pg_roles where rolname = '{Roles.Migrator}'
                """,
                Cancel
            )
        );
        Assert.Equal(
            Roles.Migrator,
            await look.ScalarAsync<string>(
                $"select nspowner::regrole::text from pg_namespace where nspname = '{Roles.OperatorSchema}'",
                Cancel
            )
        );
        Assert.Equal(
            $"{Logins.Jobs}=1,{Logins.Master}=2,{Logins.Migrator}=1,{Logins.Server}=8,{Logins.Setup}=1,{Logins.SignIn}=8",
            await look.ScalarAsync<string>(
                """
                select string_agg(rolname || '=' || rolconnlimit, ',' order by rolname)
                from pg_roles where rolname like '%@example.iam'
                """,
                Cancel
            )
        );
        Assert.Equal(ConnectionBudget.ServiceLogin, 8);
    }

    /// <summary>
    /// Each login's limit, the support reader's among them, is the one its constant gives
    /// (<see cref="ConnectionBudget"/>). Their sum is held to nothing (#433, ruling 82).
    /// </summary>
    [Fact]
    public async Task EachLoginsLimitIsItsConstant()
    {
        await World.DeployFreshAsync(cluster, Cancel, reader: true);
        await using var look = cluster.AsSuperuser();

        var limits = await look.ScalarAsync<string>(
            """
            select string_agg(format('%s=%s', rolname, rolconnlimit), ',' order by rolname)
            from pg_roles where rolcanlogin and not rolsuper
            """,
            Cancel
        );

        Assert.Equal(
            $"{Logins.Jobs}={ConnectionBudget.Job},{Logins.Master}={ConnectionBudget.MasterLogin},{Logins.Migrator}={ConnectionBudget.Step},"
                + $"{TestCluster.Reader}={ConnectionBudget.SupportReader},"
                + $"{Logins.Server}={ConnectionBudget.ServiceLogin},{Logins.Setup}={ConnectionBudget.Step},"
                + $"{Logins.SignIn}={ConnectionBudget.ServiceLogin}",
            limits
        );
    }

    /// <summary>
    /// The script sets the limits of the logins it is given in pairs it lines up by place; a login
    /// with no limit beside it would be passed over and keep none. Every login has one, once.
    /// </summary>
    [Fact]
    public void EveryLoginHasItsLimitOnce() =>
        Assert.Equal(Logins.All.Order(StringComparer.Ordinal), Roles.Limits(Logins).Select(limit => limit.Login).Order(StringComparer.Ordinal));

    [Fact]
    public async Task ASecondRunChangesNothing()
    {
        await cluster.ResetAsync(Cancel);
        await RunGuard();
        await using var look = cluster.AsSuperuser();
        var recorded = await look.ScalarAsync<DateTime>("select applied_at from setup.script", Cancel);

        var result = await RunGuard();

        Assert.True(result.Passed);
        Assert.Equal([RolesUnchanged, PoliciesNotYetRun], result.Lines);
        Assert.Equal(recorded, await look.ScalarAsync<DateTime>("select applied_at from setup.script", Cancel));
    }

    [Fact]
    public async Task OnlyTheNamedLoginsConnectAndEachReachesNothing()
    {
        await cluster.ResetAsync(Cancel);
        await RunGuard();
        await using var superuser = cluster.AsSuperuser();
        await superuser.RunAsync("create role stranger login", Cancel);

        try
        {
            await using var stranger = cluster.As("stranger", signedIn: false);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => stranger.ScalarAsync<int>("select 1", Cancel));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);

            await using var server = cluster.As(Logins.Server);
            Assert.Equal(1, await server.ScalarAsync<int>("select 1", Cancel));
            foreach (
                var statement in new[]
                {
                    "select * from setup.script",
                    $"create table {Roles.OperatorSchema}.mine ()",
                    "create temporary table mine ()",
                    $"set role {Roles.Migrator}",
                    "create role another",
                }
            )
            {
                refused = await Assert.ThrowsAsync<PostgresException>(() => server.RunAsync(statement, Cancel));
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
            }
        }
        finally
        {
            await superuser.RunAsync("drop role stranger", Cancel);
        }
    }

    /// <summary>
    /// A migration file cannot make a login or a membership: the database refuses the migrator's
    /// role, whatever a gate on the file's text says (#434, the committee's measurement).
    /// </summary>
    [Fact]
    public async Task TheMigratorsLoginTakesItsRoleAndCannotMakeARoleOrAMembership()
    {
        await cluster.ResetAsync(Cancel);
        await RunGuard();
        await using var migrator = cluster.As(Logins.Migrator);
        await using var connection = await migrator.OpenConnectionAsync(Cancel);

        async Task<string?> Try(string statement)
        {
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await using var command = new NpgsqlCommand($"set local role {Roles.Migrator}; {statement}", connection);
            try
            {
                await command.ExecuteNonQueryAsync(Cancel);
                return null;
            }
            catch (PostgresException refused)
            {
                return refused.SqlState;
            }
        }

        Assert.Null(await Try($"create table {Roles.OperatorSchema}.probe ()"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, await Try("create role sneaky login"));
        Assert.Equal(
            PostgresErrorCodes.InsufficientPrivilege,
            await Try($"grant {Roles.Migrator} to \"{Logins.Server}\"")
        );
        Assert.Equal(
            PostgresErrorCodes.InsufficientPrivilege,
            await Try($"alter role \"{Logins.Server}\" connection limit 50")
        );
    }

    [Fact]
    public async Task AChangeMadeByHandIsPutBackAndFailsTheRunAndTheNextRunPasses()
    {
        await cluster.ResetAsync(Cancel);
        await RunGuard();
        // By hand: another member of the admin role lets the web server become the migrator, and
        // raises its connection limit.
        await using var superuser = cluster.AsSuperuser();
        await superuser.RunAsync(
            $"""
            set role {TestCluster.Admin};
            grant {Roles.Migrator} to "{Logins.Server}";
            alter role "{Logins.Server}" connection limit 50;
            """,
            Cancel
        );

        var result = await RunGuard();

        Assert.False(result.Passed);
        Assert.StartsWith("The roles were not as the last run left them", result.Lines[^2]);
        Assert.Contains(result.Lines, line => line.Contains($"revoke {Roles.Migrator} from \"{Logins.Server}\""));
        Assert.Contains(result.Lines, line => line.Contains($"alter role \"{Logins.Server}\" connection limit 8"));
        Assert.Equal(
            0L,
            await superuser.ScalarAsync<long>(
                $"""
                select count(*) from pg_auth_members
                where roleid = '{Roles.Migrator}'::regrole and member = '"{Logins.Server}"'::regrole
                """,
                Cancel
            )
        );

        var again = await RunGuard();

        Assert.True(again.Passed);
        Assert.Equal([RolesUnchanged, PoliciesNotYetRun], again.Lines);
    }

    [Fact]
    public async Task AChangedScriptIsARelease_ItsDifferencesAreMadeAndTheRunPasses()
    {
        await cluster.ResetAsync(Cancel);
        await RunGuard();
        // The database last saw another script: what differs now is the release's to change.
        await using var superuser = cluster.AsSuperuser();
        await superuser.RunAsync(
            $"""
            update setup.script set hash = 'an earlier script';
            alter role "{Logins.SignIn}" connection limit 3;
            """,
            Cancel
        );

        var result = await RunGuard();

        Assert.True(result.Passed);
        Assert.StartsWith("The roles script has changed since the last run: 1 change(s) made.", result.Lines[^2]);
        Assert.NotEqual("an earlier script", await superuser.ScalarAsync<string>("select hash from setup.script", Cancel));
    }

    /// <summary>The settings stored on the logins, as PostgreSQL keeps them, one login a line: in which database, and what.</summary>
    private static async Task<string> StoredSettingsAsync(NpgsqlDataSource look) =>
        await look.ScalarAsync<string>(
            """
            select coalesce(string_agg(format('%s in %s: %s', r.rolname, coalesce(d.datname, 'every database'), s.setconfig), '; '
                order by r.rolname, s.setdatabase), 'none')
            from pg_db_role_setting s
            join pg_roles r on r.oid = s.setrole
            left join pg_database d on d.oid = s.setdatabase
            """,
            Cancel
        );

    /// <summary>The job runner's settings as the roles script stores them (#650).</summary>
    private static readonly string RunnersSettings =
        $"{Logins.Jobs} in every database: {{idle_in_transaction_session_timeout=10s,statement_timeout=30s}}";

    /// <summary>
    /// The job runner's login has its two timeouts stored on it, in every database, and no other
    /// login has any setting (#650): what its sessions start with.
    /// </summary>
    [Fact]
    public async Task TheJobRunnersLoginHasItsTimeoutsAndNoOtherLoginHasASetting()
    {
        await cluster.ResetAsync(Cancel);

        var result = await RunGuard();

        Assert.True(result.Passed);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(RunnersSettings, await StoredSettingsAsync(look));
        await using var jobs = cluster.As(Logins.Jobs);
        Assert.Equal("30s 10s", await jobs.ScalarAsync<string>("select current_setting('statement_timeout') || ' ' || current_setting('idle_in_transaction_session_timeout')", Cancel));
    }

    /// <summary>
    /// A setting changed by hand between two deploys of one script: a timeout of the runner's
    /// taken away or changed, a setting given to another login, or one given to the runner's in
    /// this database alone. The next run puts the stored settings back as listed, says what it did,
    /// and fails; the run after it passes.
    /// </summary>
    [Theory]
    [InlineData(
        "alter role \"jobrunner@example.iam\" reset statement_timeout",
        new[]
        {
            "each login has exactly its listed settings: alter role \"jobrunner@example.iam\" reset all",
            "each login has exactly its listed settings: alter role \"jobrunner@example.iam\" set idle_in_transaction_session_timeout = '10s'",
            "each login has exactly its listed settings: alter role \"jobrunner@example.iam\" set statement_timeout = '30s'",
        }
    )]
    [InlineData(
        "alter role \"jobrunner@example.iam\" set statement_timeout = '1h'",
        new[]
        {
            "each login has exactly its listed settings: alter role \"jobrunner@example.iam\" reset all",
            "each login has exactly its listed settings: alter role \"jobrunner@example.iam\" set idle_in_transaction_session_timeout = '10s'",
            "each login has exactly its listed settings: alter role \"jobrunner@example.iam\" set statement_timeout = '30s'",
        }
    )]
    [InlineData(
        "alter role \"server@example.iam\" set statement_timeout = '30s'",
        new[] { "each login has exactly its listed settings: alter role \"server@example.iam\" reset all" }
    )]
    [InlineData(
        "alter role \"jobrunner@example.iam\" in database inferno_test set statement_timeout = 0",
        new[] { "each login has exactly its listed settings: alter role \"jobrunner@example.iam\" in database inferno_test reset all" }
    )]
    public async Task ASettingChangedByHandIsPutBackAndFailsTheRunAndTheNextRunPasses(string planted, string[] putBack)
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);
        await using var superuser = cluster.AsSuperuser();
        await superuser.RunAsync($"set role {TestCluster.Admin}; {planted}", Cancel);
        Assert.NotEqual(RunnersSettings, await StoredSettingsAsync(superuser));

        var result = await RunGuard();

        Assert.False(result.Passed);
        Assert.Equal(putBack, result.Lines.Take(putBack.Length));
        Assert.Equal(
            $"The roles were not as the last run left them, and the script has not changed: {putBack.Length} change(s) made by hand are put back. "
                + "This run stops; start it again.",
            result.Lines[^2]
        );
        Assert.Equal(RunnersSettings, await StoredSettingsAsync(superuser));

        var again = await RunGuard();

        Assert.True(again.Passed);
        Assert.Equal([RolesUnchanged, PoliciesNotYetRun], again.Lines);
    }

    /// <summary>
    /// The runner's timeouts hold its sessions (#650): a statement that sleeps past 30 seconds is
    /// cancelled, and a transaction left idle past 10 ends with its session, letting go of what it
    /// held. The login has one connection, so the two are tried one after the other.
    /// </summary>
    [Fact]
    public async Task AStatementOfTheRunnersPastItsLimitIsCancelledAndAnIdleTransactionEnded()
    {
        await cluster.ResetAsync(Cancel);
        Assert.True((await RunGuard()).Passed);

        await using (var idle = cluster.As(Logins.Jobs, TimeSpan.FromMinutes(2)))
        {
            await using var connection = await idle.OpenConnectionAsync(Cancel);
            await connection.RunAsync("begin; select 1", Cancel);
            await Task.Delay(TimeSpan.FromSeconds(12), Cancel);
            var ended = await Assert.ThrowsAnyAsync<NpgsqlException>(() => connection.RunAsync("select 1", Cancel));
            // 25P03: idle_in_transaction_session_timeout, which Npgsql has no name for.
            Assert.Equal("25P03", (ended as PostgresException ?? ended.InnerException as PostgresException)?.SqlState);
        }

        await using var jobs = cluster.As(Logins.Jobs, TimeSpan.FromMinutes(2));
        var started = DateTime.UtcNow;
        var cancelled = await Assert.ThrowsAsync<PostgresException>(() => jobs.RunAsync("select pg_sleep(40)", Cancel));
        Assert.Equal(PostgresErrorCodes.QueryCanceled, cancelled.SqlState);
        Assert.Contains("statement timeout", cancelled.MessageText, StringComparison.Ordinal);
        Assert.InRange(DateTime.UtcNow - started, TimeSpan.FromSeconds(29), TimeSpan.FromSeconds(39));
    }

    [Fact]
    public async Task EveryRoleOfOursIsMadeWithItsSchemasAndHeldOnlyByItsLogin()
    {
        await cluster.ResetAsync(Cancel);

        await RunGuard();

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "guard_owner:f,f,f,f,f,f,f,-1;master_role:f,f,f,f,f,f,f,-1;migrator:f,f,f,f,f,f,f,-1;signin_role:f,f,f,f,f,f,f,-1;support_role:f,f,f,f,f,f,f,-1;"
                + "system_role:f,f,f,f,f,f,f,-1;team_role:f,f,f,f,f,f,f,-1",
            await look.ScalarAsync<string>(
                """
                select string_agg(rolname || ':' || concat_ws(',', rolcanlogin, rolinherit, rolcreaterole, rolcreatedb,
                    rolsuper, rolreplication, rolbypassrls, rolconnlimit), ';' order by rolname)
                from pg_roles where rolname = any (@roles)
                """,
                Cancel,
                ("roles", Roles.All)
            )
        );
        Assert.Equal(
            "account:migrator,guard:guard_owner,operator:migrator,setup:cloud_admin,team:migrator",
            await look.ScalarAsync<string>(
                """
                select string_agg(nspname || ':' || nspowner::regrole::text, ',' order by nspname)
                from pg_namespace where nspname !~ '^pg_' and nspname not in ('information_schema', 'public')
                """,
                Cancel
            )
        );
        // Each login takes its role and inherits nothing from it; the setup's role holds each
        // (it made them) and can become only the two that own something.
        Assert.Equal(
            string.Join(
                ';',
                $"guard_owner<{TestCluster.Admin} set",
                $"guard_owner<{Logins.Migrator} set",
                $"master_role<{TestCluster.Admin}",
                $"master_role<{Logins.Master} set",
                $"migrator<{TestCluster.Admin} set",
                $"migrator<{Logins.Migrator} set",
                $"signin_role<{TestCluster.Admin}",
                $"signin_role<{Logins.SignIn} set",
                // Held by no login until the support reader's is made by hand.
                $"support_role<{TestCluster.Admin}",
                $"system_role<{TestCluster.Admin}",
                $"system_role<{Logins.Jobs} set",
                $"team_role<{TestCluster.Admin}",
                $"team_role<{Logins.Server} set"
            ),
            await look.ScalarAsync<string>(
                """
                select string_agg(held, ';' order by held)
                from (
                    select r.rolname || '<' || m.rolname
                        || case when bool_or(am.set_option) then ' set' else '' end
                        || case when bool_or(am.inherit_option) then ' inherit' else '' end as held
                    from pg_auth_members am
                    join pg_roles r on r.oid = am.roleid
                    join pg_roles m on m.oid = am.member
                    where r.rolname = any (@roles)
                    group by r.rolname, m.rolname
                ) held
                """,
                Cancel,
                ("roles", Roles.All)
            )
        );
        // What a login may do is its role's, taken inside a transaction: by default it inherits
        // from nothing it is given. The setup login is as the instance made it.
        Assert.Equal(
            $"{Logins.Jobs}=false,{Logins.Master}=false,{Logins.Migrator}=false,{Logins.Server}=false,{Logins.Setup}=true,{Logins.SignIn}=false",
            await look.ScalarAsync<string>(
                """
                select string_agg(rolname || '=' || rolinherit, ',' order by rolname)
                from pg_roles where rolname like '%@example.iam'
                """,
                Cancel
            )
        );
        // Nothing of ours is in the schema "public", and no role is given it by default.
        Assert.False(await look.ScalarAsync<bool>($"select has_schema_privilege('{Logins.Server}', 'public', 'usage')", Cancel));
    }

    [Fact]
    public async Task AGrantTakenAwayByHandIsPutBackAndFailsTheRunAndTheNextRunPasses()
    {
        await cluster.ResetAsync(Cancel);
        await RunGuard();
        await Migrate();
        var clean = await RunGuard();
        Assert.True(clean.Passed);
        Assert.Equal([RolesUnchanged, PoliciesUnchanged], clean.Lines);

        // By hand, as the tables' owner: the web server's role loses the team schema.
        await using var superuser = cluster.AsSuperuser();
        await superuser.RunAsync($"set role {Roles.Migrator}; revoke usage on schema team from {Roles.Team};", Cancel);

        var result = await RunGuard();

        Assert.False(result.Passed);
        Assert.Equal(
            [
                "each role that works in a schema of migrator's may use it: grant usage on schema team to team_role",
                RolesUnchanged,
                "The grants and policies were not as the last run left them, and the policy script has not changed: "
                    + "1 change(s) made by hand are put back. This run stops; start it again.",
            ],
            result.Lines
        );
        Assert.True(await superuser.ScalarAsync<bool>($"select has_schema_privilege('{Roles.Team}', 'team', 'usage')", Cancel));

        var again = await RunGuard();

        Assert.True(again.Passed);
        Assert.Equal([RolesUnchanged, PoliciesUnchanged], again.Lines);
    }

    [Fact]
    public async Task AChangedPolicyScriptIsARelease_ItsDifferencesAreLeftToTheMigration()
    {
        await cluster.ResetAsync(Cancel);
        await RunGuard();
        await Migrate();
        // The database last ran another policy script: what differs now is the release's.
        await using var superuser = cluster.AsSuperuser();
        await superuser.RunAsync(
            $"""
            update {Migrator.PolicyTable} set hash = 'an earlier script';
            set role {Roles.Migrator};
            revoke usage on schema team from {Roles.Team};
            """,
            Cancel
        );

        var result = await RunGuard();

        Assert.True(result.Passed);
        Assert.Equal(
            [RolesUnchanged, "The policy script has changed since the last run: the migrate step applies it."],
            result.Lines
        );
        Assert.False(await superuser.ScalarAsync<bool>($"select has_schema_privilege('{Roles.Team}', 'team', 'usage')", Cancel));

        await Migrate();

        Assert.True(await superuser.ScalarAsync<bool>($"select has_schema_privilege('{Roles.Team}', 'team', 'usage')", Cancel));
        Assert.Equal([RolesUnchanged, PoliciesUnchanged], (await RunGuard()).Lines);
    }

    [Fact]
    public async Task ALoginThatIsNotADatabaseUserStopsTheRunBeforeAnythingIsMade()
    {
        await cluster.ResetAsync(Cancel);
        await using var setup = cluster.As(Logins.Setup);

        var failure = await Assert.ThrowsAsync<GuardException>(() =>
            Guard.RunAsync(setup, Logins with { SignIn = "nobody@example.iam" }, TestCluster.Admin, _ => { }, Cancel)
        );

        Assert.Contains("nobody@example.iam", failure.Message);
        await using var look = cluster.AsSuperuser();
        Assert.False(
            await look.ScalarAsync<bool>($"select exists (select from pg_roles where rolname = '{Roles.Migrator}')", Cancel)
        );
    }

    /// <summary>
    /// What the setup's role cannot put back fails the run with the database's own refusal, and
    /// the rest of the run's changes are not kept: nothing is half put back.
    /// </summary>
    [Fact]
    public async Task AChangeItCannotPutBackFailsTheRunAndKeepsNothing()
    {
        await cluster.ResetAsync(Cancel);
        await RunGuard();
        await using var superuser = cluster.AsSuperuser();
        await superuser.RunAsync(
            $"""
            alter role "{Logins.Server}" connection limit 50;
            alter role "{Logins.Server}" bypassrls;
            """,
            Cancel
        );

        var failure = await Assert.ThrowsAsync<GuardException>(RunGuard);

        // The run's log names the rule, the statement and the database's own reason.
        Assert.Contains("no login but the setup's can make a role or a database, or pass row-level security", failure.Message);
        Assert.Contains($"alter role \"{Logins.Server}\" nobypassrls", failure.Message);
        Assert.Contains("Only roles with the BYPASSRLS attribute may change the BYPASSRLS attribute.", failure.Message);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        Assert.Equal(
            50,
            await superuser.ScalarAsync<int>(
                $"select rolconnlimit from pg_roles where rolname = '{Logins.Server}'",
                Cancel
            )
        );
    }

    /// <summary>
    /// The setup login's own limit is in the script. On Cloud SQL the guard sets it; PostgreSQL
    /// itself refuses, which is where this test database differs from the real one
    /// (<see cref="TestCluster.ResetAsync"/>). What is held here is that the rule asks for it.
    /// </summary>
    [Fact]
    public async Task TheSetupLoginsLimitIsInTheScript()
    {
        await cluster.ResetAsync(Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync($"alter role \"{Logins.Setup}\" connection limit -1", Cancel);
        }

        var failure = await Assert.ThrowsAsync<GuardException>(RunGuard);

        Assert.Contains("each login has its connection limit", failure.Message);
        Assert.Contains($"alter role \"{Logins.Setup}\" connection limit 1", failure.Message);
    }

    /// <summary>
    /// Before it changes anything a run says what it found: on a real instance that is what a
    /// refusal is read against, and what the first run measures of Cloud SQL (#434, slice 2).
    /// </summary>
    [Fact]
    public async Task ARunSaysWhatItFoundBeforeItChangesAnything()
    {
        await cluster.ResetAsync(Cancel);
        var superuser = await cluster.SuperuserAsync(Cancel);

        var (_, _, found) = await RunGuard();

        Assert.Contains($"found: signed in as: {Logins.Setup} (session {Logins.Setup}), can make roles: false", found);
        Assert.Contains(
            found,
            line => line.StartsWith("found: roles: ") && line.Contains($"{TestCluster.Admin} inherit createrole createdb limit -1")
        );
        Assert.Contains(
            found,
            line => line.StartsWith("found: memberships: ")
                && line.Contains($"{Logins.Setup} in {TestCluster.Admin} by {superuser} (admin false, inherit false, set true)")
        );
        Assert.Contains("found: stored settings: none", found);
        Assert.Contains("found: tables: none", found);
        Assert.Contains($"found: the database: {TestCluster.Database}, owner {TestCluster.Admin}, access the defaults", found);
        Assert.Contains(found, line => line.StartsWith("found: the instance: PostgreSQL 18") && line.Contains(" at most, 3 kept for superusers"));
        Assert.Contains(found, line => line.StartsWith("found: connections now: ") && line.Contains($"{Logins.Setup}: 1"));
    }

    /// <summary>A later run names the tables there are, with whose each is.</summary>
    [Fact]
    public async Task ALaterRunNamesTheTables()
    {
        await cluster.ResetAsync(Cancel);
        await RunGuard();
        await using (var migrator = cluster.As(Logins.Migrator, TimeSpan.Zero))
        {
            await Migrator.RunAsync(migrator, [], Logins, TestCluster.Admin, _ => { }, Cancel);
        }

        var (_, _, found) = await RunGuard();

        Assert.Contains(
            $"found: tables: operator.policy_script of migrator; operator.schema_version of migrator; setup.script of {TestCluster.Admin}",
            found
        );
    }

    [Fact]
    public void TheHashTellsOneScriptFromAnother()
    {
        var script = Roles.Script(Logins, TestCluster.Admin);

        Assert.Equal(Roles.Hash(script), Roles.Hash(Roles.Script(Logins, TestCluster.Admin)));
        Assert.NotEqual(Roles.Hash(script), Roles.Hash(Roles.Script(Logins with { Server = "other@example.iam" }, TestCluster.Admin)));
        Assert.NotEqual(Roles.Hash(script), Roles.Hash([.. script.Skip(1)]));
    }
}
