using InfernoCloud.Data;
using InfernoCloud.Schema;
using Holding = InfernoCloud.Tests.ClearAddressLockTests.Holding;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's deletion of sign-ins ended over 30 days ago (#615) against what runs beside
/// it, with real concurrency, in both orders. The steps that write a sign-in's row are its end (a
/// sign-out, a recovery, a removal), which finds only one not already revoked, and an account's
/// deletion, which takes the account's sign-ins by the key's cascade. Each meets the deletion on
/// the sign-in's row alone: whichever holds it first goes on, and the other waits for it, the
/// runner at most its 200 ms, after which it gives the kind up to the next run. No step makes a
/// sign-in that is due not due; one made so by hand while the runner waited is not deleted.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SignInAgeLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private static readonly Logins Logins = TestCluster.Logins;

    private const string Kind = "sign-ins ended over 30 days ago";

    /// <summary>What a run of the sweep said of sign-ins ended over 30 days ago.</summary>
    private async Task<string> SweepAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return (await new SystemDatabase(database).SweepAsync(Cancel)).Single(kind => kind.Kind == Kind).ToString();
    }

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>Whether the sign-in, and its last use, are still there.</summary>
    private Task<string> LeftAsync(Guid id) =>
        Look<string>(
            "select format('sign-in %s, use %s', exists (select from account.sign_in where id = @id), exists (select from account.sign_in_use where sign_in_id = @id))",
            ("id", id)
        );

    /// <summary>A sign-in of alpha's owner, never signed out, that ended 31 days ago: its id and its token's hash.</summary>
    private async Task<(TeamOf Alpha, Guid Old, byte[] Hash)> OneEndedAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var hand = await source.OpenConnectionAsync(Cancel);
        var old = await SignInAgeTests.PlantAsync(hand, alpha.User, alpha.Team, null, "-31 days", "32 days");
        return (alpha, old, await hand.ScalarAsync<byte[]>("select credential_hash from account.sign_in where id = @id", Cancel, ("id", old)));
    }

    /// <summary>
    /// A sign-out of a sign-in that ended 31 days ago (<see cref="SignInSql.EndSignIn"/>, which
    /// finds it, as it was never revoked) against the deletion. The sign-out first, its transaction
    /// held open: the run waits its 200 ms for the row, gives the kind up and says so, and the next
    /// run deletes it. The deletion first, its statement sent and held open: the sign-out, by the
    /// data layer's own method, waits for it, and once it commits finds nothing to end; the use
    /// goes by the next run.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASignOutAndTheDeletion(bool signOutFirst)
    {
        var (_, old, hash) = await OneEndedAsync();
        if (signOutFirst)
        {
            await using (var signingOut = await Holding.BeginAsync(cluster, Logins.SignIn, Roles.SignIn))
            {
                Assert.Equal(1, await signingOut.RunAsync(SignInSql.EndSignIn.Text, ("CredentialHash", hash)));
                Assert.StartsWith(
                    $"{Kind}: 0 deleted, then gave up on a row another transaction held (the database refused (55P03 ",
                    await SweepAsync().WaitAsync(Ends, Cancel),
                    StringComparison.Ordinal
                );
                await signingOut.CommitAsync();
            }

            Assert.Equal("sign-in t, use t", await LeftAsync(old));
            Assert.Equal($"{Kind}: 1 deleted, none left", await SweepAsync());
        }
        else
        {
            Task<Guid?> signingOut;
            await using (var deleting = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role))
            {
                Assert.Equal(old, await deleting.ScalarAsync<object>(SystemSql.SweepSignIn.Text));
                await using var database = cluster.Service(Logins.SignIn);
                signingOut = new SignInDatabase(database).EndSignInAsync(hash, Cancel);
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                Assert.False(signingOut.IsCompleted);
                await deleting.CommitAsync();
                Assert.Null(await signingOut.WaitAsync(Ends, Cancel));
            }

            Assert.Equal("sign-in f, use t", await LeftAsync(old));
            Assert.Equal($"{Kind}: 0 deleted, none left", await SweepAsync());
        }

        Assert.Equal("sign-in f, use f", await LeftAsync(old));
    }

    /// <summary>
    /// Dee's account deleted, by the data layer's own method, against the deletion of Dee's sign-in
    /// revoked 31 days ago. The account's deletion first: it takes the sign-in by the key's cascade
    /// and is then stopped before it commits by Dee's open recovery, which the test holds; the run
    /// waits its 200 ms for the sign-in, gives the kind up, and the deletion, let go, ends as it
    /// would alone. The runner's deletion first, its statement sent and held open: the account's
    /// deletion waits for the sign-in in its cascade, and ends as it would alone once the runner
    /// commits. Either way the account, the sign-in and its use are gone.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAccountsDeletionAndTheDeletion(bool accountFirst)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (_, dee) = await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        var (pass, recovery) = (World.MadeUp(), Guid.CreateVersion7());
        Guid old;
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            await hand.RunAsync(
                """
                update account.user_account set email_verified_at = now() where id = @dee;
                insert into account.page_pass (user_id, pass_hash, expires_at) values (@dee, @pass, now() + interval '5 minutes');
                insert into account.recovery (id, user_id, token_hash, expires_at) values (@recovery, @dee, @token, now() + interval '30 minutes');
                """,
                Cancel,
                ("dee", dee),
                ("pass", pass),
                ("recovery", recovery),
                ("token", World.MadeUp())
            );
            old = await SignInAgeTests.PlantAsync(hand, dee, alpha.Team, "31 days", "59 days", "32 days");
        }

        var address = await Look<string>("select email from account.user_account where id = @id", ("id", dee));
        await using var signIn = cluster.Service(Logins.SignIn);
        Task<SignInStep<AccountDeletion>> deletingAccount;
        if (accountFirst)
        {
            await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.recovery where id = @id for update", ("id", recovery)))
            {
                deletingAccount = new SignInDatabase(signIn).DeleteAccountAsync(pass, address, Cancel);
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                Assert.StartsWith(
                    $"{Kind}: 0 deleted, then gave up on a row another transaction held (the database refused (55P03 ",
                    await SweepAsync().WaitAsync(Ends, Cancel),
                    StringComparison.Ordinal
                );
                Assert.False(deletingAccount.IsCompleted);
            }
        }
        else
        {
            await using var deleting = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role);
            Assert.Equal(old, await deleting.ScalarAsync<object>(SystemSql.SweepSignIn.Text));
            deletingAccount = new SignInDatabase(signIn).DeleteAccountAsync(pass, address, Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            Assert.False(deletingAccount.IsCompleted);
            await deleting.CommitAsync();
        }

        Assert.IsType<SignInStep<AccountDeletion>.Done>(await deletingAccount.WaitAsync(Ends, Cancel));
        Assert.Equal("sign-in f, use f", await LeftAsync(old));
        Assert.Equal(0L, await Look<long>("select count(*) from account.user_account where id = @id", ("id", dee)));
        Assert.Equal($"{Kind}: 0 deleted, none left", await SweepAsync());
    }

    /// <summary>
    /// A sign-in revoked 31 days ago, which a transaction of the test's makes live again by hand
    /// (no step does) and holds; the run picks it and comes to wait for it. Once the test commits,
    /// the run deletes nothing, as its delete tests the row again as it was left; it picks again,
    /// finds nothing due, and says so.
    /// </summary>
    [Fact]
    public async Task ASignInMadeLiveWhileTheRunWaitedIsNotDeleted()
    {
        var (_, old, _) = await OneEndedAsync();
        Task<string> sweeping;
        await using (var held = await Holding.BeginAsSuperuserAsync(cluster))
        {
            await held.RunAsync("update account.sign_in set expires_at = now() + interval '1 day' where id = @id", ("id", old));
            sweeping = SweepAsync();
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            await held.CommitAsync();
        }

        Assert.Equal($"{Kind}: 0 deleted, none left", await sweeping.WaitAsync(Ends, Cancel));
        Assert.Equal("sign-in t, use t", await LeftAsync(old));
    }
}
