using InfernoCloud.Data;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The test server's own pools: what <see cref="TestCluster.As"/> and <see cref="TestCluster.Service"/>
/// hand out is signed in already, even while the login's last session is still ending on the
/// server (#544).
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class TestClusterTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The setup login, which has one connection.</summary>
    private static readonly string Setup = TestCluster.Logins.Setup;

    [Fact]
    public async Task ADeployedCloneKeepsGrantsAndRolesButStartsWithoutTheLastTestsChanges()
    {
        await cluster.ResetAsync(Cancel);
        await World.DeployAsync(cluster, Cancel, reader: true);
        var original = await DeployedStateAsync();
        await World.MakeTeamAsync(cluster, "alpha", Cancel);

        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                $"""
                grant connect on database {TestCluster.Database} to public;
                alter database {TestCluster.Database} set default_transaction_read_only = on;
                """,
                Cancel
            );
        }

        await World.DeployAsync(cluster, Cancel, reader: true);
        var restored = await DeployedStateAsync();
        Assert.NotEqual(original.Database, restored.Database);
        Assert.Equal(original.Reader, restored.Reader);
        Assert.Equal(original.Acl, restored.Acl);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from team.team", Cancel));
        Assert.Equal("off", await look.ScalarAsync<string>("show default_transaction_read_only", Cancel));
    }

    [Fact]
    public async Task AnInstanceChangeOrDifferentReaderChoiceMakesADeployFresh()
    {
        await cluster.ResetAsync(Cancel);
        await World.DeployAsync(cluster, Cancel, reader: true);
        var original = await DeployedStateAsync();
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync($"alter role \"{TestCluster.Reader}\" connection limit 30", Cancel);
        }

        await World.DeployAsync(cluster, Cancel, reader: true);
        var rebuilt = await DeployedStateAsync();
        Assert.NotEqual(original.Reader, rebuilt.Reader);
        Assert.Equal(original.Acl, rebuilt.Acl);

        await World.DeployAsync(cluster, Cancel);
        await using var look = cluster.AsSuperuser();
        Assert.False(
            await look.ScalarAsync<bool>(
                "select exists (select from pg_roles where rolname = @reader)",
                Cancel,
                ("reader", TestCluster.Reader)
            )
        );
    }

    private async Task<(uint Database, uint Reader, string Acl)> DeployedStateAsync()
    {
        await using var look = cluster.AsSuperuser();
        return (
            await look.ScalarAsync<uint>("select oid from pg_database where datname = current_database()", Cancel),
            await look.ScalarAsync<uint>("select oid from pg_roles where rolname = @reader", Cancel, ("reader", TestCluster.Reader)),
            await look.ScalarAsync<string>("select datacl::text from pg_database where datname = current_database()", Cancel)
        );
    }

    /// <summary>
    /// A session of the setup login, closed while the superuser holds a lock on its temporary
    /// table: on the server it cannot end, since it waits to drop the table, and it still counts
    /// against the login's one connection until the lock is let go.
    /// </summary>
    private sealed class HeldInItsEnd(NpgsqlDataSource look, NpgsqlConnection holder, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public static async Task<HeldInItsEnd> CloseAsync(TestCluster cluster)
        {
            await cluster.ResetAsync(Cancel);
            var look = cluster.AsSuperuser();
            var holder = await look.OpenConnectionAsync(Cancel);
            var transaction = await holder.BeginTransactionAsync(Cancel);
            var held = new HeldInItsEnd(look, holder, transaction);
            try
            {
                // Opened and closed as a test does: the client is gone at once when the block ends,
                // and the server ends the session after.
                int pid;
                await using (var closed = cluster.As(Setup))
                await using (var session = await closed.OpenConnectionAsync(Cancel))
                {
                    await session.RunAsync("create temporary table left_behind (id integer)", Cancel);
                    pid = await session.ScalarAsync<int>("select pg_backend_pid()", Cancel);
                    var schema = await session.ScalarAsync<string>(
                        "select nspname::text from pg_namespace where oid = pg_my_temp_schema()",
                        Cancel
                    );
                    await holder.RunAsync($"lock table {schema}.left_behind in access share mode", Cancel);
                }

                // The closed session's process has come to wait on the lock, as it drops its table.
                var until = DateTime.UtcNow.AddSeconds(30);
                while (
                    await look.ScalarAsync<long>(
                        "select count(*) from pg_stat_activity where pid = @pid and wait_event_type = 'Lock'",
                        Cancel,
                        ("pid", pid)
                    ) == 0
                )
                {
                    Assert.True(DateTime.UtcNow < until, "the closed session never came to wait on the lock on its table");
                    await Task.Delay(10, Cancel);
                }

                return held;
            }
            catch
            {
                await held.DisposeAsync();
                throw;
            }
        }

        /// <summary>
        /// What <paramref name="handOut"/> hands out, asked for while the session is held: it must
        /// not come before the lock is let go, and must come once the session has ended.
        /// </summary>
        public async Task<T> HandedOutOnlyOnceLetGoAsync<T>(Func<T> handOut)
            where T : IAsyncDisposable
        {
            var asking = Task.Run(handOut, Cancel);
            bool early;
            try
            {
                await Task.Delay(300, Cancel);
                early = asking.IsCompleted;
            }
            finally
            {
                await transaction.CommitAsync(Cancel);
            }

            var handed = await asking.WaitAsync(TimeSpan.FromSeconds(30), Cancel);
            if (early)
            {
                await handed.DisposeAsync();
                Assert.Fail("It was handed out while the login's closed session still held its one connection.");
            }

            return handed;
        }

        public async ValueTask DisposeAsync()
        {
            await transaction.DisposeAsync();
            await holder.DisposeAsync();
            await look.DisposeAsync();
        }
    }

    /// <summary>
    /// While the login's closed session is held in its end, a sign-in is refused, and
    /// <see cref="TestCluster.As"/> waits until the session has ended. Neither half rests on timing.
    /// </summary>
    [Fact]
    public async Task AsIsLetInOnlyOnceTheLoginsClosedSessionHasEnded()
    {
        await using var held = await HeldInItsEnd.CloseAsync(cluster);

        await using (var second = cluster.As(Setup, signedIn: false))
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => second.ScalarAsync<int>("select 1", Cancel));
            Assert.Equal(PostgresErrorCodes.TooManyConnections, refused.SqlState);
        }

        await using var admitted = await held.HandedOutOnlyOnceLetGoAsync(() => cluster.As(Setup));
        Assert.Equal(1, await admitted.ScalarAsync<int>("select 1", Cancel));
    }

    /// <summary>
    /// As for <see cref="AsIsLetInOnlyOnceTheLoginsClosedSessionHasEnded"/>, through a service's
    /// way in: its sign-in is refused, and <see cref="TestCluster.Service"/> waits.
    /// </summary>
    [Fact]
    public async Task ServiceIsLetInOnlyOnceTheLoginsClosedSessionHasEnded()
    {
        await using var held = await HeldInItsEnd.CloseAsync(cluster);

        await using (var second = cluster.Service(Setup, ConnectionBudget.Step, signedIn: false))
        {
            var refused = Assert.IsType<PostgresException>(await second.SignInAsync(Cancel));
            Assert.Equal(PostgresErrorCodes.TooManyConnections, refused.SqlState);
        }

        await using var admitted = await held.HandedOutOnlyOnceLetGoAsync(() => cluster.Service(Setup, ConnectionBudget.Step));
        Assert.Null(await admitted.SignInAsync(Cancel));
    }

    /// <summary>
    /// A service's pool is handed out with every connection of it signed in, before the test has
    /// used it.
    /// </summary>
    [Fact]
    public async Task AServicesPoolIsHandedOutWithEveryConnectionSignedIn()
    {
        await cluster.ResetAsync(Cancel);
        await using var look = cluster.AsSuperuser();
        await using var server = cluster.Service(TestCluster.Logins.Server, pool: 2);

        Assert.Equal(
            2L,
            await look.ScalarAsync<long>(
                "select count(*) from pg_stat_activity where usename = @login",
                Cancel,
                ("login", TestCluster.Logins.Server)
            )
        );
        Assert.Null(await server.SignInAsync(Cancel));
    }

    /// <summary>
    /// The pool As returns holds the one session it signed in, and the caller's first statement
    /// runs on it: there is no second sign-in for the server to refuse.
    /// </summary>
    [Fact]
    public async Task TheCallersFirstStatementRunsOnTheSessionAsSignedIn()
    {
        await cluster.ResetAsync(Cancel);
        await using var look = cluster.AsSuperuser();
        await using var setup = cluster.As(Setup);

        var sessions = await look.ScalarAsync<int[]>(
            "select coalesce(array_agg(pid), '{}') from pg_stat_activity where usename = @login",
            Cancel,
            ("login", Setup)
        );

        Assert.Single(sessions);
        Assert.Equal(sessions[0], await setup.ScalarAsync<int>("select pg_backend_pid()", Cancel));
    }

    /// <summary>
    /// A login whose connection another session of the test still holds is the test's own
    /// mistake: As says so in its own words, and does not pass it off as the server's refusal.
    /// </summary>
    [Fact]
    public async Task ALoginWhoseConnectionStaysTakenFailsWithTheHarnessesOwnError()
    {
        await cluster.ResetAsync(Cancel);
        await using var held = cluster.As(Setup);

        var failure = Assert.Throws<InvalidOperationException>(() =>
            TestCluster.Admitted(cluster.As(Setup, signedIn: false), Setup, 1, TimeSpan.FromMilliseconds(500))
        );

        Assert.Contains(Setup, failure.Message, StringComparison.Ordinal);
        Assert.Contains("signedIn: false", failure.Message, StringComparison.Ordinal);
        Assert.Equal(PostgresErrorCodes.TooManyConnections, Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        Assert.Equal(1, await held.ScalarAsync<int>("select 1", Cancel));
    }

    /// <summary>
    /// A login the server refuses for another reason is not handed out: the refused sign-in still
    /// counts against the login until its process ends, so a test's own sign-in right behind it
    /// could be refused for the wrong reason. As says so in its own words; asked for with
    /// <c>signedIn: false</c>, the pool's first use meets the server's own refusal. The server's
    /// login has no limit after a reset, so the second half is not itself behind a refusal at a limit.
    /// </summary>
    [Fact]
    public async Task ALoginThatMayNotConnectIsTheHarnessesErrorUnlessTheTestMeansItsRefusal()
    {
        var login = TestCluster.Logins.Server;
        await cluster.ResetAsync(Cancel);
        await using (var superuser = cluster.AsSuperuser())
        {
            await superuser.RunAsync($"revoke connect on database {TestCluster.Database} from public", Cancel);
        }

        var failure = Assert.Throws<InvalidOperationException>(() => cluster.As(login));

        Assert.Contains(login, failure.Message, StringComparison.Ordinal);
        Assert.Contains(PostgresErrorCodes.InsufficientPrivilege, failure.Message, StringComparison.Ordinal);
        Assert.Contains("signedIn: false", failure.Message, StringComparison.Ordinal);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, Assert.IsType<PostgresException>(failure.InnerException).SqlState);

        await using var refused = cluster.As(login, signedIn: false);
        var answer = await Assert.ThrowsAsync<PostgresException>(() => refused.ScalarAsync<int>("select 1", Cancel));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, answer.SqlState);
    }
}
