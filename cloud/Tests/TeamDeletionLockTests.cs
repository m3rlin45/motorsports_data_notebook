using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.Schema;

namespace InfernoCloud.Tests;

/// <summary>
/// A marked team's restore and purge now (#433, rulings 107 and 108; 0010) against each step that
/// can meet them, with real concurrency, in both orders: each other, the owner's account deleted,
/// the owner's account recovered; and a mark against an invitation's acceptance, which shares the
/// registry's row. Each step is the data layer's own method on a way to the database of its own;
/// the first is stopped inside it by a row the test holds, or by its stood-in passkey library,
/// and the second sent to wait on what the first holds. Then the test lets go, and what each found
/// is asserted.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class TeamDeletionLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>Alpha, marked by its owner, with two of the owner's passes made now, and bravo beside it, active.</summary>
    private sealed record Scene(TeamOf Alpha, string Address, byte[] Pass, byte[] OtherPass);

    private async Task<Scene> SceneAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await TeamDeletionTests.MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        var (pass, other) = (World.MadeUp(), World.MadeUp());
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @pass, now() + interval '5 minutes');
                insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @other, now() + interval '5 minutes');
                """,
                Cancel,
                ("user", alpha.User),
                ("pass", pass),
                ("other", other)
            );
        }

        return new Scene(alpha, World.OwnerAddress("alpha"), pass, other);
    }

    private async Task<SignInStep<MarkMoved>> RestoreAsync(Scene scene, byte[] pass)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RestoreTeamAsync(pass, scene.Alpha.Team, Cancel);
    }

    private async Task<SignInStep<MarkMoved>> PurgeNowAsync(Scene scene, byte[] pass)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).PurgeTeamNowAsync(pass, scene.Alpha.Team, "alpha", Cancel);
    }

    /// <summary>
    /// The test's hold of alpha's owner's membership: a restore or purge now waits there for the
    /// team's lock, the account shared and the registry's row held; an account's deletion waits
    /// there for the account's memberships, the account held.
    /// </summary>
    private Task<RecoveryLockTests.Held> HoldOwnerAsync(Scene scene) =>
        RecoveryLockTests.Held.BeginAsync(cluster, "select from team.membership where team_id = @team and role = 'owner' for update", ("team", scene.Alpha.Team));

    /// <summary>Alpha's registry row: its status, and whether its 14 days still run.</summary>
    private Task<string> RegistryAsync(Scene scene) =>
        Look<string>(
            "select status || case when status = 'deleted' then case when purge_after > now() then ', running' else ', over' end else '' end from operator.team where id = @id",
            ("id", scene.Alpha.Team)
        );

    private static T Done<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Done>(step).Made;

    private static string Why<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Refused>(step).Why;

    // --- The restore and purge now ---------------------------------------------------------------

    /// <summary>The restore first, stopped at the team's lock: purge now waits for the registry's row, then finds the team active and is refused.</summary>
    [Fact]
    public async Task ARestoreFirstRefusesPurgeNow()
    {
        var scene = await SceneAsync();
        Task<SignInStep<MarkMoved>> restoring;
        Task<SignInStep<MarkMoved>> purging;
        await using (await HoldOwnerAsync(scene))
        {
            restoring = RestoreAsync(scene, scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            purging = PurgeNowAsync(scene, scene.OtherPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(scene.Alpha.Team, Done(await restoring.WaitAsync(Ends, Cancel)).Team);
        Assert.StartsWith("the team is active", Why(await purging.WaitAsync(Ends, Cancel)), StringComparison.Ordinal);
        Assert.Equal("active", await RegistryAsync(scene));
    }

    /// <summary>Purge now first, stopped at the team's lock: the restore waits for the registry's row, then finds the 14 days over and is refused.</summary>
    [Fact]
    public async Task PurgeNowFirstRefusesTheRestore()
    {
        var scene = await SceneAsync();
        Task<SignInStep<MarkMoved>> purging;
        Task<SignInStep<MarkMoved>> restoring;
        await using (await HoldOwnerAsync(scene))
        {
            purging = PurgeNowAsync(scene, scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            restoring = RestoreAsync(scene, scene.OtherPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(scene.Alpha.Team, Done(await purging.WaitAsync(Ends, Cancel)).Team);
        Assert.StartsWith("the team is deleted, its 14 days over", Why(await restoring.WaitAsync(Ends, Cancel)), StringComparison.Ordinal);
        Assert.Equal("deleted, over", await RegistryAsync(scene));
    }

    // --- The owner's account deleted ---------------------------------------------------------------

    private async Task<SignInStep<AccountDeletion>> DeleteAsync(Scene scene, byte[] pass)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).DeleteAccountAsync(pass, scene.Address, Cancel);
    }

    /// <summary>
    /// The restore first, stopped at the team's lock with the account shared: the deletion waits for
    /// the account; the team is restored, and the deletion then finds the account owns a team and
    /// deletes nothing.
    /// </summary>
    [Fact]
    public async Task ARestoreFirstThenTheDeletionFindsTheAccountOwnsATeam()
    {
        var scene = await SceneAsync();
        Task<SignInStep<MarkMoved>> restoring;
        Task<SignInStep<AccountDeletion>> deleting;
        await using (await HoldOwnerAsync(scene))
        {
            restoring = RestoreAsync(scene, scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            deleting = DeleteAsync(scene, scene.OtherPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await restoring.WaitAsync(Ends, Cancel));
        var deletion = Done(await deleting.WaitAsync(Ends, Cancel));
        Assert.Equal((false, true), (deletion.Deleted, deletion.OwnsTeam));
        Assert.Equal("active", await RegistryAsync(scene));
    }

    /// <summary>
    /// The deletion first, stopped at the account's passkeys with the account held: the restore
    /// waits for the account; the deletion finds the account owns a team (a marked team's owner
    /// is its owner still) and deletes nothing, and the restore then restores the team.
    /// </summary>
    [Fact]
    public async Task ADeletionFirstFindsTheAccountOwnsATeamThenTheRestore()
    {
        var scene = await SceneAsync();
        Task<SignInStep<AccountDeletion>> deleting;
        Task<SignInStep<MarkMoved>> restoring;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.credential where user_id = @user for update", ("user", scene.Alpha.User)))
        {
            deleting = DeleteAsync(scene, scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            restoring = RestoreAsync(scene, scene.OtherPass);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        var deletion = Done(await deleting.WaitAsync(Ends, Cancel));
        Assert.Equal((false, true), (deletion.Deleted, deletion.OwnsTeam));
        Done(await restoring.WaitAsync(Ends, Cancel));
        Assert.Equal("active", await RegistryAsync(scene));
    }

    // --- The owner's account recovered -------------------------------------------------------------

    private async Task<(byte[] Link, Guid Ceremony)> RecoveryAsync(Scene scene)
    {
        var (asking, link) = await World.AskRecoveryAsync(cluster, scene.Address, Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        return (link, Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel)).Ceremony);
    }

    /// <summary>
    /// The recovery first, stopped while its answer is verified, the account held: the restore
    /// waits for the account. The recovery ends the account's passes, the restore's among them, so
    /// the restore is then refused and the team stays marked.
    /// </summary>
    [Fact]
    public async Task ARecoveryFirstRefusesTheRestore()
    {
        var scene = await SceneAsync();
        var (link, ceremony) = await RecoveryAsync(scene);
        var (reached, go) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var recovering = World.FinishRecoveryAsync(
            cluster,
            link,
            ceremony,
            RandomNumberGenerator.GetBytes(16),
            Cancel,
            async (state, _) =>
            {
                reached.SetResult();
                await go.Task;
                return World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16));
            }
        );
        await reached.Task.WaitAsync(Ends, Cancel);
        var restoring = RestoreAsync(scene, scene.Pass);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(restoring.IsCompleted);

        go.SetResult();

        Done(await recovering.WaitAsync(Ends, Cancel));
        Assert.Equal("the pass is not an account's pass that is unexpired", Why(await restoring.WaitAsync(Ends, Cancel)));
        Assert.Equal("deleted, running", await RegistryAsync(scene));
    }

    /// <summary>
    /// The restore first, stopped at the team's lock with the account shared: the recovery waits for
    /// the account; the team is restored, and the recovery then ends as it would have.
    /// </summary>
    [Fact]
    public async Task ARestoreFirstThenTheRecovery()
    {
        var scene = await SceneAsync();
        var (link, ceremony) = await RecoveryAsync(scene);
        Task<SignInStep<MarkMoved>> restoring;
        Task<SignInStep<Recovered>> recovering;
        await using (await HoldOwnerAsync(scene))
        {
            restoring = RestoreAsync(scene, scene.Pass);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            recovering = World.FinishRecoveryAsync(cluster, link, ceremony, RandomNumberGenerator.GetBytes(16), Cancel);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Done(await restoring.WaitAsync(Ends, Cancel));
        Done(await recovering.WaitAsync(Ends, Cancel));
        Assert.Equal("active", await RegistryAsync(scene));
    }

    // --- A mark against an invitation's acceptance -------------------------------------------------

    /// <summary>
    /// A mark as the sign-in service's role makes one: the registry's row held, then moved. Begun,
    /// it waits wherever the row is shared; <paramref name="commit"/> lets it end.
    /// </summary>
    private async Task MarkHeldAsync(Guid team, Guid by, Task commit, TaskCompletionSource? held = null)
    {
        await World.AsSignInAsync(
            cluster,
            async connection =>
            {
                await connection.RunAsync(SignInSql.HoldRegistryRow.Text, Cancel, ("team", team));
                await connection.RunAsync(
                    "update operator.team set status = 'deleted', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC', deleted_by = @by where id = @team",
                    Cancel,
                    ("team", team),
                    ("by", by)
                );
                held?.SetResult();
                await commit;
            },
            Cancel
        );
    }

    /// <summary>Bravo, active, with an invitation to a new address: its key, and the invitation.</summary>
    private async Task<(TeamOf Bravo, InvitationKey Key, Guid Invitation)> InvitedAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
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
                ("team", bravo.Team),
                ("person", Guid.CreateVersion7()),
                ("id", invitation),
                ("by", bravo.Person),
                ("token", token)
            );
        }

        return (bravo, new InvitationKey(bravo.Team, token), invitation);
    }

    /// <summary>The invitation's link opened by the data layer's own method: a registration's ceremony, the address having no account.</summary>
    private async Task<Guid> OpenAsync(InvitationKey key)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return Assert.IsType<InvitationOpening.Opened>(
                await new SignInDatabase(database).OpenInvitationAsync(
                    key,
                    DateTimeOffset.UtcNow.AddMinutes(5),
                    (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                    World.NoSignIn,
                    Cancel
                )
            )
            .Ceremony;
    }

    /// <summary>The invitation accepted by a new account, by the data layer's own method, the passkey library stood in for.</summary>
    private async Task<InvitationAcceptance> AcceptAsync(InvitationKey key, Guid ceremony)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).AcceptInvitationAsync(
            key,
            ceremony,
            World.Adult,
            World.Today,
            (state, _) => Task.FromResult<VerifiedPasskey?>(World.NewPasskey(Guid.Parse(state), RandomNumberGenerator.GetBytes(16))),
            World.NoAssertion,
            new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
            Cancel
        );
    }

    private Task<string> InvitationStateAsync(Guid team, Guid invitation) =>
        Look<string>(
            """
            select format('%s, %s, members %s',
                (select status from operator.team where id = @team),
                (select case when accepted_at is null then 'pending' else 'accepted' end from team.invitation where id = @invitation),
                (select count(*) from team.membership where team_id = @team))
            """,
            ("team", team),
            ("invitation", invitation)
        );

    /// <summary>
    /// The mark first, the registry's row held and moved: an acceptance with its passkey verified
    /// waits to share the row, then finds the team marked and is refused; the invitation stays
    /// pending and the team has its one member.
    /// </summary>
    [Fact]
    public async Task AMarkFirstRefusesTheAcceptance()
    {
        var (bravo, key, invitation) = await InvitedAsync();
        var (held, commit) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        var ceremony = await OpenAsync(key);
        var marking = MarkHeldAsync(bravo.Team, bravo.User, commit.Task, held);
        await held.Task.WaitAsync(Ends, Cancel);
        var accepting = AcceptAsync(key, ceremony);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(accepting.IsCompleted);

        commit.SetResult();

        await marking.WaitAsync(Ends, Cancel);
        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("deleted, pending, members 1", await InvitationStateAsync(bravo.Team, invitation));
    }

    /// <summary>
    /// The acceptance first, the registry's row shared and stopped at the invitation, which the test
    /// holds: the mark waits for the row, the acceptance ends with its member, and the mark then
    /// marks the team with the member in it.
    /// </summary>
    [Fact]
    public async Task AnAcceptanceFirstThenTheMark()
    {
        var (bravo, key, invitation) = await InvitedAsync();
        var ceremony = await OpenAsync(key);
        Task<InvitationAcceptance> accepting;
        Task marking;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.invitation where id = @id for update", ("id", invitation)))
        {
            accepting = AcceptAsync(key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            marking = MarkHeldAsync(bravo.Team, bravo.User, Task.CompletedTask);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        await marking.WaitAsync(Ends, Cancel);
        Assert.Equal("deleted, accepted, members 2", await InvitationStateAsync(bravo.Team, invitation));
    }

    // --- A plain change of the registry's row against an acceptance ------------------------------

    /// <summary>
    /// A team suspended by hand, a plain update of the registry's row with nothing held first, as
    /// any change of the row by a hand or a later step: begun, it waits wherever the row is shared;
    /// <paramref name="commit"/> lets it end.
    /// </summary>
    private async Task SuspendedByHandAsync(Guid team, Task commit, TaskCompletionSource? held = null)
    {
        await using var hand = cluster.AsSuperuser();
        await using var connection = await hand.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync("update operator.team set status = 'suspended', status_reason = 'unpaid' where id = @team", Cancel, ("team", team));
        held?.SetResult();
        await commit;
        await transaction.CommitAsync(Cancel);
    }

    /// <summary>
    /// The plain change first, under way: an acceptance with its passkey verified waits to share the
    /// registry's row, then finds the team suspended and is refused; the invitation stays pending.
    /// </summary>
    [Fact]
    public async Task APlainChangeOfTheStatusFirstRefusesTheAcceptance()
    {
        var (bravo, key, invitation) = await InvitedAsync();
        var ceremony = await OpenAsync(key);
        var commit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var suspending = SuspendedByHandAsync(bravo.Team, commit.Task, held);
        await held.Task.WaitAsync(Ends, Cancel);
        var accepting = AcceptAsync(key, ceremony);
        await RecoveryLockTests.WaitingAsync(cluster, 1);
        Assert.False(accepting.IsCompleted);

        commit.SetResult();

        await suspending.WaitAsync(Ends, Cancel);
        Assert.IsType<InvitationAcceptance.Refused>(await accepting.WaitAsync(Ends, Cancel));
        Assert.Equal("suspended, pending, members 1", await InvitationStateAsync(bravo.Team, invitation));
    }

    /// <summary>
    /// The acceptance first, the registry's row shared and stopped at the invitation, which the test
    /// holds: a plain change of the status waits for the share, the acceptance ends with its
    /// member, and the team is then suspended with the member in it.
    /// </summary>
    [Fact]
    public async Task AnAcceptanceFirstThenAPlainChangeOfTheStatus()
    {
        var (bravo, key, invitation) = await InvitedAsync();
        var ceremony = await OpenAsync(key);
        Task<InvitationAcceptance> accepting;
        Task suspending;
        await using (await RecoveryLockTests.Held.BeginAsync(cluster, "select from team.invitation where id = @id for update", ("id", invitation)))
        {
            accepting = AcceptAsync(key, ceremony);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            suspending = SuspendedByHandAsync(bravo.Team, Task.CompletedTask);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
            Assert.False(suspending.IsCompleted);
        }

        Assert.IsType<InvitationAcceptance.Accepted>(await accepting.WaitAsync(Ends, Cancel));
        await suspending.WaitAsync(Ends, Cancel);
        Assert.Equal("suspended, accepted, members 2", await InvitationStateAsync(bravo.Team, invitation));
    }
}
