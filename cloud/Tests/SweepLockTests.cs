using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's sweep (#434 B8) against what runs beside it, with real concurrency. A step of
/// the sign-in service's that holds the rows the sweep is due to delete (an account's deletion, a
/// recovery, a member's removal) makes the sweep give up those kinds, which the run says and leaves
/// to the next run; the step then ends as it would alone, and the next run finishes the work. A
/// deadlock built on purpose ends with the sweep giving up, never the other transaction. And a
/// row that went, or stopped being due, while the sweep waited for it is not deleted, and the
/// kind is not said to be empty until a statement finds nothing due.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SweepLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>What a run says of a kind that gave up on a row held: the start of its line.</summary>
    private static string GaveUp(string kind) =>
        $"{kind}: 0 deleted, then gave up on a row another transaction held (the database refused (55P03 ";

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private async Task HandAsync(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    /// <summary>A run of the sweep, as the job runs it, on a way to the database of the runner's own: what it said of each kind.</summary>
    private async Task<string[]> SweepAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return [.. (await new SystemDatabase(database).SweepAsync(Cancel)).Select(kind => kind.ToString())];
    }

    /// <summary>A pass of the account, expired two hours ago: past its age.</summary>
    private Task OldPassAsync(Guid id, Guid user, Guid? team) =>
        HandAsync(
            "insert into account.page_pass (id, user_id, team_id, pass_hash, expires_at) values (@id, @user, @team, @hash, now() - interval '2 hours')",
            ("id", id),
            ("user", user),
            ("team", (object?)team ?? DBNull.Value),
            ("hash", World.MadeUp())
        );

    /// <summary>A code of the account for the team, never redeemed, expired two hours ago: past its age.</summary>
    private Task OldCodeAsync(Guid id, Guid user, Guid team) =>
        HandAsync(
            "insert into account.auth_code (id, user_id, team_id, client, code_hash, pkce_challenge, expires_at) values (@id, @user, @team, 'web', @hash, @hash, now() - interval '2 hours')",
            ("id", id),
            ("user", user),
            ("team", team),
            ("hash", World.MadeUp())
        );

    /// <summary>
    /// A transaction of the test's own, on a connection of the superuser's, held open until it is
    /// committed or let go (rolled back).
    /// </summary>
    private sealed class Holding(NpgsqlDataSource source, NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        private bool ended;

        public static async Task<Holding> BeginAsync(TestCluster cluster, string sql, params (string, object)[] parameters)
        {
            var source = cluster.AsSuperuser();
            var connection = await source.OpenConnectionAsync(Cancel);
            var transaction = await connection.BeginTransactionAsync(Cancel);
            await connection.RunAsync(sql, Cancel, parameters);
            return new Holding(source, connection, transaction);
        }

        public Task<int> RunAsync(string sql, params (string, object)[] parameters) => connection.RunAsync(sql, Cancel, parameters);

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

    // --- A step that holds the rows ---------------------------------------------------------------

    /// <summary>
    /// Alpha's owner, with a recovery asked for and opened and a pass for alpha, and Dee, a driver of
    /// alpha, with a pass for an account's deletion made now. The step's account (the owner's for
    /// a recovery, Dee's for a removal by the owner or for Dee's own deletion) has a pass for alpha
    /// and a code for alpha, both past their age, and, for a deletion, a recovery still open.
    /// </summary>
    private sealed record StepScene(string Step, TeamOf Alpha, Guid Dee, Guid DeesMembership, byte[] OwnersPass, byte[] DeesPass, byte[] Link, Guid Ceremony, Guid OldPass, Guid OldCode, Guid OpenRecovery);

    private async Task<StepScene> StepSceneAsync(string step)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (membership, dee) = await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        var (asking, link) = await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        var opened = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel));
        var (ownersPass, deesPass, openRecovery) = (World.MadeUp(), World.MadeUp(), Guid.CreateVersion7());
        await HandAsync(
            """
            update account.user_account set email_verified_at = now() where id = @dee;
            insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@owner, @team, @ownersPass, now() + interval '5 minutes');
            insert into account.page_pass (user_id, pass_hash, expires_at) values (@dee, @deesPass, now() + interval '5 minutes');
            insert into account.recovery (id, user_id, token_hash, expires_at) values (@recovery, @dee, @token, now() + interval '30 minutes');
            """,
            ("dee", dee),
            ("owner", alpha.User),
            ("team", alpha.Team),
            ("ownersPass", ownersPass),
            ("deesPass", deesPass),
            ("recovery", openRecovery),
            ("token", World.MadeUp())
        );
        var account = step == "recovery" ? alpha.User : dee;
        var (oldPass, oldCode) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await OldPassAsync(oldPass, account, alpha.Team);
        await OldCodeAsync(oldCode, account, alpha.Team);
        return new StepScene(step, alpha, dee, membership, ownersPass, deesPass, link, opened.Ceremony, oldPass, oldCode, openRecovery);
    }

    /// <summary>The step, by the data layer's own method: the name of what came of it.</summary>
    private async Task<string> StepAsync(StepScene scene)
    {
        await using var database = cluster.Service(Logins.SignIn);
        var signIn = new SignInDatabase(database);
        object done = scene.Step switch
        {
            "recovery" => await World.FinishRecoveryAsync(cluster, scene.Link, scene.Ceremony, World.MadeUp()[..16], Cancel),
            "removal" => await signIn.RemoveMemberAsync(scene.OwnersPass, scene.DeesMembership, Cancel),
            "deletion" => await signIn.DeleteAccountAsync(
                scene.DeesPass,
                await Look<string>("select email from account.user_account where id = @id", ("id", scene.Dee)),
                Cancel
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(scene)),
        };
        return done.GetType().Name;
    }

    /// <summary>
    /// The step comes to hold its account's old pass and old code and is then stopped, by a row
    /// the test holds, before it commits: a recovery and a removal delete the passes and then wait
    /// to end the codes (the test holds the code); a deletion deletes both by the account's cascade
    /// and then waits for its open recovery (the test holds that). The sweep, sent meanwhile, gives
    /// up the passes and the codes, each after its longest wait, says so, and sweeps the other
    /// kinds. Let go, the step ends as it would alone, and the next run finds nothing left that
    /// the step left due.
    /// </summary>
    [Theory]
    [InlineData("recovery")]
    [InlineData("removal")]
    [InlineData("deletion")]
    public async Task AStepThatHoldsTheRowsMakesTheSweepGiveUpAndTheNextRunFinishes(string step)
    {
        var scene = await StepSceneAsync(step);

        Task<string> stepping;
        string[] swept;
        await using (
            await RecoveryLockTests.Held.BeginAsync(
                cluster,
                step == "deletion" ? "select from account.recovery where id = @id for update" : "select from account.auth_code where id = @id for update",
                ("id", step == "deletion" ? scene.OpenRecovery : scene.OldCode)
            )
        )
        {
            stepping = StepAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            swept = await SweepAsync().WaitAsync(Ends, Cancel);
            Assert.False(stepping.IsCompleted);
        }

        Assert.Equal("Done", await stepping.WaitAsync(Ends, Cancel));
        Assert.Equal("ceremonies: 0 deleted, none left", swept[0]);
        Assert.StartsWith(GaveUp("passes"), swept[1], StringComparison.Ordinal);
        Assert.StartsWith(GaveUp("codes"), swept[2], StringComparison.Ordinal);
        Assert.Equal(
            [
                "recoveries: 0 deleted, none left",
                "changes of address: 0 deleted, none left",
                "sign-ins ended over 30 days ago: 0 deleted, none left",
                "uses of a sign-in that is gone: 0 deleted, none left",
            ],
            swept[3..]
        );

        // The step deleted the pass; a recovery and a removal end the code, which is still past its
        // age, and a deletion deletes it with the account.
        Assert.Equal(
            [
                "ceremonies: 0 deleted, none left",
                "passes: 0 deleted, none left",
                step == "deletion" ? "codes: 0 deleted, none left" : "codes: 1 deleted, none left",
                "recoveries: 0 deleted, none left",
                "changes of address: 0 deleted, none left",
                "sign-ins ended over 30 days ago: 0 deleted, none left",
                "uses of a sign-in that is gone: 0 deleted, none left",
            ],
            await SweepAsync()
        );
        Assert.Equal(
            "passes 0, codes 0",
            await Look<string>(
                "select format('passes %s, codes %s', (select count(*) from account.page_pass where id = @pass), (select count(*) from account.auth_code where id = @code))",
                ("pass", scene.OldPass),
                ("code", scene.OldCode)
            )
        );
    }

    // --- A deadlock built on purpose ------------------------------------------------------------------

    /// <summary>
    /// A recovery past its age, whose ceremony is not. A transaction of the test's holds the
    /// ceremony; the sweep deletes the recovery, which holds it, and by the key's cascade comes to
    /// wait for the ceremony; the test's transaction then asks for the recovery: each waits on the
    /// other. The sweep gives up after its longest wait, well before the database looks for a
    /// deadlock, and the test's transaction is let through. The next run deletes the recovery, and
    /// the ceremony with it.
    /// </summary>
    [Fact]
    public async Task ADeadlockEndsWithTheSweepGivingUp()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (recovery, ceremony) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await HandAsync(
            """
            insert into account.recovery (id, user_id, token_hash, created_at, expires_at, used_at)
            values (@recovery, @user, @token, now() - interval '49 hours', now() - interval '48 hours', now() - interval '48 hours');
            insert into account.webauthn_ceremony (id, kind, state, recovery_id, expires_at)
            values (@ceremony, 'recovery', 'a made-up state', @recovery, now() + interval '5 minutes');
            """,
            ("recovery", recovery),
            ("user", alpha.User),
            ("token", World.MadeUp()),
            ("ceremony", ceremony)
        );

        Task<string[]> sweeping;
        await using (var held = await Holding.BeginAsync(cluster, "select from account.webauthn_ceremony where id = @id for update", ("id", ceremony)))
        {
            sweeping = SweepAsync();
            await RecoveryLockTests.WaitingAsync(cluster, 1);

            // The sweep holds the recovery by now: asked for without waiting, it is refused.
            await held.RunAsync("savepoint asked");
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                held.RunAsync("select from account.recovery where id = @id for update nowait", ("id", recovery))
            );
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, refused.SqlState);
            await held.RunAsync("rollback to savepoint asked");

            // Asked for again, waiting: a deadlock, which the sweep ends by giving up.
            await held.RunAsync("select from account.recovery where id = @id for update", ("id", recovery)).WaitAsync(Ends, Cancel);
        }

        var swept = await sweeping.WaitAsync(Ends, Cancel);
        Assert.StartsWith(GaveUp("recoveries"), swept[3], StringComparison.Ordinal);
        Assert.Equal("recoveries: 1 deleted, none left", (await SweepAsync())[3]);
        Assert.Equal(0L, await Look<long>("select count(*) from account.webauthn_ceremony where id = @id", ("id", ceremony)));
    }

    // --- A row that changes while the sweep waits ----------------------------------------------------

    /// <summary>
    /// A transaction makes an expired pass live again or deletes it. The sweep picks that pass
    /// first and waits for the transaction. When the transaction commits, the sweep skips the
    /// changed pass and picks the next expired pass.
    /// </summary>
    [Theory]
    [InlineData("update account.page_pass set expires_at = now() + interval '1 hour' where id = @id", 1L)]
    [InlineData("delete from account.page_pass where id = @id", 0L)]
    public async Task ARowChangedWhileTheSweepWaitedIsNotDeleted(string change, long left)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        // The sweep picks the lowest ID. Distinct UUID timestamps put the locked pass first.
        var pass = Guid.CreateVersion7(DateTimeOffset.UnixEpoch);
        var next = Guid.CreateVersion7(DateTimeOffset.UnixEpoch.AddSeconds(1));
        await OldPassAsync(pass, alpha.User, null);
        await OldPassAsync(next, alpha.User, null);

        Task<string[]> sweeping;
        await using (var held = await Holding.BeginAsync(cluster, change, ("id", pass)))
        {
            sweeping = SweepAsync();
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            await held.CommitAsync();
        }

        Assert.Equal("passes: 1 deleted, none left", (await sweeping.WaitAsync(Ends, Cancel))[1]);
        Assert.Equal(left, await Look<long>("select count(*) from account.page_pass where id = @id", ("id", pass)));
        Assert.Equal(0L, await Look<long>("select count(*) from account.page_pass where id = @id", ("id", next)));
    }
}
