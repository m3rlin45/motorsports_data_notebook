using System.Security.Cryptography;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The purge's claim (#434 B8) against each step that can meet it, with real concurrency, in both
/// orders: a restore by the team's owner, an acceptance of one of the team's invitations, and an
/// opening of a break-glass, by the claim and by the owner's mark before it. (Two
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
}
