using System.Security.Cryptography;
using InfernoCloud.Data;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The purge's claim (#434 B8) against each step that can meet it, with real concurrency, in both
/// orders: a restore by the team's owner, an acceptance of one of the team's invitations, and an
/// opening of a break-glass, by the claim and by the owner's mark before it; and the deletion
/// against the guard's touch of a sign-in's last use, against a sign-in being made and against
/// the deletion of a member's account. (Two
/// runs never meet: the job runs one task, and its login has one connection.) Each step is the data layer's own method on a way to the database of its
/// own; the first is stopped inside it, by a row the test holds or by the purge's own stop, and the
/// second sent to wait on what the first holds or to find what it left. The purge gives up a row a
/// person's step holds past its longest wait, and the next run finishes; a step after the claim is
/// refused, as the team can no longer be restored or joined.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class PurgeLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private Task<Purged> PurgeAsync(StoodInLedger ledger, Func<PurgePoint, Guid, Task>? at = null) => PurgeTests.PurgeAsync(cluster, ledger, at: at);

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The team's registry row: its status, or gone.</summary>
    private Task<string> RegistryAsync(Guid team) =>
        Look<string>("select coalesce((select status from operator.team where id = @team), 'gone')", ("team", team));

    /// <summary>What a purge says of a team it gave up on: the start of its line.</summary>
    private const string GaveUp = "teams: 0 purged, 0 found kept, 1 given up, 0 failed; gave up on a row another transaction held (the database refused (55P03";

    // --- A restore -------------------------------------------------------------------------------

    /// <summary>
    /// Alpha marked by its owner, its 14 days ending a few seconds from now, with a pass of the
    /// owner's made now: a restore begun before they end and a claim after are both possible.
    /// </summary>
    private async Task<(TeamOf Alpha, byte[] Pass)> EndingAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await TeamDeletionTests.MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        var pass = World.MadeUp();
        await using var look = cluster.AsSuperuser();
        await using var connection = await look.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync("set local session_replication_role = replica", Cancel);
        await connection.RunAsync(
            """
            update operator.team set purge_after = clock_timestamp() + interval '3 seconds' where id = @team;
            insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @pass, now() + interval '5 minutes');
            """,
            Cancel,
            ("team", alpha.Team),
            ("user", alpha.User),
            ("pass", pass)
        );
        await transaction.CommitAsync(Cancel);
        return (alpha, pass);
    }

    /// <summary>Waits until the team's 14 days are over by the database's clock.</summary>
    private async Task OverAsync(Guid team)
    {
        var until = DateTime.UtcNow + Ends;
        while (!await Look<bool>("select purge_after <= clock_timestamp() from operator.team where id = @team", ("team", team)))
        {
            Assert.True(DateTime.UtcNow < until, "the team's 14 days did not end");
            await Task.Delay(100, Cancel);
        }
    }

    private async Task<SignInStep<MarkMoved>> RestoreAsync(Guid team, byte[] pass)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RestoreTeamAsync(pass, team, Cancel);
    }

    /// <summary>
    /// The restore first, begun while the 14 days run and stopped at the team's lock with the
    /// registry's row held (the test holds the owner's membership): once they are over, the purge
    /// finds the team due, waits for the row and gives it up. Let go, the restore ends: the team is
    /// active, and the next run finds nothing due. No entry is written.
    /// </summary>
    [Fact]
    public async Task ARestoreFirstMakesTheClaimGiveUpAndTheTeamIsRestored()
    {
        var (alpha, pass) = await EndingAsync();
        var ledger = new StoodInLedger();
        Task<SignInStep<MarkMoved>> restoring;
        Purged purged;
        await using (
            await RecoveryLockTests.Held.BeginAsync(
                cluster,
                "select from team.membership where team_id = @team and role = 'owner' for update",
                ("team", alpha.Team)
            )
        )
        {
            restoring = RestoreAsync(alpha.Team, pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            await OverAsync(alpha.Team);
            purged = await PurgeAsync(ledger).WaitAsync(Ends, Cancel);
            Assert.False(restoring.IsCompleted);
        }

        Assert.StartsWith(GaveUp, purged.ToString(), StringComparison.Ordinal);
        Assert.Equal(PurgeEnd.GaveUp, purged.End);
        Assert.IsType<SignInStep<MarkMoved>.Done>(await restoring.WaitAsync(Ends, Cancel));
        Assert.Equal("active", await RegistryAsync(alpha.Team));
        Assert.Equal("teams: 0 purged, 0 found kept, 0 given up, 0 failed", (await PurgeAsync(ledger)).ToString());
        Assert.Empty(ledger.Entries);
    }

    /// <summary>
    /// The claim first: a restore begun while the 14 days run is stopped before the registry's row
    /// (the test holds the owner's account); once they are over the purge claims the team and is
    /// stopped before its claim commits; the restore, let go, waits for the row; the claim commits,
    /// and the restore finds the team being purged and is refused. The purge then finishes.
    /// </summary>
    [Fact]
    public async Task AClaimFirstRefusesTheRestore()
    {
        var (alpha, pass) = await EndingAsync();
        var ledger = new StoodInLedger();
        var (claiming, commit) = (Signal(), Signal());
        Task<SignInStep<MarkMoved>> restoring;
        Task<Purged> purging;
        await using (var account = await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.user_account where id = @id for update", ("id", alpha.User)))
        {
            restoring = RestoreAsync(alpha.Team, pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            await OverAsync(alpha.Team);
            purging = PurgeAsync(
                ledger,
                async (point, _) =>
                {
                    if (point == PurgePoint.Claiming)
                    {
                        claiming.SetResult();
                        await commit.Task;
                    }
                    else if (point == PurgePoint.Claimed)
                    {
                        // The restore ends before the deletion asks for the row, so that the
                        // deletion's wait is not the test's.
                        await restoring;
                    }
                }
            );
            await claiming.Task.WaitAsync(Ends, Cancel);
        }

        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(restoring.IsCompleted);
        commit.SetResult();

        var refused = Assert.IsType<SignInStep<MarkMoved>.Refused>(await restoring.WaitAsync(Ends, Cancel));
        Assert.StartsWith("the team is purging", refused.Why, StringComparison.Ordinal);
        Assert.Equal("teams: 1 purged, 0 found kept, 0 given up, 0 failed", (await purging.WaitAsync(Ends, Cancel)).ToString());
        Assert.Equal("gone", await RegistryAsync(alpha.Team));
        Assert.Single(ledger.Entries);
    }

    // --- An invitation's acceptance ------------------------------------------------------------------

    /// <summary>Alpha, live, with an invitation to a new address, opened.</summary>
    private async Task<(TeamOf Alpha, InvitationKey Key, Guid Ceremony, Guid Invitation)> InvitedAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (token, invitation) = (World.MadeUp(), Guid.CreateVersion7());
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into team.person (team_id, id, name) values (@team, @person, 'Dee Driver');
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @id, 'dee@example.com', 'driver', @person, @by, @token, now() + interval '7 days')
                """,
                Cancel,
                ("team", alpha.Team),
                ("person", Guid.CreateVersion7()),
                ("id", invitation),
                ("by", alpha.Person),
                ("token", token)
            );
        }

        var key = new InvitationKey(alpha.Team, token);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var ceremony = Assert.IsType<InvitationOpening.Opened>(
                await new SignInDatabase(database).OpenInvitationAsync(
                    key,
                    DateTimeOffset.UtcNow.AddMinutes(5),
                    (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                    World.NoSignIn,
                    Cancel
                )
            )
            .Ceremony;
        return (alpha, key, ceremony, invitation);
    }

    /// <summary>
    /// The invitation accepted by a new account, by the data layer's own method, the passkey library
    /// stood in for; where <paramref name="verifying"/> is given, the passkey's check (inside the
    /// acceptance's transaction, the invitation read as live and nothing held) says so and waits for
    /// <paramref name="go"/>.
    /// </summary>
    private async Task<InvitationAcceptance> AcceptAsync(InvitationKey key, Guid ceremony, TaskCompletionSource? verifying = null, Task? go = null)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            key,
            ceremony,
            World.Adult,
            World.Today,
            async (state, _) =>
            {
                verifying?.SetResult();
                await (go ?? Task.CompletedTask);
                return World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16));
            },
            World.NoAssertion,
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    private Task<long> AccountsOfAsync(string address) => Look<long>("select count(*) from account.user_account where email = @email", ("email", address));

    /// <summary>Alpha marked by its owner and its purge brought to now, by the trigger's own moves.</summary>
    private async Task DueAsync(TeamOf alpha)
    {
        await TeamDeletionTests.MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        await World.AsSignInAsync(
            cluster,
            async connection => Assert.Equal(1, await connection.RunAsync("update operator.team set purge_after = now() where id = @team", Cancel, ("team", alpha.Team))),
            Cancel
        );
    }

    /// <summary>
    /// The claim first. An acceptance begun while alpha was live has read the invitation and is
    /// checking the passkey, holding nothing; meanwhile alpha is marked, its purge brought to now,
    /// and the purge claims it and is stopped before its claim commits. The acceptance, let go,
    /// waits to share the registry's row; the claim commits, and the acceptance finds the team
    /// being purged and is refused, making no account. The purge then finishes.
    /// </summary>
    [Fact]
    public async Task AClaimFirstRefusesTheAcceptance()
    {
        var (alpha, key, ceremony, _) = await InvitedAsync();
        var ledger = new StoodInLedger();
        var (verifying, verified, claiming, commit) = (Signal(), Signal(), Signal(), Signal());
        var accepting = AcceptAsync(key, ceremony, verifying, verified.Task);
        await verifying.Task.WaitAsync(Ends, Cancel);
        await DueAsync(alpha);
        var purging = PurgeAsync(
            ledger,
            async (point, _) =>
            {
                if (point == PurgePoint.Claiming)
                {
                    claiming.SetResult();
                    await commit.Task;
                }
                else if (point == PurgePoint.Claimed)
                {
                    await accepting;
                }
            }
        );
        await claiming.Task.WaitAsync(Ends, Cancel);
        verified.SetResult();
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(accepting.IsCompleted);

        commit.SetResult();

        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("teams: 1 purged, 0 found kept, 0 given up, 0 failed", (await purging.WaitAsync(Ends, Cancel)).ToString());
        Assert.Equal(0L, await AccountsOfAsync("dee@example.com"));
        Assert.Equal("gone", await RegistryAsync(alpha.Team));
    }

    /// <summary>
    /// The acceptance first, the registry's row shared while alpha is live and stopped at the
    /// invitation, which the test holds: the mark waits for the row. Let go, the acceptance makes
    /// Dee a member and the mark then marks the team with her in it; once due, the purge takes her
    /// membership with the team and leaves her account, with no team, as it leaves every member's.
    /// (A team being deleted refuses an acceptance before it holds anything, so no acceptance can
    /// hold the row against the claim itself.)
    /// </summary>
    [Fact]
    public async Task AnAcceptanceFirstMakesAMemberWhomThePurgeLeavesTheAccount()
    {
        var (alpha, key, ceremony, invitation) = await InvitedAsync();
        Task<InvitationAcceptance> accepting;
        Task marking;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.invitation where id = @id for update", ("id", invitation)))
        {
            accepting = AcceptAsync(key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            marking = TeamDeletionTests.MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        await marking.WaitAsync(Ends, Cancel);
        var dee = await Look<Guid>("select id from account.user_account where email = 'dee@example.com'");
        Assert.Equal(1L, await Look<long>("select count(*) from team.membership where user_id = @user", ("user", dee)));
        await World.AsSignInAsync(
            cluster,
            async connection => Assert.Equal(1, await connection.RunAsync("update operator.team set purge_after = now() where id = @team", Cancel, ("team", alpha.Team))),
            Cancel
        );

        Assert.Equal("teams: 1 purged, 0 found kept, 0 given up, 0 failed", (await PurgeAsync(new StoodInLedger())).ToString());
        Assert.Equal("gone", await RegistryAsync(alpha.Team));
        Assert.Equal(1L, await AccountsOfAsync("dee@example.com"));
        Assert.Equal(0L, await Look<long>("select count(*) from team.membership where user_id = @user", ("user", dee)));
        Assert.Equal(0L, await Look<long>("select count(*) from account.user_security_event where user_id = @user and kind = 'team purged'", ("user", dee)));
    }

    // --- A break-glass's opening -------------------------------------------------------------------

    /// <summary>The operator's log of an opening that stops at its entry until let go: the opening holds its locks there.</summary>
    private sealed class HeldLog(TaskCompletionSource reached, Task go) : InfernoCloud.SignIn.IOperatorLog
    {
        public async Task WriteAsync(string name, byte[] entry, CancellationToken cancel)
        {
            reached.TrySetResult();
            await go.WaitAsync(cancel);
        }
    }

    private Task<(int Code, string Said)> OpenAsync(Guid team, Guid person, InfernoCloud.SignIn.IOperatorLog log) =>
        BreakGlassTests.RunAsync(cluster, BreakGlassTests.Opening(team, person), new RecordingMail(), log, InfernoCloud.Service.Deployment.Staging, Cancel);

    /// <summary>
    /// The claim first: alpha marked and due, Sam on the support list; the purge claims alpha and is
    /// stopped before its claim commits; an opening on alpha, sent then, waits for the registry's row
    /// the claim holds, then reads it purging and is refused, nothing made. The purge finishes, with
    /// no break-glass to end.
    /// </summary>
    [Fact]
    public async Task AClaimFirstRefusesTheOpening()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        await TeamDeletionTests.MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        await World.AsSignInAsync(
            cluster,
            async connection => await connection.RunAsync("update operator.team set purge_after = now() where id = @team", Cancel, ("team", alpha.Team)),
            Cancel
        );
        var (ledger, log) = (new StoodInLedger(), new StoodInLedger());
        var (claiming, commit) = (Signal(), Signal());
        var purging = PurgeTests.PurgeAsync(
            cluster,
            ledger,
            at: async (point, _) =>
            {
                if (point == PurgePoint.Claiming)
                {
                    claiming.SetResult();
                    await commit.Task;
                }
            },
            operatorLog: log
        );
        await claiming.Task.WaitAsync(Ends, Cancel);

        var opening = OpenAsync(alpha.Team, sam.Id, new BreakGlassTests.RecordingLog());
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(opening.IsCompleted);
        commit.SetResult();

        Assert.Equal(
            (1, "break-glass: refused: the team is purging, and a break-glass is opened on an active team only. Nothing is made.\n"),
            await opening.WaitAsync(Ends, Cancel)
        );
        Assert.Equal("teams: 1 purged, 0 found kept, 0 given up, 0 failed", (await purging.WaitAsync(Ends, Cancel)).ToString());
        Assert.Equal("gone", await RegistryAsync(alpha.Team));
        Assert.Empty(log.Entries);
    }

    /// <summary>
    /// The opening first: alpha live; an opening is stopped at its operator's log entry, its
    /// membership written and the registry's row shared; the owner's mark, sent then, waits for the
    /// row. Let go, the break-glass is opened and the mark made after it. Brought to its purge
    /// within the break-glass's hours, alpha is purged, and the break-glass gets its ending in the
    /// operator's log: no break-glass ends with its team unlogged.
    /// </summary>
    [Fact]
    public async Task AnOpeningFirstHoldsOffTheMarkAndThePurgeLogsItsEnding()
    {
        var (alpha, _, sam) = await BreakGlassTests.SetUpAsync(cluster, Cancel);
        var (reached, go) = (Signal(), Signal());
        var opening = OpenAsync(alpha.Team, sam.Id, new HeldLog(reached, go.Task));
        await reached.Task.WaitAsync(Ends, Cancel);

        var marking = TeamDeletionTests.MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(marking.IsCompleted);
        go.SetResult();

        var (code, said) = await opening.WaitAsync(Ends, Cancel);
        Assert.True(code == 0, said);
        await marking.WaitAsync(Ends, Cancel);
        Assert.Equal("deleted", await RegistryAsync(alpha.Team));
        var membership = await Look<Guid>("select id from team.membership where team_id = @team and by_operator", ("team", alpha.Team));
        await World.AsSignInAsync(
            cluster,
            async connection => await connection.RunAsync("update operator.team set purge_after = now() where id = @team", Cancel, ("team", alpha.Team)),
            Cancel
        );

        var log = new StoodInLedger();
        Assert.Equal("teams: 1 purged, 0 found kept, 0 given up, 0 failed", (await PurgeTests.PurgeAsync(cluster, new StoodInLedger(), operatorLog: log)).ToString());
        Assert.Equal("gone", await RegistryAsync(alpha.Team));
        Assert.StartsWith($"break-glass/{membership:D}-ending-", Assert.Single(log.Entries).Key, StringComparison.Ordinal);
    }

    // --- The guard's touch of a last use, and a sign-in being made -----------------------------------

    /// <summary>
    /// Alpha marked by its owner and due, the owner's sign-in last used two days ago, so that the
    /// guard's touch moves the use; and charlie, live.
    /// </summary>
    private async Task<(TeamOf Alpha, TeamOf Charlie)> DueWithAnOldUseAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        await TeamDeletionTests.MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        await World.AsSignInAsync(
            cluster,
            async connection => await connection.RunAsync("update operator.team set purge_after = now() where id = @team", Cancel, ("team", alpha.Team)),
            Cancel
        );
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync("update account.sign_in_use set last_seen_at = now() - interval '2 days' where sign_in_id = @id", Cancel, ("id", alpha.SignIn));
        return (alpha, charlie);
    }

    /// <summary>The last uses of a sign-in: one, or none.</summary>
    private Task<long> UsesAsync(Guid signIn) => Look<long>("select count(*) from account.sign_in_use where sign_in_id = @id", ("id", signIn));

    /// <summary>
    /// The touch first: a transaction runs the guard's touch of alpha's owner's sign-in (the
    /// guard's own function, which <c>guard.enter</c> runs), which moves its last use and holds it.
    /// The purge claims alpha, writes its entry, deletes alpha's sign-ins and comes to wait for the
    /// use; the transaction then asks for the sign-in, as an account's deletion does after its
    /// sign-ins' uses: each waits on the other. The purge gives up after its longest wait, well
    /// before the database looks for a deadlock, and its deletion is rolled back; the transaction
    /// is let through. Alpha is still purging, its sign-in and the moved use there; the next run
    /// purges it.
    /// </summary>
    [Fact]
    public async Task ATouchFirstMakesTheDeletionGiveUpAndTheNextRunFinishes()
    {
        var (alpha, _) = await DueWithAnOldUseAsync();
        var ledger = new StoodInLedger();
        Purged purged;
        await using (var source = cluster.AsSuperuser())
        await using (var connection = await source.OpenConnectionAsync(Cancel))
        await using (var transaction = await connection.BeginTransactionAsync(Cancel))
        {
            await connection.RunAsync("select guard.touch(@id)", Cancel, ("id", alpha.SignIn));
            var purging = PurgeAsync(ledger);
            await RecoveryLockTests.WaitingAsync(cluster, 1);

            // The purge holds the sign-in by now: asked for without waiting, it is refused.
            await connection.RunAsync("savepoint asked", Cancel);
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                connection.RunAsync("select from account.sign_in where id = @id for update nowait", Cancel, ("id", alpha.SignIn))
            );
            Assert.Equal(PostgresErrorCodes.LockNotAvailable, refused.SqlState);
            await connection.RunAsync("rollback to savepoint asked", Cancel);

            // Asked for again, waiting: a deadlock, which the purge ends by giving up.
            await connection.RunAsync("select from account.sign_in where id = @id for update", Cancel, ("id", alpha.SignIn)).WaitAsync(Ends, Cancel);
            purged = await purging.WaitAsync(Ends, Cancel);
            await transaction.CommitAsync(Cancel);
        }

        Assert.StartsWith(GaveUp, purged.ToString(), StringComparison.Ordinal);
        Assert.Equal(PurgeEnd.GaveUp, purged.End);
        Assert.Equal("purging", await RegistryAsync(alpha.Team));
        Assert.Equal(1L, await Look<long>("select count(*) from account.sign_in where id = @id", ("id", alpha.SignIn)));
        Assert.True(await Look<bool>("select last_seen_at > now() - interval '1 hour' from account.sign_in_use where sign_in_id = @id", ("id", alpha.SignIn)));

        Assert.Equal("teams: 1 purged, 0 found kept, 0 given up, 0 failed", (await PurgeAsync(ledger)).ToString());
        Assert.Equal("gone", await RegistryAsync(alpha.Team));
        Assert.Equal(0L, await UsesAsync(alpha.SignIn));
        Assert.Single(ledger.Entries);
    }

    /// <summary>
    /// The deletion first: stopped with alpha's account rows and anchor gone, its owner's sign-in
    /// and last use deleted and held. The guard's touch of that sign-in, sent then under a wait of
    /// a tenth of a second, does not wait: it leaves alone a use another holds. Let go, the purge
    /// finishes and the use is gone.
    /// </summary>
    [Fact]
    public async Task ADeletionFirstLeavesTheTouchNotWaiting()
    {
        var (alpha, _) = await DueWithAnOldUseAsync();
        var ledger = new StoodInLedger();
        var (gone, go) = (Signal(), Signal());
        var purging = PurgeAsync(
            ledger,
            async (point, _) =>
            {
                if (point == PurgePoint.AnchorGone)
                {
                    gone.SetResult();
                    await go.Task;
                }
            }
        );
        await gone.Task.WaitAsync(Ends, Cancel);

        await using (var source = cluster.AsSuperuser())
        await using (var connection = await source.OpenConnectionAsync(Cancel))
        await using (var transaction = await connection.BeginTransactionAsync(Cancel))
        {
            await connection.RunAsync("set local lock_timeout = '100ms'", Cancel);
            await connection.RunAsync("select guard.touch(@id)", Cancel, ("id", alpha.SignIn)).WaitAsync(Ends, Cancel);
            await transaction.CommitAsync(Cancel);
        }

        go.SetResult();
        Assert.Equal("teams: 1 purged, 0 found kept, 0 given up, 0 failed", (await purging.WaitAsync(Ends, Cancel)).ToString());
        Assert.Equal("gone", await RegistryAsync(alpha.Team));
        Assert.Equal(0L, await UsesAsync(alpha.SignIn));
    }

    /// <summary>
    /// A sign-in being made first: charlie's owner's, its sign-in and last use written as the
    /// sign-in service writes them and not yet committed. The purge, sent then, finishes without
    /// waiting for it: it sees neither row, and deletes a use only where it finds the sign-in
    /// gone. Committed, the new sign-in keeps its use.
    /// </summary>
    [Fact]
    public async Task ASignInBeingMadeFirstIsNotWaitedForAndKeepsItsUse()
    {
        var (alpha, charlie) = await DueWithAnOldUseAsync();
        var (written, commit) = (Signal(), Signal());
        var made = Guid.CreateVersion7();
        var signingIn = World.AsSignInAsync(
            cluster,
            async connection =>
            {
                await connection.RunAsync(
                    """
                    insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at)
                    values (@id, @user, @team, 'browser', @hash, now() + interval '90 days')
                    """,
                    Cancel,
                    ("id", made),
                    ("user", charlie.User),
                    ("team", charlie.Team),
                    ("hash", World.MadeUp())
                );
                await connection.RunAsync("insert into account.sign_in_use (sign_in_id, last_seen_at) values (@id, now())", Cancel, ("id", made));
                written.SetResult();
                await commit.Task;
            },
            Cancel
        );
        await written.Task.WaitAsync(Ends, Cancel);

        var ledger = new StoodInLedger();
        Assert.Equal("teams: 1 purged, 0 found kept, 0 given up, 0 failed", (await PurgeAsync(ledger).WaitAsync(Ends, Cancel)).ToString());
        commit.SetResult();
        await signingIn.WaitAsync(Ends, Cancel);

        Assert.Equal("gone", await RegistryAsync(alpha.Team));
        Assert.Equal(0L, await UsesAsync(alpha.SignIn));
        Assert.Equal(1L, await UsesAsync(made));
    }

    // --- A member's account deleted --------------------------------------------------------------

    /// <summary>
    /// Alpha marked by its owner and due; Dee, a driver of alpha, signed in to alpha, with a pass
    /// for her account's deletion made now and a recovery open (which the test holds to stop the
    /// deletion inside the account's cascade).
    /// </summary>
    private sealed record MemberScene(TeamOf Alpha, Guid Dee, Guid SignIn, byte[] Pass, string Address, Guid Recovery);

    private async Task<MemberScene> MemberSceneAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (_, dee) = await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        var hash = await World.SignInAsync(cluster, alpha.Team, dee, Cancel);
        var (pass, recovery) = (World.MadeUp(), Guid.CreateVersion7());
        await using (var hand = cluster.AsSuperuser())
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
        }

        await TeamDeletionTests.MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        await World.AsSignInAsync(
            cluster,
            async connection => await connection.RunAsync("update operator.team set purge_after = now() where id = @team", Cancel, ("team", alpha.Team)),
            Cancel
        );
        var signIn = await Look<Guid>("select id from account.sign_in where credential_hash = @hash", ("hash", hash));
        var address = await Look<string>("select email from account.user_account where id = @id", ("id", dee));
        return new MemberScene(alpha, dee, signIn, pass, address, recovery);
    }

    /// <summary>A sign-in's last use, held by another transaction: asked for without waiting, it is refused.</summary>
    private async Task UseHeldAsync(Guid signIn)
    {
        await using var look = cluster.AsSuperuser();
        await using var connection = await look.OpenConnectionAsync(Cancel);
        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            connection.RunAsync("select from account.sign_in_use where sign_in_id = @id for update nowait", Cancel, ("id", signIn))
        );
        Assert.Equal(PostgresErrorCodes.LockNotAvailable, refused.SqlState);
    }

    private async Task<SignInStep<AccountDeletion>> DeleteAsync(MemberScene scene)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).DeleteAccountAsync(scene.Pass, scene.Address, Cancel);
    }

    /// <summary>
    /// Dee's own account deleted against the purge of alpha, by the data layer's own methods. An
    /// account's deletion takes its sign-ins' last uses and then, by the account's cascade, its
    /// sign-ins; the purge takes alpha's sign-ins and then their uses: the two can wait on each
    /// other. The deletion first is stopped inside the cascade (the test holds Dee's open
    /// recovery), its uses deleted; the purge, sent then, waits for a row it holds and gives up.
    /// The purge first is stopped with alpha's sign-ins deleted and their uses not yet; the
    /// deletion, sent then, deletes Dee's uses and comes to wait for her sign-in; the purge, let
    /// go, waits for the use: each waits on the other, and the purge gives up after its longest
    /// wait, well before the database looks for a deadlock. Either way the deletion ends as it
    /// would alone, no deadlock reaches it, and the next run purges alpha.
    /// </summary>
    [Theory]
    [InlineData("deletion")]
    [InlineData("purge")]
    public async Task AMembersAccountDeletionEndsAndThePurgeGivesUpForTheNextRun(string first)
    {
        var scene = await MemberSceneAsync();
        var ledger = new StoodInLedger();
        Task<SignInStep<AccountDeletion>> deleting;
        Purged purged;
        if (first == "deletion")
        {
            await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.recovery where id = @id for update", ("id", scene.Recovery)))
            {
                deleting = DeleteAsync(scene);
                await RecoveryLockTests.WaitingAsync(cluster, 1);
                await UseHeldAsync(scene.SignIn);
                purged = await PurgeAsync(ledger).WaitAsync(Ends, Cancel);
                Assert.False(deleting.IsCompleted);
            }
        }
        else
        {
            var (stopped, go) = (Signal(), Signal());
            var purging = PurgeAsync(
                ledger,
                async (point, _) =>
                {
                    if (point == PurgePoint.SignInsGone)
                    {
                        stopped.SetResult();
                        await go.Task;
                    }
                }
            );
            await stopped.Task.WaitAsync(Ends, Cancel);
            deleting = DeleteAsync(scene);
            await RecoveryLockTests.WaitingAsync(cluster, 1);

            await UseHeldAsync(scene.SignIn);

            go.SetResult();
            purged = await purging.WaitAsync(Ends, Cancel);
        }

        Assert.IsType<SignInStep<AccountDeletion>.Done>(await deleting.WaitAsync(Ends, Cancel));
        Assert.StartsWith(GaveUp, purged.ToString(), StringComparison.Ordinal);
        Assert.Equal(PurgeEnd.GaveUp, purged.End);
        Assert.Equal("purging", await RegistryAsync(scene.Alpha.Team));
        Assert.Equal(0L, await Look<long>("select count(*) from account.user_account where id = @id", ("id", scene.Dee)));
        Assert.Equal(0L, await UsesAsync(scene.SignIn));

        Assert.Equal("teams: 1 purged, 0 found kept, 0 given up, 0 failed", (await PurgeAsync(ledger)).ToString());
        Assert.Equal("gone", await RegistryAsync(scene.Alpha.Team));
        Assert.Equal(0L, await UsesAsync(scene.Alpha.SignIn));
    }
}
