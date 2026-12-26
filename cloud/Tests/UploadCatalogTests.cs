using InfernoCloud.Data;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class UploadCatalogTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Hash(char character) => new(character, 64);

    // Any member may ask, so what refuses here is the catalog's own.
    private async Task<T> InRequest<T>(byte[] hash, Func<TeamRequest, Task<T>> work, bool client = false, Permission? asks = null)
    {
        await using var database = cluster.Service(TestCluster.Logins.Server);
        return Assert.IsType<Entry<T>.Admitted>(await new TeamDatabase(database).InRequestAsync(hash, asks ?? Permissions.SessionRead, work, Cancel, client)).Answer;
    }

    private async Task ForbiddenAsync(byte[] hash, Permission asks, bool client = false)
    {
        await using var database = cluster.Service(TestCluster.Logins.Server);
        Assert.IsType<Entry<None>.Forbidden>(await new TeamDatabase(database).InRequestAsync(hash, asks, _ => Task.FromResult(None.Value), Cancel, client));
    }

    private Task<UploadReservation> Reserve(byte[] hash, char content, long size, long quota, string name = "one.xrk") =>
        InRequest(hash, request => UploadCatalog.ReserveAsync(request, Hash(content), size, name, 321, quota));

    [Fact]
    public async Task SameHashIsRetriedByTheUploaderAndDeduplicatedWithinOneTeamWhenStored()
    {
        await World.DeployAsync(cluster, Cancel);
        var a = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var member = await World.AddMemberAsync(cluster, a, "Driver", "driver", Cancel);
        var memberHash = await World.SignInAsync(cluster, a.Team, member.User, Cancel);
        var reservation = await Reserve(a.Hash, 'a', 60, 100);
        Assert.Equal("reserved", reservation.Status);
        var raw = Assert.IsType<RawUpload>(reservation.Upload);
        Assert.Equal((a.Person, 60L, "one.xrk", 321L, "uploading"), (raw.Person, raw.Size, raw.Name, raw.ModifiedMs!.Value, raw.State));
        Assert.Equal(TimeSpan.FromHours(24), raw.ExpiresAt - raw.CreatedAt);

        var retry = await Reserve(a.Hash, 'a', 60, 100, "renamed.xrk");
        Assert.Equal(raw, retry.Upload);
        Assert.Equal("quota", (await Reserve(memberHash, 'a', 60, 100)).Status);
        var otherPending = Assert.IsType<RawUpload>((await Reserve(memberHash, 'a', 60, 120)).Upload);
        Assert.NotEqual(raw.Id, otherPending.Id);
        Assert.Null(otherPending.SessionUrl);
        Assert.Null(await InRequest(memberHash, request => UploadCatalog.ReadAsync(request, raw.Id)));
        Assert.Null(await InRequest(memberHash, request => UploadCatalog.AttachSessionAsync(request, raw.Id, "https://example.test/wrong")));
        Assert.Null(await InRequest(memberHash, request => UploadCatalog.MarkStoredAsync(request, raw.Id)));

        var opened = await InRequest(a.Hash, request => UploadCatalog.AttachSessionAsync(request, raw.Id, "https://example.test/first"));
        Assert.Equal("https://example.test/first", opened?.SessionUrl);
        Assert.Equal(opened, await InRequest(a.Hash, request => UploadCatalog.AttachSessionAsync(request, raw.Id, "https://example.test/second")));
        Assert.Equal(opened, (await Reserve(a.Hash, 'a', 60, 100)).Upload);

        var stored = Assert.IsType<RawUpload>(await InRequest(a.Hash, request => UploadCatalog.MarkStoredAsync(request, raw.Id)));
        Assert.Equal("stored", stored.State);
        Assert.NotNull(stored.StoredAt);
        Assert.Null(stored.SessionUrl);
        Assert.Equal(stored, await InRequest(a.Hash, request => UploadCatalog.MarkStoredAsync(request, raw.Id)));

        Assert.Null(await InRequest(memberHash, request => UploadCatalog.MarkStoredAsync(request, otherPending.Id)));
        Assert.Equal("reserved", (await Reserve(memberHash, 'c', 40, 100)).Status);
        var duplicate = await Reserve(memberHash, 'a', 60, 100);
        Assert.Equal("exists", duplicate.Status);
        Assert.Equal(stored, duplicate.Upload);
        Assert.Equal("conflict", (await Reserve(memberHash, 'a', 61, 100)).Status);
        Assert.Equal("quota", (await Reserve(a.Hash, 'b', 1, 100)).Status);

        Assert.Null(await InRequest(b.Hash, request => UploadCatalog.ReadAsync(request, raw.Id)));
        var other = await Reserve(b.Hash, 'a', 60, 100);
        Assert.Equal("reserved", other.Status);
        Assert.NotEqual(raw.Id, other.Upload?.Id);
    }

    [Fact]
    public async Task ConcurrentDifferentHashesCannotReserveMoreThanTheTeamQuota()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var answers = await Task.WhenAll(Reserve(team.Hash, 'a', 60, 100), Reserve(team.Hash, 'b', 60, 100));
        Assert.Single(answers, answer => answer.Status == "reserved");
        Assert.Single(answers, answer => answer.Status == "quota");
    }

    [Fact]
    public async Task ConcurrentSameHashReusesOneReservation()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var answers = await Task.WhenAll(Reserve(team.Hash, 'a', 80, 100), Reserve(team.Hash, 'a', 80, 100));
        Assert.All(answers, answer => Assert.Equal("reserved", answer.Status));
        Assert.Equal(answers[0].Upload, answers[1].Upload);
        Assert.Equal("quota", (await Reserve(team.Hash, 'b', 21, 100)).Status);
    }

    [Fact]
    public async Task ExpiredSessionsStillCountAndCannotBeResumedOrCommitted()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var first = Assert.IsType<RawUpload>((await Reserve(team.Hash, 'a', 80, 100)).Upload);
        await InRequest(team.Hash, request => UploadCatalog.AttachSessionAsync(request, first.Id, "https://example.test/expired"));
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                "update team.raw_file set created_at = now() - interval '25 hours', expires_at = now() - interval '1 hour' where team_id = @team and id = @id",
                Cancel, ("team", team.Team), ("id", first.Id));
        }

        Assert.Null(await InRequest(team.Hash, request => UploadCatalog.ReadAsync(request, first.Id)));
        Assert.Null(await InRequest(team.Hash, request => UploadCatalog.AttachSessionAsync(request, first.Id, "https://example.test/new")));
        Assert.Null(await InRequest(team.Hash, request => UploadCatalog.MarkStoredAsync(request, first.Id)));
        Assert.Equal("reserved", (await Reserve(team.Hash, 'b', 10, 100)).Status);
        Assert.Equal("quota", (await Reserve(team.Hash, 'a', 80, 100)).Status);
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: 1);
        var cleaner = new SystemDatabase(jobs);
        Assert.True(await cleaner.FinishDeviceCancellationAsync(Assert.Single(await cleaner.DeviceCancellationsAsync(Cancel)), Cancel));
        var retry = Assert.IsType<RawUpload>((await Reserve(team.Hash, 'a', 80, 100)).Upload);
        Assert.NotEqual(first.Id, retry.Id);
        Assert.Null(retry.SessionUrl);
    }

    [Fact]
    public async Task AClientNeitherPurgesNorReimportsAndTheDatabaseHoldsOneThatOnlyReads()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var client = await World.SignInAsync(cluster, team.Team, team.User, Cancel, "cli");
        var reader = await World.SignInAsync(cluster, team.Team, team.User, Cancel, "cli", readOnly: true);
        var raw = Assert.IsType<RawUpload>((await Reserve(team.Hash, 'a', 80, 100)).Upload);
        await InRequest(team.Hash, request => UploadCatalog.MarkStoredAsync(request, raw.Id));
        Task<T> As<T>(byte[] hash, Func<TeamRequest, Task<T>> work) => InRequest(hash, work, client: true);

        // No route says here that it changes anything, so it is the database that refuses.
        foreach (var action in new[] { "delete", "restore", "retry" })
        {
            Assert.True((await Assert.ThrowsAsync<DatabaseException>(() => As(reader, request => UploadCatalog.ChangeFileAsync(request, raw.Id, action)))).IsReadOnly);
        }

        Assert.Single((await As(reader, request => UploadCatalog.ListAsync(request, null)))!.Files);
        Assert.Equal("ok", await As(client, request => UploadCatalog.ChangeFileAsync(request, raw.Id, "delete")));
        await ForbiddenAsync(client, Permissions.FilesPurge, client: true);
        Assert.Equal("ok", await InRequest(team.Hash, request => UploadCatalog.ChangeFileAsync(request, raw.Id, "purge")));
        Task<string> Again(bool reimport) =>
            As(client, async request => (await UploadCatalog.ReserveAsync(request, Hash('a'), 80, "one.xrk", 321, 100, reimport)).Status);
        Assert.Equal(("purged", "forbidden"), (await Again(false), await Again(true)));
    }

    // Tables whose rows the policies hide from a client without an error: each closed would change an answer here.
    [Fact]
    public async Task AClientsListingQuotaAndCommitReachTheRowsAPagesDo()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.PlantRawFileAsync(cluster, team, Cancel);
        var client = await World.SignInAsync(cluster, team.Team, team.User, Cancel, "cli");
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync("update team.raw_file set state = 'stored', stored_at = now(); update team.recording_source set venue = 'Suzuka'", Cancel);

        var listed = Assert.Single((await InRequest(client, request => UploadCatalog.ListAsync(request, null), client: true))!.Files);
        Assert.Equal((1000L, "Suzuka"), (listed.DurationMs, listed.Venue));
        Assert.Equal(listed, Assert.Single((await InRequest(team.Hash, request => UploadCatalog.ListAsync(request, null)))!.Files));

        // The stored file's 512 bytes.
        Task<UploadReservation> Asked(char content, long quota) =>
            InRequest(client, request => UploadCatalog.ReserveAsync(request, Hash(content), 1, "two.xrk", 321, quota), client: true);
        Assert.Equal(("quota", "reserved", "purged"), ((await Asked('b', 512)).Status, (await Asked('b', 513)).Status, (await Asked('d', 9999)).Status));

        // The page brings a purged file in again and the client commits it, so that it can be purged once more.
        var again = (await InRequest(team.Hash, request => UploadCatalog.ReserveAsync(request, Hash('d'), 1, "gone.xrk", 321, 9999, true))).Upload!;
        Assert.Equal("stored", (await InRequest(client, request => UploadCatalog.MarkStoredAsync(request, again.Id), client: true))?.State);
        Assert.Equal(0L, await hand.ScalarAsync<long>("select count(*) from team.raw_purge", Cancel));
        Assert.Equal("ok", await InRequest(team.Hash, request => UploadCatalog.ChangeFileAsync(request, again.Id, "purge")));
    }

    [Fact]
    public async Task AnUploaderUploadsAsAClientDoesAndNeverOverADeletedOrPurgedFile()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.PlantRawFileAsync(cluster, team, Cancel);
        var uploader = await World.SignInAsync(cluster, team.Team, team.User, Cancel, "uploader");
        Task<T> As<T>(Func<TeamRequest, Task<T>> work) => InRequest(uploader, work, client: true, Permissions.UploadInit);
        async Task<UploadReservation> Asked(char content, long quota, bool reimport = false) =>
            await As(request => UploadCatalog.ReserveAsync(request, Hash(content), 1, "two.xrk", 321, quota, reimport));

        // The planted file's 512 bytes.
        Assert.Equal(("quota", "purged", "forbidden"), ((await Asked('b', 512)).Status, (await Asked('d', 9999)).Status, (await Asked('d', 9999, reimport: true)).Status));
        var file = (await Asked('b', 513)).Upload!;
        Assert.Equal("https://example.test/one", (await As(request => UploadCatalog.AttachSessionAsync(request, file.Id, "https://example.test/one")))?.SessionUrl);
        Assert.Equal("stored", (await As(request => UploadCatalog.MarkStoredAsync(request, file.Id)))?.State);
        Assert.Equal("exists", (await Asked('b', 9999)).Status);
        Assert.Equal("ok", await InRequest(team.Hash, request => UploadCatalog.ChangeFileAsync(request, file.Id, "delete")));
        Assert.Equal("deleted", (await Asked('b', 9999)).Status);
    }

    [Fact]
    public async Task DeletedFilesRetainQuotaAndRestorationEndsAfterFourteenDays()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var engineer = await World.AddMemberAsync(cluster, team, "Engineer", "engineer", Cancel);
        var engineerHash = await World.SignInAsync(cluster, team.Team, engineer.User, Cancel);
        var raw = Assert.IsType<RawUpload>((await Reserve(team.Hash, 'a', 80, 100)).Upload);
        await InRequest(team.Hash, request => UploadCatalog.MarkStoredAsync(request, raw.Id));

        Assert.Equal("ok", await InRequest(engineerHash, request => UploadCatalog.ChangeFileAsync(request, raw.Id, "delete")));
        Assert.Empty((await InRequest(team.Hash, request => UploadCatalog.ListAsync(request, null)))!.Files);
        var trash = Assert.Single((await InRequest(engineerHash, request => UploadCatalog.ListAsync(request, null, true)))!.Files);
        Assert.Equal(raw.Id, trash.Id);
        Assert.NotNull(trash.DeletedAt);
        Assert.Equal("deleted", (await Reserve(team.Hash, 'a', 80, 100)).Status);
        Assert.Equal("quota", (await Reserve(team.Hash, 'b', 21, 100)).Status);
        await ForbiddenAsync(engineerHash, Permissions.FilesPurge);
        Assert.Equal("ok", await InRequest(engineerHash, request => UploadCatalog.ChangeFileAsync(request, raw.Id, "restore")));
        Assert.Equal(raw.Id, Assert.Single((await InRequest(team.Hash, request => UploadCatalog.ListAsync(request, null)))!.Files).Id);

        Assert.Equal("ok", await InRequest(engineerHash, request => UploadCatalog.ChangeFileAsync(request, raw.Id, "delete")));
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync("update team.raw_file set deleted_at = now() - interval '14 days' where team_id = @team and id = @id",
            Cancel, ("team", team.Team), ("id", raw.Id));
        Assert.Empty((await InRequest(team.Hash, request => UploadCatalog.ListAsync(request, null, true)))!.Files);
        Assert.Equal("missing", await InRequest(engineerHash, request => UploadCatalog.ChangeFileAsync(request, raw.Id, "restore")));
    }

    [Fact]
    public async Task ADeletedOriginalIsKeptUntilItsPurgeAndItsRemovalHoldsTheUploadLock()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var hand = cluster.AsSuperuser();
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: 1);
        var cleanup = new SystemDatabase(jobs);
        var raw = Assert.IsType<RawUpload>((await Reserve(team.Hash, 'a', 10, 100)).Upload);
        await InRequest(team.Hash, request => UploadCatalog.MarkStoredAsync(request, raw.Id));
        Task<RawCleanupResult> Kept(char content) => cleanup.DeleteRawIfOrphanedAsync(team.Team, Hash(content), true,
            _ => throw new InvalidOperationException("The original must be kept."), Cancel);
        Assert.Equal(RawCleanupResult.Retained, await Kept('a'));

        // The two scans keep their places apart.
        var file = Assert.Single(await cleanup.RawStoredBatchAsync(1, Cancel));
        Assert.True(await cleanup.RawStoredStillPresentAsync(file, Cancel));
        await cleanup.SaveRawStoredCursorAsync(file, Cancel);
        await cleanup.SaveRawObjectCursorAsync("next", Cancel);
        Assert.Empty(await cleanup.RawStoredBatchAsync(1, Cancel));
        await cleanup.SaveRawStoredCursorAsync(null, Cancel);
        Assert.Equal("next", await cleanup.RawObjectCursorAsync(Cancel));
        Assert.Equal(file, Assert.Single(await cleanup.RawStoredBatchAsync(1, Cancel)));

        await hand.RunAsync("update team.raw_file set deleted_at = now() - interval '13 days'", Cancel);
        Assert.False(await cleanup.RawStoredStillPresentAsync(file, Cancel));
        Assert.Equal(0, await cleanup.PurgeExpiredFilesAsync(Cancel));
        Assert.Equal(RawCleanupResult.Retained, await Kept('a'));
        Assert.Equal("quota", (await Reserve(team.Hash, 'c', 10, 10)).Status);

        await hand.RunAsync("update team.raw_file set deleted_at = now() - interval '14 days'", Cancel);
        Assert.Equal(1, await cleanup.PurgeExpiredFilesAsync(Cancel));
        Assert.Equal(0, await cleanup.PurgeExpiredFilesAsync(Cancel));
        Assert.Equal("purged", (await Reserve(team.Hash, 'a', 10, 100)).Status);
        Assert.Equal("reserved", (await Reserve(team.Hash, 'c', 10, 10)).Status);
        Assert.Equal(RawCleanupResult.Deleted, await cleanup.DeleteRawIfOrphanedAsync(team.Team, Hash('a'), false, async _ =>
        {
            // A second connection must not be able to reserve the same bytes during the provider call.
            Assert.False(await hand.ScalarAsync<bool>(
                "select exists (select from team.team where team_id = @team for no key update skip locked)", Cancel, ("team", team.Team)));
            return true;
        }, Cancel));
        Assert.Equal(RawCleanupResult.Retained, await Kept('c'));
    }

    [Fact]
    public async Task PurgeDropsTheOriginalAndOnlyAnExplicitImportCanRemoveTheHash()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var other = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var raw = Assert.IsType<RawUpload>((await Reserve(team.Hash, 'a', 80, 100)).Upload);
        await InRequest(team.Hash, request => UploadCatalog.MarkStoredAsync(request, raw.Id));
        Assert.Equal("missing", await InRequest(other.Hash, request => UploadCatalog.ChangeFileAsync(request, raw.Id, "delete")));
        Assert.Equal("missing", await InRequest(other.Hash, request => UploadCatalog.ChangeFileAsync(request, raw.Id, "purge")));
        Assert.Equal("ok", await InRequest(team.Hash, request => UploadCatalog.ChangeFileAsync(request, raw.Id, "purge")));
        Assert.Equal("purged", (await Reserve(team.Hash, 'a', 80, 100)).Status);
        Assert.Equal("reserved", (await Reserve(other.Hash, 'a', 80, 100)).Status);
        Assert.Equal("reserved", (await Reserve(team.Hash, 'b', 20, 100)).Status);

        var reimport = await InRequest(team.Hash, request => UploadCatalog.ReserveAsync(request, Hash('a'), 80, "again.xrk", null, 100, true));
        var fresh = Assert.IsType<RawUpload>(reimport.Upload);
        Assert.NotEqual(raw.Id, fresh.Id);
        Assert.Equal("purged", (await Reserve(team.Hash, 'a', 80, 100)).Status);
        Assert.Null(await InRequest(team.Hash, request => UploadCatalog.MarkStoredAsync(request, raw.Id)));
        Assert.Equal("stored", (await InRequest(team.Hash, request => UploadCatalog.MarkStoredAsync(request, fresh.Id)))?.State);
        Assert.Equal("exists", (await Reserve(team.Hash, 'a', 80, 100)).Status);
        await using var hand = cluster.AsSuperuser();
        Assert.Equal(0L, await hand.ScalarAsync<long>("select count(*) from team.raw_purge where team_id = @team", Cancel, ("team", team.Team)));
    }

    [Fact]
    public async Task ViewersAndScopedMembersCannotReserveOrRead()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var viewer = await World.AddMemberAsync(cluster, team, "Viewer", "viewer", Cancel);
        var driver = await World.AddMemberAsync(cluster, team, "Driver", "driver", Cancel);
        var viewerHash = await World.SignInAsync(cluster, team.Team, viewer.User, Cancel);
        var driverHash = await World.SignInAsync(cluster, team.Team, driver.User, Cancel);
        var raw = Assert.IsType<RawUpload>((await Reserve(driverHash, 'a', 80, 100)).Upload);
        var session = "https://example.test/driver";
        await InRequest(driverHash, request => UploadCatalog.AttachSessionAsync(request, raw.Id, session));
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: 1);
        var cleaner = new SystemDatabase(jobs);
        Assert.Empty(await cleaner.DeviceCancellationsAsync(Cancel));
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("update team.membership set scoped = true where team_id = @team and id = @id",
                Cancel, ("team", team.Team), ("id", driver.Membership));
        }

        foreach (var hash in new[] { viewerHash, driverHash })
        {
            await ForbiddenAsync(hash, Permissions.UploadInit);
            await ForbiddenAsync(hash, Permissions.UploadCommit);
        }

        var cancellation = new DeviceCancellation(team.Team, raw.Id, session);
        Assert.Equal(cancellation, Assert.Single(await cleaner.DeviceCancellationsAsync(Cancel)));
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("update team.membership set scoped = false, role = 'viewer' where team_id = @team and id = @id",
                Cancel, ("team", team.Team), ("id", driver.Membership));
        }
        Assert.Equal(cancellation, Assert.Single(await cleaner.DeviceCancellationsAsync(Cancel)));
        Assert.True(await cleaner.FinishDeviceCancellationAsync(cancellation, Cancel));
        Assert.Empty(await cleaner.DeviceCancellationsAsync(Cancel));
    }
}
