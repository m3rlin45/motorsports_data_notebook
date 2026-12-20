using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The bounds of the job runner's deletes (#702) against a use of the row, with real concurrency:
/// a use of a live ceremony or code that holds it makes a runner's delete of it wait, and the
/// trigger then judges the row as the use left it, used a moment ago, and refuses it; a runner's
/// delete refused first holds nothing, and the use goes on at once though the runner's
/// transaction is still open. Either way the use has the row, and the row stays. A pass is never
/// used by a write, so no use holds one.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SweepBoundLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end.</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>A transaction under the login, as the role, held open until it is committed or let go.</summary>
    private sealed class Open(NpgsqlDataSource source, NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        private bool ended;

        public static async Task<Open> BeginAsync(TestCluster cluster, string login, string role)
        {
            var source = cluster.As(login, errorDetail: true);
            var connection = await source.OpenConnectionAsync(Cancel);
            var transaction = await connection.BeginTransactionAsync(Cancel);
            await connection.RunAsync($"set local role {role}", Cancel);
            return new Open(source, connection, transaction);
        }

        /// <summary>The rows the statement touched, or the refusal.</summary>
        public async Task<string> RunAsync(string sql, params (string, object)[] parameters)
        {
            try
            {
                return $"{await connection.RunAsync(sql, Cancel, parameters)} row(s)";
            }
            catch (PostgresException refused)
            {
                return $"{refused.SqlState} {refused.MessageText}";
            }
        }

        public async Task CommitAsync()
        {
            await transaction.CommitAsync(Cancel);
            ended = true;
        }

        public async ValueTask DisposeAsync()
        {
            if (!ended)
            {
                await transaction.RollbackAsync(Cancel);
            }

            await transaction.DisposeAsync();
            await connection.DisposeAsync();
            await source.DisposeAsync();
        }
    }

    /// <summary>A live ceremony of a sign-in and a live code of alpha's owner; the use of the one named, by the sign-in service's own statement, with its argument; and the row's table and id.</summary>
    private async Task<(string Use, (string, object) Argument, string Table, Guid Id)> SceneAsync(string kind)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var codeHash = World.MadeUp();
        await using var hand = cluster.AsSuperuser();
        var (ceremony, code) = await SweepBoundTests.PlantAsync(hand, alpha, "now() + interval '5 minutes'", "null", codeHash);
        return kind == "ceremony"
            ? (SignInSql.SpendAssertion.Text, ("Ceremony", ceremony), "webauthn_ceremony", ceremony)
            : (SignInSql.SpendCode.Text, ("CodeHash", codeHash), "auth_code", code);
    }

    private async Task<bool> UsedAsync(string table, Guid id)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<bool>($"select used_at is not null from account.{table} where id = @id", Cancel, ("id", id));
    }

    /// <summary>
    /// The use holds the live row, and the runner's delete of it, sent meanwhile, waits; the use
    /// commits, and the trigger, judging the row as the use left it, refuses the delete.
    /// </summary>
    [Theory]
    [InlineData("ceremony")]
    [InlineData("code")]
    public async Task AUseAheadOfTheRunnersDeleteKeepsTheRow(string kind)
    {
        var (use, argument, table, id) = await SceneAsync(kind);

        Task<string> deleting;
        await using (var using_ = await Open.BeginAsync(cluster, Logins.SignIn, Roles.SignIn))
        {
            Assert.Equal("1 row(s)", await using_.RunAsync(use, argument));
            deleting = SweepBoundTests.AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, $"delete from account.{table} where id = @id", ("id", id));
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(deleting.IsCompleted);
            await using_.CommitAsync();
        }

        Assert.Equal(SweepBoundTests.Refused(table, id), await deleting.WaitAsync(Ends, Cancel));
        Assert.True(await UsedAsync(table, id));
    }

    /// <summary>
    /// The runner's delete comes first and is refused, its transaction left open; the use, sent
    /// then, does not wait for it and has the row, and the row stays once the runner's transaction
    /// ends.
    /// </summary>
    [Theory]
    [InlineData("ceremony")]
    [InlineData("code")]
    public async Task TheRunnersDeleteAheadOfAUseIsRefusedAndHoldsNothing(string kind)
    {
        var (use, argument, table, id) = await SceneAsync(kind);

        await using (var runner = await Open.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role))
        {
            Assert.Equal(SweepBoundTests.Refused(table, id), await runner.RunAsync($"delete from account.{table} where id = @id", ("id", id)));
            await using var using_ = await Open.BeginAsync(cluster, Logins.SignIn, Roles.SignIn);
            await using_.RunAsync("set local lock_timeout = '1s'");
            Assert.Equal("1 row(s)", await using_.RunAsync(use, argument));
            await using_.CommitAsync();
        }

        Assert.True(await UsedAsync(table, id));
    }
}
