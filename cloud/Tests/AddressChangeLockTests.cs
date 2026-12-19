using System.Security.Cryptography;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// A change of address beside a recovery, an ask, another account's change and a sign-in (#434,
/// slice 5): each holds the account's row before any other row of the account
/// (<see cref="SignInDatabase"/>'s remarks), so they run one after the other, in either order, and
/// end without a deadlock; and what one leaves is whole for the other. Each test holds one of two
/// at a point by a gate of its own (the step before a confirmation's commit, the stood-in passkey
/// library) or by a transaction of the test's, starts the other, waits until it waits on a lock,
/// and lets them go.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AddressChangeLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private const string NewAddress = "new@example.com";

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private Task WaitingAsync(int count) => RecoveryLockTests.WaitingAsync(cluster, count);

    /// <summary>Where a transaction stops (in the step before a confirmation's commit, or in the stood-in library), and lets it go.</summary>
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

    private Task<byte[]> PassAsync(TeamOf team) => World.AccountPassAsync(cluster, team.User, team.Credential, Cancel);

    private async Task<byte[]> MadeAsync(TeamOf team, string address = NewAddress)
    {
        var (asking, link) = await World.AskAddressChangeAsync(cluster, await PassAsync(team), address, Cancel);
        Assert.IsType<AddressAsking.Made>(asking);
        return link;
    }

    /// <summary>A confirmation that stops in the step before its commit, holding the account's row (its address updated), until the gate lets it go; then commits, or fails as a notice that cannot be sent.</summary>
    private async Task<(Task<SignInStep<AddressChanged>> Confirming, Gate Gate)> HeldConfirmationAsync(TeamOf team, byte[] link, bool noticeFails = false)
    {
        var gate = new Gate();
        var pass = await PassAsync(team);
        var confirming = World.ConfirmAddressAsync(
            cluster,
            pass,
            link,
            Cancel,
            async _ =>
            {
                await gate.PassAsync();
                if (noticeFails)
                {
                    throw new InvalidOperationException("no notice");
                }
            }
        );
        await gate.Reached.Task.WaitAsync(Ends, Cancel);
        return (confirming, gate);
    }

    private async Task<TeamOf> OneTeam(string name = "alpha")
    {
        await World.DeployAsync(cluster, Cancel);
        return await World.MakeTeamAsync(cluster, name, Cancel);
    }

    /// <summary>
    /// The confirmation first: it holds the account's row while its notice is sent, a recovery's
    /// finish (its link read before) comes to wait for the row, and once the confirmation commits
    /// the recovery finds its link ended and is refused, having saved no passkey: the address is
    /// the new one and the old mailbox's link changed nothing.
    /// </summary>
    [Fact]
    public async Task AConfirmationFirstEndsTheRecoveryThatWaitedForIt()
    {
        var team = await OneTeam();
        var (asking, recovery) = await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        var opened = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, recovery, Cancel));
        var link = await MadeAsync(team);
        var (confirming, gate) = await HeldConfirmationAsync(team, link);

        var finishing = World.FinishRecoveryAsync(cluster, recovery, opened.Ceremony, RandomNumberGenerator.GetBytes(16), Cancel);
        await WaitingAsync(1);
        gate.Go.SetResult();

        Assert.IsType<SignInStep<AddressChanged>.Done>(await confirming.WaitAsync(Ends, Cancel));
        Assert.Equal(
            "the recovery was used, ended or expired while the answer was verified",
            Assert.IsType<SignInStep<Recovered>.Refused>(await finishing.WaitAsync(Ends, Cancel)).Why
        );
        Assert.Equal(
            $"{NewAddress}, passkeys 1 ({Convert.ToHexStringLower(team.Credential)})",
            await Look<string>(
                "select format('%s, passkeys %s (%s)', (select email from account.user_account where id = @user), (select count(*) from account.credential), (select string_agg(encode(credential_id, 'hex'), ',') from account.credential where user_id = @user))",
                ("user", team.User)
            )
        );
    }

    /// <summary>
    /// The recovery first: it holds the account's row while its answer is verified, a
    /// confirmation (its pass read before) comes to wait for the row, and once the recovery
    /// commits the confirmation finds its pass deleted and is refused; the recovery ended the
    /// change, and the address is the one the recovery was mailed to.
    /// </summary>
    [Fact]
    public async Task ARecoveryFirstRefusesTheConfirmationThatWaitedForIt()
    {
        var team = await OneTeam();
        var link = await MadeAsync(team);
        var pass = await PassAsync(team);
        var (asking, recovery) = await World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        var opened = Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, recovery, Cancel));
        var gate = new Gate();
        var finishing = World.FinishRecoveryAsync(
            cluster,
            recovery,
            opened.Ceremony,
            RandomNumberGenerator.GetBytes(16),
            Cancel,
            async (state, _) =>
            {
                await gate.PassAsync();
                return World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16));
            }
        );
        await gate.Reached.Task.WaitAsync(Ends, Cancel);
        var ran = false;
        var confirming = World.ConfirmAddressAsync(
            cluster,
            pass,
            link,
            Cancel,
            _ =>
            {
                ran = true;
                return Task.CompletedTask;
            }
        );
        await WaitingAsync(1);
        gate.Go.SetResult();

        Assert.IsType<SignInStep<Recovered>.Done>(await finishing.WaitAsync(Ends, Cancel));
        Assert.Equal(
            "the pass is not an account's pass that is unexpired",
            Assert.IsType<SignInStep<AddressChanged>.Refused>(await confirming.WaitAsync(Ends, Cancel)).Why
        );
        Assert.False(ran);
        Assert.Equal(
            "owner@alpha.example, the change ended",
            await Look<string>(
                "select format('%s, the change %s', (select email from account.user_account where id = @user), (select case when ended_at is not null then 'ended' else 'not ended' end from account.address_change))",
                ("user", team.User)
            )
        );
    }

    /// <summary>
    /// An ask and a confirmation of the same account, in either order. The confirmation first: the
    /// ask waits for the row, then finds nothing pending to end and writes its own change. The ask
    /// first (held, by a transaction of the test's, as it comes to end the pending change): the
    /// confirmation waits for the row, then finds its link ended and is refused.
    /// </summary>
    [Theory]
    [InlineData("the confirmation first")]
    [InlineData("the ask first")]
    public async Task AnAskAndAConfirmationRunOneAfterTheOther(string first)
    {
        var team = await OneTeam();
        var link = await MadeAsync(team);
        var asker = await PassAsync(team);
        if (first == "the confirmation first")
        {
            var (confirming, gate) = await HeldConfirmationAsync(team, link);
            var asking = World.AskAddressChangeAsync(cluster, asker, "later@example.com", Cancel);
            await WaitingAsync(1);
            gate.Go.SetResult();

            Assert.IsType<SignInStep<AddressChanged>.Done>(await confirming.WaitAsync(Ends, Cancel));
            Assert.IsType<AddressAsking.Made>((await asking.WaitAsync(Ends, Cancel)).Asking);
            Assert.Equal(
                $"{NewAddress}: 1 used, 1 pending",
                await Look<string>(
                    "select format('%s: %s used, %s pending', (select email from account.user_account where id = @user), (select count(*) from account.address_change where used_at is not null), (select count(*) from account.address_change where used_at is null and ended_at is null))",
                    ("user", team.User)
                )
            );
            return;
        }

        var confirmer = await PassAsync(team);
        Task<(AddressAsking Asking, byte[] Link)> asked;
        Task<SignInStep<AddressChanged>> confirmed;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.address_change where token_hash = @link for update", ("link", link)))
        {
            asked = World.AskAddressChangeAsync(cluster, asker, "later@example.com", Cancel);
            await WaitingAsync(1);
            confirmed = World.ConfirmAddressAsync(cluster, confirmer, link, Cancel);
            await WaitingAsync(2);
        }

        Assert.IsType<AddressAsking.Made>((await asked.WaitAsync(Ends, Cancel)).Asking);
        Assert.Equal(
            "the link names no change of address that can be made: unknown, made, ended or expired",
            Assert.IsType<SignInStep<AddressChanged>.Refused>(await confirmed.WaitAsync(Ends, Cancel)).Why
        );
        Assert.Equal(World.OwnerAddress("alpha"), await Look<string>("select email from account.user_account where id = @user", ("user", team.User)));
    }

    /// <summary>
    /// Two accounts confirm changes to the same free address at once. The first holds it in its
    /// step before the commit; the second, which found it free, comes to wait on the key on an
    /// account's address. Where the first commits, the second is refused and its change ended in a
    /// transaction of its own, and its notice is never sent; where the first's notice fails, the
    /// second has the address. Either way each account and each change is whole: one address each,
    /// one change made, the other ended or made.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoAccountsConfirmingOneAddressHaveItOneAtATime(bool firstNoticeFails)
    {
        var alpha = await OneTeam();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var alphasLink = await MadeAsync(alpha);
        var bravosLink = await MadeAsync(bravo);
        var (first, gate) = await HeldConfirmationAsync(alpha, alphasLink, firstNoticeFails);
        var told = false;
        var second = World.ConfirmAddressAsync(
            cluster,
            await PassAsync(bravo),
            bravosLink,
            Cancel,
            _ =>
            {
                told = true;
                return Task.CompletedTask;
            }
        );
        await WaitingAsync(1);
        gate.Go.SetResult();

        Task<string> State() => Look<string>(
            """
            select format('alpha %s (%s), bravo %s (%s)',
                (select email from account.user_account where id = @alpha),
                (select case when used_at is not null then 'made' when ended_at is not null then 'ended' else 'pending' end from account.address_change where user_id = @alpha),
                (select email from account.user_account where id = @bravo),
                (select case when used_at is not null then 'made' when ended_at is not null then 'ended' else 'pending' end from account.address_change where user_id = @bravo))
            """,
            ("alpha", alpha.User),
            ("bravo", bravo.User)
        );
        if (firstNoticeFails)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => first.WaitAsync(Ends, Cancel));
            Assert.IsType<SignInStep<AddressChanged>.Done>(await second.WaitAsync(Ends, Cancel));
            Assert.True(told);
            Assert.Equal($"alpha owner@alpha.example (pending), bravo {NewAddress} (made)", await State());
            return;
        }

        Assert.IsType<SignInStep<AddressChanged>.Done>(await first.WaitAsync(Ends, Cancel));
        Assert.Equal(
            "another account took the address while the change was confirmed",
            Assert.IsType<SignInStep<AddressChanged>.Refused>(await second.WaitAsync(Ends, Cancel)).Why
        );
        Assert.False(told);
        Assert.Equal($"alpha {NewAddress} (made), bravo owner@bravo.example (ended)", await State());
        Assert.Equal(0L, await Look<long>("select count(*) from account.user_security_event where user_id = @bravo and kind = 'address changed'", ("bravo", bravo.User)));
    }

    /// <summary>
    /// The transaction that ends the change of a confirmation that lost its address to another
    /// account's does not follow the confirmation's caller. It is made to wait on the change's row,
    /// which the test takes as the first transaction lets it go. The caller gone while it waits,
    /// it is not cut: once the row is let go the change is ended and the confirmation refused as
    /// ever. The row held past <see cref="SignInDatabase.EndingTakes"/>, it is cut there, as a
    /// database that failed, and the change is left pending.
    /// </summary>
    [Theory]
    [InlineData("the caller goes away")]
    [InlineData("the row is held past the bound")]
    public async Task TheTransactionThatEndsALostChangeDoesNotFollowItsCaller(string what)
    {
        var alpha = await OneTeam();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var alphasLink = await MadeAsync(alpha);
        var bravosLink = await MadeAsync(bravo);
        var (first, gate) = await HeldConfirmationAsync(alpha, alphasLink);
        using var away = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var second = World.ConfirmAddressAsync(cluster, await PassAsync(bravo), bravosLink, away.Token);
        await WaitingAsync(1);

        // Bravo's change, asked for while bravo's first transaction holds it: taken once that one
        // is rolled back, before bravo's second transaction asks for it.
        var taking = RecoveryLockTests.Held.BeginAsync(
            cluster,
            "select from account.address_change where token_hash = @link for update",
            ("link", bravosLink)
        );
        await WaitingAsync(2);
        gate.Go.SetResult();
        Assert.IsType<SignInStep<AddressChanged>.Done>(await first.WaitAsync(Ends, Cancel));
        var held = await taking.WaitAsync(Ends, Cancel);
        try
        {
            await WaitingAsync(1);
            if (what == "the row is held past the bound")
            {
                var cut = await Assert.ThrowsAsync<DatabaseException>(() => second.WaitAsync(Ends, Cancel));
                Assert.Equal($"the database did not end the change within {SignInDatabase.EndingTakes.TotalSeconds} seconds", cut.Message);
            }
            else
            {
                await away.CancelAsync();

                // A cancellation that reaches a statement ends it within a moment; this one must not.
                await Task.WhenAny(second, Task.Delay(TimeSpan.FromSeconds(1), Cancel));
                Assert.False(second.IsCompleted, "the caller's going away cut the transaction that ends the change");
            }
        }
        finally
        {
            await held.DisposeAsync();
        }

        if (what == "the caller goes away")
        {
            Assert.Equal(
                "another account took the address while the change was confirmed",
                Assert.IsType<SignInStep<AddressChanged>.Refused>(await second.WaitAsync(Ends, Cancel)).Why
            );
        }

        Assert.Equal(
            what == "the caller goes away" ? "ended" : "pending",
            await Look<string>(
                "select case when used_at is not null then 'made' when ended_at is not null then 'ended' else 'pending' end from account.address_change where token_hash = @link",
                ("link", bravosLink)
            )
        );
    }

    /// <summary>
    /// A sign-in beside a confirmation, in either order. The confirmation first: the sign-in's
    /// rows that point at the account (its event, its pass) wait for the confirmation to commit,
    /// since the address's update takes the row's whole lock, and then are written. The sign-in
    /// first (a row of the test's that points at the account, held): the confirmation's update
    /// waits for it. Neither waits on the other in a circle.
    /// </summary>
    [Theory]
    [InlineData("the confirmation first")]
    [InlineData("the sign-in first")]
    public async Task ASignInAndAConfirmationEndWithoutADeadlock(string first)
    {
        var team = await OneTeam();
        var link = await MadeAsync(team);
        if (first == "the confirmation first")
        {
            var (confirming, gate) = await HeldConfirmationAsync(team, link);
            var signingIn = World.AccountPassAsync(cluster, team.User, team.Credential, Cancel);
            await WaitingAsync(1);
            gate.Go.SetResult();

            Assert.IsType<SignInStep<AddressChanged>.Done>(await confirming.WaitAsync(Ends, Cancel));
            var pass = await signingIn.WaitAsync(Ends, Cancel);
            Assert.Equal(1L, await Look<long>("select count(*) from account.page_pass where pass_hash = @pass", ("pass", pass)));
            return;
        }

        var confirmer = await PassAsync(team);
        Task<SignInStep<AddressChanged>> confirmed;
        await using (
            await RecoveryLockTests.Held.BeginAsync(
                cluster,
                "insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @hash, now() + interval '5 minutes')",
                ("user", team.User),
                ("hash", World.MadeUp())
            )
        )
        {
            confirmed = World.ConfirmAddressAsync(cluster, confirmer, link, Cancel);
            await WaitingAsync(1);
        }

        Assert.IsType<SignInStep<AddressChanged>.Done>(await confirmed.WaitAsync(Ends, Cancel));
    }

    /// <summary>
    /// The confirmation's one lock on the account is taken whole at its start and never raised: a
    /// row of the test's that points at the account (a security event, which takes the key share
    /// of the account's row), held open, keeps the confirmation waiting on its hold of the account,
    /// its first statement that locks, and not on the address's update. A hold that let such a row
    /// in would get past it and wait at the update, raising its lock part-way through the step.
    /// </summary>
    [Fact]
    public async Task AConfirmationWaitsForARowThatPointsAtTheAccountAtItsHoldNotAtTheUpdate()
    {
        var team = await OneTeam();
        var link = await MadeAsync(team);
        var confirmer = await PassAsync(team);
        Task<SignInStep<AddressChanged>> confirmed;
        await using (
            await RecoveryLockTests.Held.BeginAsync(
                cluster,
                "insert into account.user_security_event (id, user_id, kind, detail) values (@id, @user, 'address changed', 'held by the test')",
                ("id", Guid.CreateVersion7()),
                ("user", team.User)
            )
        )
        {
            confirmed = World.ConfirmAddressAsync(cluster, confirmer, link, Cancel);
            await WaitingAsync(1);
            Assert.Equal(
                SignInSql.HoldAccountWhole.Text.Replace("@Id", "$1", StringComparison.Ordinal),
                await Look<string>(
                    """
                    select string_agg(distinct a.query, ' | ')
                    from pg_locks l join pg_stat_activity a on a.pid = l.pid
                    where not l.granted and a.datname = current_database()
                    """
                )
            );
        }

        Assert.IsType<SignInStep<AddressChanged>.Done>(await confirmed.WaitAsync(Ends, Cancel));
        Assert.Equal(NewAddress, await Look<string>("select email from account.user_account where id = @user", ("user", team.User)));
    }

    /// <summary>
    /// An ask for a recovery of the old address behind a confirmation: it waits for the account's
    /// row, and finds no account once the confirmation commits (the row it waited for no longer
    /// has the address), or finds it where the confirmation's notice failed and it rolled back.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARecoveryAskedForTheOldAddressBehindAConfirmationFindsWhatItLeft(bool noticeFails)
    {
        var team = await OneTeam();
        var link = await MadeAsync(team);
        var (confirming, gate) = await HeldConfirmationAsync(team, link, noticeFails);
        var asking = World.AskRecoveryAsync(cluster, World.OwnerAddress("alpha"), Cancel);
        await WaitingAsync(1);
        gate.Go.SetResult();

        if (noticeFails)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => confirming.WaitAsync(Ends, Cancel));
            Assert.IsType<RecoveryAsking.Made>((await asking.WaitAsync(Ends, Cancel)).Asking);
            return;
        }

        Assert.IsType<SignInStep<AddressChanged>.Done>(await confirming.WaitAsync(Ends, Cancel));
        Assert.IsType<RecoveryAsking.NoAccount>((await asking.WaitAsync(Ends, Cancel)).Asking);
    }
}
