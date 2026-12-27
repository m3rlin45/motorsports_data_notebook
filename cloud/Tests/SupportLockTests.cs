using InfernoCloud.Data;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class SupportLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Ends = TimeSpan.FromSeconds(30);

    private const string TeamsLock = "select from team.membership where team_id = @team and role = 'owner' for update";

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private Task<SignInStep<SupportGranted>> GrantAsync(byte[] pass, Guid supportPerson) => SupportGrantTests.GrantAsync(cluster, pass, supportPerson, Cancel);

    private async Task<SupportRemoval> TakeOffAsync(Guid supportPerson)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RemoveSupportPersonAsync(supportPerson, _ => Task.CompletedTask, Cancel);
    }

    private Task<long> LiveAsync(Guid user, Guid team) =>
        Look<long>(
            "select count(*) from team.membership where user_id = @user and team_id = @team and ends_at > now()",
            ("user", user),
            ("team", team)
        );

    private async Task<(TeamOf Alpha, (Guid Membership, Guid User) Admin, (Guid Id, Guid User, string Address) Sam, byte[] OwnersPass, byte[] AdminsPass)> SetUpAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var sam = await SupportGrantTests.ListedAsync(cluster, "Sam", Cancel);
        return (
            alpha,
            admin,
            sam,
            await SupportGrantTests.PassAsync(cluster, alpha.User, alpha.Team, Cancel),
            await SupportGrantTests.PassAsync(cluster, admin.User, alpha.Team, Cancel)
        );
    }

    [Fact]
    public async Task TwoGrantsOfOneAccountOneGrantsAndOneIsRefused()
    {
        var (alpha, _, sam, ownersPass, adminsPass) = await SetUpAsync();

        Task<SignInStep<SupportGranted>> first;
        Task<SignInStep<SupportGranted>> second;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, "select from account.user_account where id = @id for update", ("id", sam.User)))
        {
            first = GrantAsync(ownersPass, sam.Id);
            second = GrantAsync(adminsPass, sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        var ended = await Task.WhenAll(first, second).WaitAsync(Ends, Cancel);
        Assert.Single(ended, each => each is SignInStep<SupportGranted>.Done);
        Assert.Single(ended, each => each is SignInStep<SupportGranted>.Refused);
        Assert.Equal(1L, await LiveAsync(sam.User, alpha.Team));
    }

    [Fact]
    public async Task AGrantFirstIsEndedByTheRemovalFromTheListThatWaited()
    {
        var (alpha, _, sam, ownersPass, _) = await SetUpAsync();

        Task<SignInStep<SupportGranted>> granting;
        Task<SupportRemoval> removing;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, TeamsLock, ("team", alpha.Team)))
        {
            granting = GrantAsync(ownersPass, sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            removing = TakeOffAsync(sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<SignInStep<SupportGranted>.Done>(await granting.WaitAsync(Ends, Cancel));
        Assert.Equal(1, Assert.IsType<SupportRemoval.Removed>(await removing.WaitAsync(Ends, Cancel)).Memberships);
        Assert.Equal(0L, await LiveAsync(sam.User, alpha.Team));
    }

    [Fact]
    public async Task AGrantAfterTheRemovalFromTheListIsRefused()
    {
        var (alpha, _, sam, ownersPass, _) = await SetUpAsync();
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(await SupportGrantTests.PassAsync(cluster, bravo.User, bravo.Team, Cancel), sam.Id));

        Task<SupportRemoval> removing;
        Task<SignInStep<SupportGranted>> granting;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, TeamsLock, ("team", bravo.Team)))
        {
            removing = TakeOffAsync(sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            granting = GrantAsync(ownersPass, sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.Equal(1, Assert.IsType<SupportRemoval.Removed>(await removing.WaitAsync(Ends, Cancel)).Memberships);
        Assert.IsType<SignInStep<SupportGranted>.Refused>(await granting.WaitAsync(Ends, Cancel));
        Assert.Equal(0L, await LiveAsync(sam.User, alpha.Team));
        Assert.Equal(0L, await LiveAsync(sam.User, bravo.Team));
    }

    [Fact]
    public async Task TheSupportAccountsDeletionThatWaitedDeletesTheGrant()
    {
        var (alpha, _, sam, ownersPass, _) = await SetUpAsync();
        var samsPass = await SupportGrantTests.PassAsync(cluster, sam.User, null, Cancel);

        Task<SignInStep<SupportGranted>> granting;
        Task<SignInStep<AccountDeletion>> deleting;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, TeamsLock, ("team", alpha.Team)))
        {
            granting = GrantAsync(ownersPass, sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            deleting = DeleteAsync(samsPass, sam.Address);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<SignInStep<SupportGranted>.Done>(await granting.WaitAsync(Ends, Cancel));
        Assert.IsType<SignInStep<AccountDeletion>.Done>(await deleting.WaitAsync(Ends, Cancel));
        Assert.Equal(0L, await Look<long>("select count(*) from account.user_account where id = @user", ("user", sam.User)));
        Assert.Equal(0L, await Look<long>("select count(*) from team.membership where user_id = @user", ("user", sam.User)));
    }

    private async Task<SignInStep<AccountDeletion>> DeleteAsync(byte[] pass, string address)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).DeleteAccountAsync(pass, address, Cancel);
    }

    [Fact]
    public async Task AnActorDemotedWhileTheGrantWaitsIsRefused()
    {
        var (alpha, admin, sam, ownersPass, adminsPass) = await SetUpAsync();

        Task<SignInStep<RoleChanged>> demoting;
        Task<SignInStep<SupportGranted>> granting;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, TeamsLock, ("team", alpha.Team)))
        {
            demoting = ChangeRoleAsync(ownersPass, admin.Membership, "viewer");
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            granting = GrantAsync(adminsPass, sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<SignInStep<RoleChanged>.Done>(await demoting.WaitAsync(Ends, Cancel));
        await Assert.ThrowsAsync<RoleRefused>(() => granting.WaitAsync(Ends, Cancel));
        Assert.Equal(0L, await LiveAsync(sam.User, alpha.Team));
    }

    private async Task<SignInStep<RoleChanged>> ChangeRoleAsync(byte[] pass, Guid membership, string role)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).ChangeRoleAsync(Permissions.MembersRole, pass, membership, role, Cancel);
    }

    [Fact]
    public async Task AnActorRemovedWhileTheGrantWaitsIsRefused()
    {
        var (alpha, admin, sam, ownersPass, adminsPass) = await SetUpAsync();

        Task<SignInStep<MemberRemoved>> removing;
        Task<SignInStep<SupportGranted>> granting;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, TeamsLock, ("team", alpha.Team)))
        {
            removing = RemoveAsync(ownersPass, admin.Membership);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            granting = GrantAsync(adminsPass, sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<SignInStep<MemberRemoved>.Done>(await removing.WaitAsync(Ends, Cancel));
        Assert.IsType<SignInStep<SupportGranted>.Refused>(await granting.WaitAsync(Ends, Cancel));
        Assert.Equal(0L, await LiveAsync(sam.User, alpha.Team));
    }

    private async Task<SignInStep<MemberRemoved>> RemoveAsync(byte[] pass, Guid membership)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).RemoveMemberAsync(Permissions.MembersRemove, pass, membership, Cancel);
    }

    [Fact]
    public async Task ThePickOfTheTeamWaitsForTheGrantAndThenFindsIt()
    {
        var (alpha, _, sam, ownersPass, _) = await SetUpAsync();
        var samsPass = await SupportGrantTests.PassAsync(cluster, sam.User, null, Cancel);
        Assert.IsType<SignInStep<PassOfTeam>.Refused>(await PickAsync(samsPass, alpha.Team));

        Task<SignInStep<SupportGranted>> granting;
        Task<SignInStep<PassOfTeam>> picking;
        await using (var held = await RecoveryLockTests.Held.BeginAsync(cluster, TeamsLock, ("team", alpha.Team)))
        {
            granting = GrantAsync(ownersPass, sam.Id);
            await RecoveryLockTests.WaitingAsync(cluster, 1);
            picking = PickAsync(samsPass, alpha.Team);
            await RecoveryLockTests.WaitingAsync(cluster, 2);
        }

        Assert.IsType<SignInStep<SupportGranted>.Done>(await granting.WaitAsync(Ends, Cancel));
        Assert.IsType<SignInStep<PassOfTeam>.Done>(await picking.WaitAsync(Ends, Cancel));
    }

    private async Task<SignInStep<PassOfTeam>> PickAsync(byte[] pass, Guid team)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).PickTeamAsync(pass, team, World.MadeUp(), Cancel);
    }
}
