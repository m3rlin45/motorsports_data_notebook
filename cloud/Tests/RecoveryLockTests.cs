using System.Security.Cryptography;
using InfernoCloud.Data;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// A recovery beside the steps of signing in (#434, slice 5): every transaction that holds an
/// account's row takes it before any other row of the account (<see cref="SignInDatabase"/>'s
/// remarks), so a recovery and a step that turns a pass or a code into the next thing run one
/// after the other, in either order, and end without a deadlock; and a sign-in by a passkey the
/// recovery deletes makes nothing that outlives it. Each test holds one of the two at a lock by a
/// transaction of its own, starts the other, waits until it too waits, and lets them go.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class RecoveryLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>Until at least <paramref name="count"/> transactions of the test database wait on a lock.</summary>
    private Task WaitingAsync(int count) => WaitingAsync(cluster, count);

    /// <inheritdoc cref="WaitingAsync(int)"/>
    internal static async Task WaitingAsync(TestCluster cluster, int count)
    {
        await using var look = cluster.AsSuperuser();
        var until = DateTime.UtcNow + Ends;
        while (
            await look.ScalarAsync<long>(
                "select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'",
                Cancel
            ) < count
        )
        {
            Assert.True(DateTime.UtcNow < until, $"fewer than {count} transactions came to wait on a lock");
            await Task.Delay(10, Cancel);
        }
    }

    /// <summary>A transaction of the test's own, held open until it is let go (rolled back).</summary>
    internal sealed class Held(NpgsqlDataSource source, NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public static async Task<Held> BeginAsync(TestCluster cluster, string sql, params (string, object)[] parameters)
        {
            var source = cluster.AsSuperuser();
            var connection = await source.OpenConnectionAsync(Cancel);
            var transaction = await connection.BeginTransactionAsync(Cancel);
            await connection.RunAsync(sql, Cancel, parameters);
            return new Held(source, connection, transaction);
        }

        public async ValueTask DisposeAsync()
        {
            await transaction.RollbackAsync(Cancel);
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
            await source.DisposeAsync();
        }
    }

    /// <summary>Where a stood-in library stops a transaction, and lets it go.</summary>
    private sealed class Gate
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task PassAsync()
        {
            Reached.SetResult();
            await Go.Task;
        }
    }

    /// <summary>A team, its owner signed in part of the way, and a recovery of the owner opened.</summary>
    private async Task<(TeamOf Team, (byte[] Pass, byte[] TeamPass, byte[] Code, byte[] Challenge) Made, byte[] Link, Guid Ceremony)> SetUpAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var made = await RecoveryTests.PartWayAsync(cluster, team, 2);
        var (asking, link) = await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        var opened = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel));
        return (team, made, link, opened.Ceremony);
    }

    /// <summary>The step, to <paramref name="makes"/> (the hash of the pass, code or token it makes): what came of it.</summary>
    private async Task<string> StepAsync(string step, TeamOf team, (byte[] Pass, byte[] TeamPass, byte[] Code, byte[] Challenge) made, byte[] makes)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        object done = step switch
        {
            "pick" => await signIn.PickTeamAsync(made.Pass, team.Team, makes, Cancel),
            "code" => await signIn.MakeCodeAsync(made.TeamPass, new CodeToMake(makes, made.Challenge, DateTimeOffset.UtcNow.AddSeconds(60)), Cancel),
            "redeem" => await signIn.RedeemCodeAsync(made.Code, made.Challenge, new SessionToMake(makes, DateTimeOffset.UtcNow.AddDays(90)), Cancel),
            _ => throw new ArgumentOutOfRangeException(nameof(step)),
        };
        return done.GetType().Name;
    }

    /// <summary>What is left of what the step made: the team's pass, the code, or the sign-in.</summary>
    private Task<string> LeftOfAsync(string step, byte[] makes) =>
        Look<string>(
            step switch
            {
                "pick" => "select coalesce((select 'a pass' from account.page_pass where pass_hash = @hash), 'nothing')",
                "code" => "select coalesce((select case when used_at is null then 'an open code' else 'a used code' end from account.auth_code where code_hash = @hash), 'nothing')",
                "redeem" => "select coalesce((select case when revoked_at is null then 'a live sign-in' else 'a revoked sign-in' end from account.sign_in where credential_hash = @hash), 'nothing')",
                _ => throw new ArgumentOutOfRangeException(nameof(step)),
            },
            ("hash", makes)
        );

    /// <summary>
    /// The recovery first: it holds the account's row while its answer is verified, the step comes
    /// to wait for the row, and once the recovery commits the step finds its pass or code gone
    /// and is refused, having made nothing.
    /// </summary>
    [Theory]
    [InlineData("pick")]
    [InlineData("code")]
    [InlineData("redeem")]
    public async Task ARecoveryFirstRefusesTheStepThatWaitedForIt(string step)
    {
        var (team, made, link, ceremony) = await SetUpAsync();
        var gate = new Gate();
        var finishing = World.FinishRecoveryAsync(
            cluster,
            link,
            ceremony,
            RandomNumberGenerator.GetBytes(16),
            Cancel,
            async (state, _) =>
            {
                await gate.PassAsync();
                return World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16));
            }
        );
        await gate.Reached.Task.WaitAsync(Ends, Cancel);
        var makes = World.MadeUp();
        var stepping = StepAsync(step, team, made, makes);
        await WaitingAsync(1);

        gate.Go.SetResult();

        Assert.IsType<SignInStep<Recovered>.Done>(await finishing.WaitAsync(Ends, Cancel));
        Assert.Equal("Refused", await stepping.WaitAsync(Ends, Cancel));
        Assert.Equal("nothing", await LeftOfAsync(step, makes));
    }

    /// <summary>
    /// The step first, held after it took the account's row (by a transaction of the test's that
    /// holds the very row it is about to write); the recovery comes to wait for the account's
    /// row; once the step commits the recovery ends what it made.
    /// </summary>
    [Theory]
    [InlineData("pick")]
    [InlineData("code")]
    [InlineData("redeem")]
    public async Task AStepFirstIsWaitedForAndWhatItMadeIsEnded(string step)
    {
        var (team, made, link, ceremony) = await SetUpAsync();
        var makes = World.MadeUp();
        var held = await Held.BeginAsync(
            cluster,
            step switch
            {
                "pick" => "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + interval '5 minutes')",
                "code" => "insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at) "
                    + "values (@user, @team, 'web', @hash, @challenge, now() + interval '1 minute')",
                "redeem" => "select from account.auth_code where code_hash = @code for update",
                _ => throw new ArgumentOutOfRangeException(nameof(step)),
            },
            ("user", team.User),
            ("team", team.Team),
            ("hash", makes),
            ("challenge", made.Challenge),
            ("code", made.Code)
        );
        Task<string> stepping;
        Task<SignInStep<Recovered>> finishing;
        await using (held)
        {
            stepping = StepAsync(step, team, made, makes);
            await WaitingAsync(1);
            finishing = World.FinishRecoveryAsync(cluster, link, ceremony, RandomNumberGenerator.GetBytes(16), Cancel);
            await WaitingAsync(2);
        }

        Assert.Equal("Done", await stepping.WaitAsync(Ends, Cancel));
        Assert.IsType<SignInStep<Recovered>.Done>(await finishing.WaitAsync(Ends, Cancel));
        Assert.Equal(
            step switch
            {
                "pick" => "nothing",
                "code" => "a used code",
                _ => "a revoked sign-in",
            },
            await LeftOfAsync(step, makes)
        );
    }

    /// <summary>
    /// A sign-in whose passkey a recovery deletes between the library's lookup of it and the
    /// counter's move is refused there, and makes no pass.
    /// </summary>
    [Fact]
    public async Task ASignInWhosePasskeyIsDeletedAfterItsLookupIsRefusedAndMakesNoPass()
    {
        var (team, _, link, ceremony) = await SetUpAsync();
        var pass = World.MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        var opened = await signIn.OpenSignInAsync(DateTimeOffset.UtcNow.AddMinutes(5), _ => Task.FromResult(new SignInCeremony("{}", "{}")), Cancel);

        var finished = await signIn.FinishSignInAsync(
            opened.Ceremony,
            async (_, lookups) =>
            {
                Assert.NotNull(await lookups.PasskeyOfAsync(team.User, team.Credential));
                Assert.IsType<SignInStep<Recovered>.Done>(
                    await World.FinishRecoveryAsync(cluster, link, ceremony, RandomNumberGenerator.GetBytes(16), Cancel).WaitAsync(Ends, Cancel)
                );
                return new AssertedPasskey(team.User, team.Credential, 3);
            },
            new PassToMake(pass, DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );

        Assert.Equal(
            "the passkey's counter did not rise above the one stored, or the passkey is gone",
            Assert.IsType<SignInStep<SignedIn>.Refused>(finished).Why
        );
        Assert.Equal(0L, await Look<long>("select count(*) from account.page_pass where pass_hash = @hash", ("hash", pass)));
    }

    /// <summary>
    /// A sign-in that moved its passkey's counter first is waited for by the recovery (its row is
    /// the passkey's), and the pass it made is deleted: it can make no sign-in after.
    /// </summary>
    [Fact]
    public async Task ASignInThatMovedItsCounterFirstHasItsPassDeleted()
    {
        var (team, _, link, ceremony) = await SetUpAsync();
        var pass = World.MadeUp();
        Task<SignInStep<SignedIn>> signingIn;
        Task<SignInStep<Recovered>> finishing;
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        await using (
            await Held.BeginAsync(
                cluster,
                "insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @hash, now() + interval '5 minutes')",
                ("user", team.User),
                ("hash", pass)
            )
        )
        {
            signingIn = RecoveryTests.FinishSignInAsync(signIn, team.User, team.Credential, 3, pass);
            await WaitingAsync(1);
            finishing = World.FinishRecoveryAsync(cluster, link, ceremony, RandomNumberGenerator.GetBytes(16), Cancel);
            await WaitingAsync(2);
        }

        Assert.IsType<SignInStep<SignedIn>.Done>(await signingIn.WaitAsync(Ends, Cancel));
        var recovered = Assert.IsType<SignInStep<Recovered>.Done>(await finishing.WaitAsync(Ends, Cancel)).Made;
        Assert.Equal(1, recovered.PasskeysRemoved);
        Assert.Equal(0L, await Look<long>("select count(*) from account.page_pass where pass_hash = @hash", ("hash", pass)));
        Assert.IsType<SignInStep<PassOfTeam>.Refused>(await signIn.PickTeamAsync(pass, team.Team, World.MadeUp(), Cancel));
    }
}
