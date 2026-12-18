using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// Support let in by a team (#434 B9) against the steps that run beside it, with real concurrency:
/// two grants of one account; a grant and the person's removal from the list, both orders; a grant
/// and the support account's deletion; a grant and the actor demoted or removed; a grant and the
/// support account's pick of the team. Each takes the support account first, so each pair runs in
/// a line and none waits on the other in a circle.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SupportLockTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>How long a transaction let go may take to end: far beyond the database's wait for a deadlock (a second).</summary>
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

    /// <summary>The account's support memberships of the team that are live.</summary>
    private Task<long> LiveAsync(Guid user, Guid team) =>
        Look<long>(
            "select count(*) from team.membership where user_id = @user and team_id = @team and ends_at > now()",
            ("user", user),
            ("team", team)
        );

    /// <summary>A team with an admin, a person on the support list, and the owner's and the admin's team passes.</summary>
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

    /// <summary>
    /// The owner and an admin let one person in at once: both wait on the support account, which
    /// the test holds; once it is let go one grants and the other finds the membership live and is
    /// refused, with no deadlock.
    /// </summary>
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

    /// <summary>
    /// The grant first: it holds the support account and waits on the team's lock, which the test
    /// holds; the removal from the list waits on the account. Once let go the grant is made, and
    /// the removal, after it, ends it: no live membership of a person off the list is left.
    /// </summary>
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

    /// <summary>
    /// The removal from the list first: it holds the support account and the list's row and waits
    /// on the lock of a team where the person is let in already, which the test holds; a grant in
    /// another team waits on the account. Once let go the removal ends the first, and the grant,
    /// after it, finds the person off the list and is refused.
    /// </summary>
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

    /// <summary>
    /// The grant first, waiting on the team's lock with the support account held; the account's
    /// deletion waits on the account. Once let go the grant is made, and the deletion, after it,
    /// reads that membership with the rest and deletes it with the account.
    /// </summary>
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

    /// <summary>
    /// The owner demotes the admin while the admin lets support in: both wait on the team's lock,
    /// the demotion first. Once let go the demotion is made, and the grant, after it, reads the
    /// admin's role as it is now, a viewer's, and is refused.
    /// </summary>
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
        Assert.IsType<SignInStep<SupportGranted>.Refused>(await granting.WaitAsync(Ends, Cancel));
        Assert.Equal(0L, await LiveAsync(sam.User, alpha.Team));
    }

    private async Task<SignInStep<RoleChanged>> ChangeRoleAsync(byte[] pass, Guid membership, string role)
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).ChangeRoleAsync(pass, membership, role, Cancel);
    }

    /// <summary>
    /// The owner removes the admin while the admin lets support in: the removal holds the admin's
    /// account and waits on the team's lock; the grant waits on that account. Once let go the
    /// removal is made, and the grant, after it, finds the admin's pass gone and is refused.
    /// </summary>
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
        return await new SignInDatabase(database).RemoveMemberAsync(pass, membership, Cancel);
    }

    /// <summary>
    /// The support account picks the team while the grant runs: the grant holds the account and
    /// waits on the team's lock, which the test holds; the pick shares the account and waits. Once
    /// let go the grant is made, and the pick, after it, finds the membership. A pick before any
    /// grant finds none.
    /// </summary>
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
