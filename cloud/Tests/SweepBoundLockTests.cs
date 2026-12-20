using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The bounds of the job runner's deletes (#702, #709) against a use of the row, with real
/// concurrency: a use of a live ceremony, code, recovery, change of address or sign-in's last use
/// that holds it makes a runner's delete of it wait, and the trigger then judges the row as the
/// use left it and refuses it; a runner's delete refused first holds nothing, and the use goes on
/// at once though the runner's transaction is still open. Either way the use has the row, and the
/// row stays. A pass is never used by a write, so no use holds one.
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

        /// <summary>The same, on a connection of the superuser's: no role.</summary>
        public static async Task<Open> BeginAsSuperuserAsync(TestCluster cluster)
        {
            var source = cluster.AsSuperuser();
            var connection = await source.OpenConnectionAsync(Cancel);
            var transaction = await connection.BeginTransactionAsync(Cancel);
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

    /// <summary>
    /// A scene for the kind of row named: the row, live, of alpha's owner; its use by the service's
    /// own statement, with its arguments, sent under the login as the role (the superuser where
    /// none), and what that answers; the row's table, key and id; and how to tell the use was had.
    /// A ceremony and a code are spent, a recovery and a change of address used, and a sign-in's
    /// last use moved by the guard (guard.touch, which never waits: its use of a day-old last use).
    /// </summary>
    private sealed record Scene(string Use, (string, object)[] Arguments, string? Login, string? Role, string Answers, string Table, string Key, Guid Id, string Had);

    private async Task<Scene> SceneAsync(string kind)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var codeHash = World.MadeUp();
        await using var hand = cluster.AsSuperuser();
        var (ceremony, code) = await SweepBoundTests.PlantAsync(hand, alpha, "now() + interval '5 minutes'", "null", codeHash);
        var (recovery, change) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await hand.RunAsync(
            """
            insert into account.recovery (id, user_id, token_hash, expires_at) values (@recovery, @user, @hash, now() + interval '30 minutes');
            insert into account.address_change (id, user_id, new_email, token_hash, expires_at) values (@change, @user, 'new@alpha.example', @other, now() + interval '30 minutes');
            update account.sign_in_use set last_seen_at = now() - interval '2 days' where sign_in_id = @signIn;
            """,
            Cancel,
            ("recovery", recovery),
            ("change", change),
            ("user", alpha.User),
            ("hash", World.MadeUp()),
            ("other", World.MadeUp()),
            ("signIn", alpha.SignIn)
        );
        const string Used = "used_at is not null";
        return kind switch
        {
            "ceremony" => new(SignInSql.SpendAssertion.Text, [("Ceremony", ceremony)], Logins.SignIn, Roles.SignIn, "1 row(s)", "webauthn_ceremony", "id", ceremony, Used),
            "code" => new(SignInSql.SpendCode.Text, [("CodeHash", codeHash)], Logins.SignIn, Roles.SignIn, "1 row(s)", "auth_code", "id", code, Used),
            "recovery" => new(SignInSql.UseRecovery.Text, [("Id", recovery), ("User", alpha.User)], Logins.SignIn, Roles.SignIn, "1 row(s)", "recovery", "id", recovery, Used),
            "change of address" => new(SignInSql.UseAddressChange.Text, [("Id", change), ("User", alpha.User)], Logins.SignIn, Roles.SignIn, "1 row(s)", "address_change", "id", change, Used),
            "last use" => new("select guard.touch(@which)", [("which", alpha.SignIn)], null, null, "-1 row(s)", "sign_in_use", "sign_in_id", alpha.SignIn, "last_seen_at > now() - interval '1 hour'"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private Task<Open> BeginUseAsync(Scene scene) =>
        scene.Login is null ? Open.BeginAsSuperuserAsync(cluster) : Open.BeginAsync(cluster, scene.Login, scene.Role!);

    private async Task<bool> HadAsync(Scene scene)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<bool>($"select {scene.Had} from account.{scene.Table} where {scene.Key} = @id", Cancel, ("id", scene.Id));
    }

    private static string Delete(Scene scene) => $"delete from account.{scene.Table} where {scene.Key} = @id";

    /// <summary>
    /// The use holds the live row, and the runner's delete of it, sent meanwhile, waits; the use
    /// commits, and the trigger, judging the row as the use left it, refuses the delete.
    /// </summary>
    [Theory]
    [InlineData("ceremony")]
    [InlineData("code")]
    [InlineData("recovery")]
    [InlineData("change of address")]
    [InlineData("last use")]
    public async Task AUseAheadOfTheRunnersDeleteKeepsTheRow(string kind)
    {
        var scene = await SceneAsync(kind);

        Task<string> deleting;
        await using (var using_ = await BeginUseAsync(scene))
        {
            Assert.Equal(scene.Answers, await using_.RunAsync(scene.Use, scene.Arguments));
            deleting = SweepBoundTests.AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, Delete(scene), ("id", scene.Id));
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(deleting.IsCompleted);
            await using_.CommitAsync();
        }

        Assert.Equal(SweepBoundTests.Refused(scene.Table, scene.Id), await deleting.WaitAsync(Ends, Cancel));
        Assert.True(await HadAsync(scene));
    }

    /// <summary>
    /// The runner's delete comes first and is refused, its transaction left open; the use, sent
    /// then, does not wait for it (the guard's would pass a row held over) and has the row, and the
    /// row stays once the runner's transaction ends.
    /// </summary>
    [Theory]
    [InlineData("ceremony")]
    [InlineData("code")]
    [InlineData("recovery")]
    [InlineData("change of address")]
    [InlineData("last use")]
    public async Task TheRunnersDeleteAheadOfAUseIsRefusedAndHoldsNothing(string kind)
    {
        var scene = await SceneAsync(kind);

        await using (var runner = await Open.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role))
        {
            Assert.Equal(SweepBoundTests.Refused(scene.Table, scene.Id), await runner.RunAsync(Delete(scene), ("id", scene.Id)));
            await using var using_ = await BeginUseAsync(scene);
            await using_.RunAsync("set local lock_timeout = '1s'");
            Assert.Equal(scene.Answers, await using_.RunAsync(scene.Use, scene.Arguments));
            await using_.CommitAsync();
        }

        Assert.True(await HadAsync(scene));
    }
}
