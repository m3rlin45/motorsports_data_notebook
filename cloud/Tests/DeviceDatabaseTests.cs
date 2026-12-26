using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class DeviceDatabaseTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private const string Session = "https://storage.googleapis.com/upload/storage/v1/b/test/o?uploadType=resumable&upload_id=offline";
    private static string Digest(char digit) => new(digit, 64);

    private async Task<(Guid Id, byte[] Hash)> LinkAsync(Guid team, Guid membership, byte[]? hash = null)
    {
        var token = hash ?? World.MadeUp();
        var id = Guid.CreateVersion7();
        await World.AsSignInAsync(cluster, connection => connection.RunAsync(
            "insert into team.device (team_id, id, membership_id, token_hash, name) values (@team, @id, @member, @hash, 'Test helper')",
            Cancel, ("team", team), ("id", id), ("member", membership), ("hash", token)), Cancel);
        return (id, token);
    }

    private static Task<DeviceTransfer?> Reserve(DeviceDatabase device, (Guid Id, byte[] Hash) grant, char digest, int bytes = 10, int quota = 100) =>
        device.ReserveAsync(grant.Hash, grant.Id, Digest(digest), bytes, "test.xrk", 123, quota, Cancel);

    private async Task HandAsync(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    [Fact]
    public async Task DeviceResumesOnlyItsOwnTransferAndDeduplicatesAfterItsOwnStore()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var other = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var a = await LinkAsync(team.Team, team.Membership);
        var b = await LinkAsync(team.Team, team.Membership);
        var c = await LinkAsync(other.Team, other.Membership);

        await using var main = cluster.Service(TestCluster.Logins.Server);
        var device = new DeviceDatabase(main);
        Assert.Equal(new DeviceGrant(a.Id, team.Team, "alpha"), await device.ContactAsync(a.Hash, Cancel));
        Assert.Null(await device.ContactAsync(World.MadeUp(), Cancel));
        Assert.Null(await device.ReserveAsync(a.Hash, b.Id, Digest('a'), 10, "test.xrk", 123, 100, Cancel));

        var first = Assert.IsType<DeviceTransfer>(await Reserve(device, a, 'a'));
        Assert.Equal("uploading", first.Status);
        Assert.Null(first.SessionUrl);
        var opened = Assert.IsType<DeviceTransfer>(await device.AttachAsync(a.Hash, a.Id, first.Id, Session, Cancel));
        Assert.Equal(Session, opened.SessionUrl);
        Assert.Equal(opened, await Reserve(device, a, 'a'));
        Assert.Equal(opened, await device.AttachAsync(a.Hash, a.Id, first.Id, Session + "-other", Cancel));
        foreach (var grant in new[] { b, c })
        {
            Assert.Equal("conflict", (await device.ReadAsync(grant.Hash, grant.Id, first.Id, Cancel))?.Status);
            Assert.Equal("conflict", (await device.AttachAsync(grant.Hash, grant.Id, first.Id, Session, Cancel))?.Status);
            Assert.Equal("conflict", (await device.StoreAsync(grant.Hash, grant.Id, first.Id, Cancel))?.Status);
        }

        var browser = new TeamDatabase(main);
        var pending = await browser.InRequestAsync(team.Hash, Permissions.UploadInit, request => UploadCatalog.ReserveAsync(request, Digest('a'), 10, "web.xrk", 321, 100), Cancel);
        Assert.Equal("reserved", Assert.IsType<Entry<UploadReservation>.Admitted>(pending).Answer.Status);
        var saved = Assert.IsType<DeviceTransfer>(await device.StoreAsync(a.Hash, a.Id, first.Id, Cancel));
        var web = await browser.InRequestAsync(team.Hash, Permissions.UploadInit, request => UploadCatalog.ReserveAsync(request, Digest('a'), 10, "web.xrk", 321, 100), Cancel);
        Assert.Equal("exists", Assert.IsType<Entry<UploadReservation>.Admitted>(web).Answer.Status);
        Assert.Equal("stored", saved.Status);
        Assert.Equal(first.Id, saved.Id);
        Assert.Null(saved.SessionUrl);
        Assert.Equal(saved, await Reserve(device, a, 'a'));
        Assert.Equal(saved, await device.StoreAsync(a.Hash, a.Id, first.Id, Cancel));

        var duplicate = Assert.IsType<DeviceTransfer>(await Reserve(device, b, 'a'));
        Assert.Equal("uploading", duplicate.Status);
        Assert.NotEqual(first.Id, duplicate.Id);
        Assert.Null(duplicate.SessionUrl);
        await device.AttachAsync(b.Hash, b.Id, duplicate.Id, Session + "-duplicate", Cancel);
        var second = Assert.IsType<DeviceTransfer>(await device.StoreAsync(b.Hash, b.Id, duplicate.Id, Cancel));
        Assert.Equal("stored", second.Status);
        Assert.Equal(duplicate.Id, second.Id);
        Assert.Equal(1L, await Look<long>("select count(*) from team.raw_file where team_id = @team and state = 'stored'", ("team", team.Team)));
        Assert.Equal(a.Id, await Look<Guid>("select device_id from team.raw_file where team_id = @team and state = 'stored'", ("team", team.Team)));
        var foreign = Assert.IsType<DeviceTransfer>(await Reserve(device, c, 'a'));
        Assert.Equal("uploading", foreign.Status);
        Assert.Equal(other.Team, foreign.TeamId);

        // A duplicate pairing digest in another team cannot move the original device.
        await LinkAsync(other.Team, other.Membership, a.Hash);
        Assert.Null(await device.ContactAsync(a.Hash, Cancel));
        Assert.Equal(saved, await device.ReadAsync(a.Hash, a.Id, first.Id, Cancel));
    }

    [Fact]
    public async Task BrowserAndDeviceShareTheAnchorLockAndQuota()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var grant = await LinkAsync(team.Team, team.Membership);
        await using var main = cluster.Service(TestCluster.Logins.Server);
        var device = new DeviceDatabase(main);
        var browser = new TeamDatabase(main);
        var desktop = Reserve(device, grant, 'a', 60);
        var web = browser.InRequestAsync(team.Hash, Permissions.UploadInit, request => UploadCatalog.ReserveAsync(request, Digest('b'), 60, "web.xrk", 321, 100), Cancel);
        await Task.WhenAll(desktop, web);
        var desktopStatus = Assert.IsType<DeviceTransfer>(await desktop).Status;
        var webStatus = Assert.IsType<Entry<UploadReservation>.Admitted>(await web).Answer.Status;
        Assert.True((desktopStatus, webStatus) is ("uploading", "quota") or ("quota", "reserved"));
    }

    [Fact]
    public async Task ExpiredOrRevokedCapabilitiesAreCancelledInRetryableBatches()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var grant = await LinkAsync(team.Team, team.Membership);
        var active = await LinkAsync(team.Team, team.Membership);
        await using var server = cluster.Service(TestCluster.Logins.Server);
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: 1);
        var device = new DeviceDatabase(server);
        var cleaner = new SystemDatabase(jobs);
        var old = Assert.IsType<DeviceTransfer>(await Reserve(device, grant, 'a', 60));
        await device.AttachAsync(grant.Hash, grant.Id, old.Id, Session, Cancel);
        Assert.Empty(await cleaner.DeviceCancellationsAsync(Cancel));
        await HandAsync("update team.device_upload set created_at = now() - interval '25 hours', expires_at = now() - interval '1 hour' where id = @id", ("id", old.Id));
        Assert.Equal("conflict", (await device.StoreAsync(grant.Hash, grant.Id, old.Id, Cancel))?.Status);
        Assert.Equal("quota", (await Reserve(device, grant, 'a', 60))?.Status);
        var replacement = Assert.IsType<DeviceTransfer>(await Reserve(device, grant, 'a', 60, 120));
        Assert.NotEqual(old.Id, replacement.Id);
        await device.AttachAsync(grant.Hash, grant.Id, replacement.Id, Session + "-new", Cancel);
        var oldCancellation = Assert.Single(await cleaner.DeviceCancellationsAsync(Cancel));
        Assert.Equal(new DeviceCancellation(team.Team, old.Id, Session), oldCancellation);
        Assert.Equal(oldCancellation, Assert.Single(await cleaner.DeviceCancellationsAsync(Cancel)));
        Assert.True(await cleaner.FinishDeviceCancellationAsync(oldCancellation, Cancel, DateTime.UtcNow.AddDays(16)));
        Assert.Empty(await cleaner.DeviceCancellationsAsync(Cancel));
        Assert.Equal(1L, await Look<long>(
            "select count(*) from team.device_upload where id = @id and state = 'closed' and session_url is null", ("id", old.Id)));
        await HandAsync("update team.device_upload set retain_until = now() - interval '1 second' where id = @id", ("id", old.Id));
        var due = Assert.Single(await cleaner.DeviceCancellationsAsync(Cancel));
        Assert.Null(due.SessionUrl);
        Assert.False(await cleaner.FinishDeviceCancellationAsync(oldCancellation, Cancel));
        Assert.True(await cleaner.FinishDeviceCancellationAsync(due, Cancel));
        Assert.Equal(0L, await Look<long>("select count(*) from team.device_upload where id = @id", ("id", old.Id)));
        Assert.False(await cleaner.FinishDeviceCancellationAsync(oldCancellation, Cancel));

        await HandAsync("update team.device set revoked_at = now() where team_id = @team and id = @id", ("team", team.Team), ("id", grant.Id));
        Assert.Null(await device.ContactAsync(grant.Hash, Cancel));
        Assert.Null(await device.StoreAsync(grant.Hash, grant.Id, replacement.Id, Cancel));
        Assert.Equal("quota", (await Reserve(device, active, 'b', 60))?.Status);
        Assert.True(await cleaner.FinishDeviceCancellationAsync(Assert.Single(await cleaner.DeviceCancellationsAsync(Cancel)), Cancel));
        Assert.Equal("uploading", (await Reserve(device, active, 'b', 60))?.Status);
    }

    [Fact]
    public async Task MembershipRemovalAndAccountDeletionEndTheLinkedDevices()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var first = await World.AddMemberAsync(cluster, team, "first", "engineer", Cancel);
        var second = await World.AddMemberAsync(cluster, team, "second", "engineer", Cancel);
        var a = await LinkAsync(team.Team, first.Membership);
        var b = await LinkAsync(team.Team, second.Membership);
        var keeper = await LinkAsync(team.Team, team.Membership);
        await using var server = cluster.Service(TestCluster.Logins.Server);
        var device = new DeviceDatabase(server);
        var upload = Assert.IsType<DeviceTransfer>(await Reserve(device, a, 'a'));
        await device.AttachAsync(a.Hash, a.Id, upload.Id, Session, Cancel);

        var ownerPass = World.MadeUp();
        var accountPass = World.MadeUp();
        await HandAsync("insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@owner, @team, @pass, now() + interval '5 minutes')",
            ("owner", team.User), ("team", team.Team), ("pass", ownerPass));
        await HandAsync("insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @pass, now() + interval '5 minutes')",
            ("user", second.User), ("pass", accountPass));
        await using var signin = cluster.Service(TestCluster.Logins.SignIn);
        var identity = new SignInDatabase(signin);
        Assert.IsType<SignInStep<MemberRemoved>.Done>(await identity.RemoveMemberAsync(Permissions.MembersRemove, ownerPass, first.Membership, Cancel));
        Assert.Null(await device.ContactAsync(a.Hash, Cancel));
        Assert.Null(await device.StoreAsync(a.Hash, a.Id, upload.Id, Cancel));

        await World.JoinAsync(cluster, team.Team, first.User, "returning", "engineer", Cancel);
        Assert.Null(await device.ContactAsync(a.Hash, Cancel));
        var address = await Look<string>("select email from account.user_account where id = @user", ("user", second.User));
        Assert.True(Assert.IsType<SignInStep<AccountDeletion>.Done>(await identity.DeleteAccountAsync(accountPass, address, Cancel)).Made.Deleted);
        Assert.Null(await device.ContactAsync(b.Hash, Cancel));
        Assert.NotNull(await device.ContactAsync(keeper.Hash, Cancel));
        Assert.Equal(0L, await Look<long>("select count(*) from team.device where id in (@a, @b)", ("a", a.Id), ("b", b.Id)));

        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: 1);
        var cleanup = new SystemDatabase(jobs);
        Assert.Equal(upload.Id, Assert.Single(await cleanup.DeviceCancellationsAsync(Cancel)).Id);
    }

    [Fact]
    public async Task DowngradeAndRescopingRevokeTheGrantRatherThanRevivingItLater()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var engineer = await World.AddMemberAsync(cluster, team, "Engineer", "engineer", Cancel);
        var first = await LinkAsync(team.Team, engineer.Membership);
        await using var server = cluster.Service(TestCluster.Logins.Server);
        var device = new DeviceDatabase(server);
        Assert.NotNull(await device.ContactAsync(first.Hash, Cancel));
        await World.AsSignInAsync(cluster, connection => connection.RunAsync(
            "update team.membership set role = 'driver' where team_id = @team and id = @id",
            Cancel, ("team", team.Team), ("id", engineer.Membership)), Cancel);
        await World.AsSignInAsync(cluster, connection => connection.RunAsync(
            "update team.membership set role = 'engineer' where team_id = @team and id = @id",
            Cancel, ("team", team.Team), ("id", engineer.Membership)), Cancel);
        Assert.Null(await device.ContactAsync(first.Hash, Cancel));

        var second = await LinkAsync(team.Team, engineer.Membership);
        await World.AsSignInAsync(cluster, connection => connection.RunAsync(
            "update team.membership set scoped = true where team_id = @team and id = @id",
            Cancel, ("team", team.Team), ("id", engineer.Membership)), Cancel);
        await World.AsSignInAsync(cluster, connection => connection.RunAsync(
            "update team.membership set scoped = false where team_id = @team and id = @id",
            Cancel, ("team", team.Team), ("id", engineer.Membership)), Cancel);
        Assert.Null(await device.ContactAsync(second.Hash, Cancel));
    }

    [Fact]
    public async Task DeviceRoleHasNoTableGrantsAndExpiredDeviceCannotBeRevivedByContact()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var grant = await LinkAsync(team.Team, team.Membership);
        await using var server = cluster.Service(TestCluster.Logins.Server);
        var device = new DeviceDatabase(server);
        await HandAsync("update team.device set last_seen_at = now() - interval '181 days' where id = @id", ("id", grant.Id));
        Assert.Null(await device.ContactAsync(grant.Hash, Cancel));
        Assert.Null(await Reserve(device, grant, 'a'));
        Assert.True(await Look<bool>("select last_seen_at < now() - interval '180 days' from team.device where id = @id", ("id", grant.Id)));
        Assert.False(await Look<bool>("""
            select exists (select from information_schema.column_privileges
                where grantee = 'device_role' and table_schema in ('team','account','operator'))
            """));
        Assert.False(await Look<bool>("select has_table_privilege('team_role', 'team.device', 'select,insert,update,delete')"));
        Assert.False(await Look<bool>("select has_column_privilege('team_role', 'team.device', 'token_hash', 'select')"));
        Assert.False(await Look<bool>("select has_column_privilege('team_role', 'team.device_upload', 'session_url', 'select')"));
        Assert.False(await Look<bool>("select has_function_privilege('device_role', 'guard.device_cancel_candidates()', 'execute')"));
    }

    [Fact]
    public async Task DeletedOriginalSurvivesCancellationAndRescansUntilPurge()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var a = await LinkAsync(team.Team, team.Membership);
        var b = await LinkAsync(team.Team, team.Membership);
        await using var main = cluster.Service(TestCluster.Logins.Server);
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: 1);
        var cleanup = new SystemDatabase(jobs);
        var device = new DeviceDatabase(main);
        var first = Assert.IsType<DeviceTransfer>(await Reserve(device, a, 'a'));
        await device.AttachAsync(a.Hash, a.Id, first.Id, Session, Cancel);
        Assert.Equal("stored", (await device.StoreAsync(a.Hash, a.Id, first.Id, Cancel))?.Status);
        var racing = Assert.IsType<DeviceTransfer>(await Reserve(device, b, 'a'));
        await device.AttachAsync(b.Hash, b.Id, racing.Id, Session, Cancel);
        Task<RawCleanupResult> Sweep(bool aged) =>
            cleanup.DeleteRawIfOrphanedAsync(team.Team, Digest('a'), aged, _ => Task.FromResult(true), Cancel);
        Assert.Equal(RawCleanupResult.Retained, await Sweep(true));
        var file = Assert.Single(await cleanup.RawStoredBatchAsync(1, Cancel));
        Assert.True(await cleanup.RawStoredStillPresentAsync(file, Cancel));
        await cleanup.SaveRawStoredCursorAsync(file, Cancel);
        await cleanup.SaveRawObjectCursorAsync("next", Cancel);
        Assert.Empty(await cleanup.RawStoredBatchAsync(1, Cancel));
        await cleanup.SaveRawStoredCursorAsync(null, Cancel);
        Assert.Equal("next", await cleanup.RawObjectCursorAsync(Cancel));
        Assert.Equal(file, Assert.Single(await cleanup.RawStoredBatchAsync(1, Cancel)));

        await HandAsync("update team.raw_file set deleted_at=now() - interval '13 days', created_at=now()-interval '15 days', expires_at=now()-interval '14 days', stored_at=now()-interval '15 days'");
        Assert.False(await cleanup.RawStoredStillPresentAsync(file, Cancel));
        Assert.Equal("suppressed", (await device.StoreAsync(b.Hash, b.Id, racing.Id, Cancel))?.Status);
        Assert.Equal("suppressed", (await Reserve(device, a, 'a'))?.Status);
        Assert.Equal("quota", (await Reserve(device, a, 'c', quota: 20))?.Status);
        Assert.Empty(await cleanup.DeviceCancellationsAsync(Cancel));
        Assert.Equal(0, await cleanup.PurgeExpiredFilesAsync(Cancel));
        Assert.Equal(RawCleanupResult.Retained, await Sweep(true));

        await HandAsync("update team.raw_file set deleted_at=now()-interval '14 days'");
        Assert.Equal(1, await cleanup.PurgeExpiredFilesAsync(Cancel));
        Assert.Equal(0, await cleanup.PurgeExpiredFilesAsync(Cancel));
        Assert.Equal("suppressed", (await Reserve(device, a, 'a'))?.Status);
        Assert.Equal("quota", (await Reserve(device, a, 'c', quota: 10))?.Status);
        var retired = Assert.Single(await cleanup.DeviceCancellationsAsync(Cancel));
        Assert.True(await cleanup.FinishDeviceCancellationAsync(retired, Cancel));
        Assert.Equal("uploading", (await Reserve(device, a, 'c', quota: 10))?.Status);
        Assert.Equal(0L, await Look<long>("select count(*) from team.device_upload where sha256=@hash", ("hash", Digest('a'))));
        Assert.Equal(RawCleanupResult.Deleted, await cleanup.DeleteRawIfOrphanedAsync(team.Team, Digest('a'), false, async _ =>
        {
            // A second connection must not be able to reserve the same bytes during the provider call.
            Assert.False(await Look<bool>("select exists (select from team.team where team_id = @team for no key update skip locked)",
                ("team", team.Team)));
            return true;
        }, Cancel));
        Assert.Equal(RawCleanupResult.Retained, await cleanup.DeleteRawIfOrphanedAsync(team.Team, Digest('c'), true,
            _ => throw new InvalidOperationException("A live device transfer must be retained."), Cancel));
    }
}
