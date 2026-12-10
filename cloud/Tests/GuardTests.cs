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
        Assert.StartsWith("The roles script is new to this database", result.Lines[^1]);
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
            $"{Logins.Migrator}=1,{Logins.Server}=8,{Logins.Setup}=1,{Logins.SignIn}=8",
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

    [Fact]
    public async Task ASecondRunChangesNothing()
    {
        await cluster.ResetAsync(Cancel);
        await RunGuard();
        await using var look = cluster.AsSuperuser();
        var recorded = await look.ScalarAsync<DateTime>("select applied_at from setup.script", Cancel);

        var result = await RunGuard();

        Assert.True(result.Passed);
        Assert.Equal(["The roles are as the script says. Nothing changed."], result.Lines);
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
            await using var stranger = cluster.As("stranger");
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
        Assert.StartsWith("The roles were not as the last run left them", result.Lines[^1]);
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
        Assert.Equal(["The roles are as the script says. Nothing changed."], again.Lines);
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
        Assert.StartsWith("The roles script has changed since the last run: 1 change(s) made.", result.Lines[^1]);
        Assert.NotEqual("an earlier script", await superuser.ScalarAsync<string>("select hash from setup.script", Cancel));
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

        var (_, _, found) = await RunGuard();

        Assert.Contains($"found: signed in as: {Logins.Setup} (session {Logins.Setup}), can make roles: false", found);
        Assert.Contains(
            found,
            line => line.StartsWith("found: roles: ") && line.Contains($"{TestCluster.Admin} inherit createrole createdb limit -1")
        );
        Assert.Contains(
            found,
            line => line.StartsWith("found: memberships: ")
                && line.Contains($"{Logins.Setup} in {TestCluster.Admin} by postgres (admin false, inherit false, set true)")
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
            await Migrator.RunAsync(migrator, [], _ => { }, Cancel);
        }

        var (_, _, found) = await RunGuard();

        Assert.Contains(
            $"found: tables: operator.schema_version of migrator; setup.script of {TestCluster.Admin}",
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
