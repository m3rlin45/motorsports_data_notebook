using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.Schema;

namespace InfernoCloud.Tests;

// A marked team's restore and purge now (#433, rulings 107 and 108; 0010) against each step that can meet them,
// with real concurrency, in both orders: each other, the owner's account deleted, the owner's account recovered;
// and a mark against an invitation's acceptance, which shares the registry's row. Each step is the data layer's
// own method on a way to the database of its own; the first is stopped inside it by a row the test holds, or by
// its stood-in passkey library, and the second sent to wait on what the first holds. Then the test lets go, and
// what each found is asserted.
[Collection(DatabaseCollection.Name)]
public sealed class TeamDeletionLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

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

    private Task<RecoveryLockTests.Held> HoldOwnerAsync(Scene scene) =>
        RecoveryLockTests.Held.BeginAsync(cluster, "select from team.membership where team_id = @team and role = 'owner' for update", ("team", scene.Alpha.Team));

    private Task<string> RegistryAsync(Scene scene) =>
        Look<string>(
            "select status || case when status = 'deleted' then case when purge_after > now() then ', running' else ', over' end else '' end from operator.team where id = @id",
            ("id", scene.Alpha.Team)
        );

    private static T Done<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Done>(step).Made;

    private static string Why<T>(SignInStep<T> step) => Assert.IsType<SignInStep<T>.Refused>(step).Why;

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

    private async Task<SignInStep<AccountDeletion>> DeleteAsync(Scene scene, byte[] pass)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).DeleteAccountAsync(pass, scene.Address, Cancel);
    }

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

    private async Task<(byte[] Link, Guid Ceremony)> RecoveryAsync(Scene scene)
    {
        var (asking, link) = await World.AskRecoveryAsync(cluster, scene.Address, Cancel);
        Assert.IsType<RecoveryAsking.Made>(asking);
        return (link, Assert.IsType<RecoveryOpening.Opened>(await World.OpenRecoveryAsync(cluster, link, Cancel)).Ceremony);
    }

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
