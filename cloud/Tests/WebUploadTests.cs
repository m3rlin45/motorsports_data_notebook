using System.Net;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Jobs;
using InfernoCloud.Service;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

public sealed partial class WebApiTests
{
    private sealed class TestStorage : IUploadStorage
    {
        public List<(Guid Team, Guid Id, long Size)> Starts { get; } = [];
        public List<(Guid Team, Guid Id, long Size, string Hash)> Commits { get; } = [];
        public Func<Task>? DuringCommit { get; set; }

        public Task<string> StartAsync(Guid teamId, Guid id, long size, CancellationToken cancel)
        {
            Starts.Add((teamId, id, size));
            return Task.FromResult($"https://storage.googleapis.com/upload/storage/v1/b/test/o?upload_id=private-{id}");
        }

        public async Task CommitAsync(Guid teamId, Guid id, long size, string sha256, CancellationToken cancel)
        {
            Commits.Add((teamId, id, size, sha256));
            if (DuringCommit is { } work)
            {
                await work();
            }
        }

        public Dictionary<Guid, DateTime> Incoming { get; } = [];

        public async Task<bool> CancelEmptyAsync(Guid teamId, Guid id, string url, CancellationToken cancel)
        {
            await CancelAsync(url, cancel);
            return !Incoming.ContainsKey(id);
        }

        public Task<DateTime?> IncomingRetentionAsync(Guid teamId, Guid id, CancellationToken cancel) =>
            Task.FromResult<DateTime?>(Incoming.TryGetValue(id, out var deadline) ? deadline : null);

        public bool CancelFails { get; set; }
        public Func<string, bool>? CancelFailsFor { get; set; }
        public List<string> Attempted { get; } = [];
        public List<string> Cancelled { get; } = [];

        public Task CancelAsync(string url, CancellationToken cancel)
        {
            Attempted.Add(url);
            if (CancelFails || CancelFailsFor?.Invoke(url) == true)
            {
                throw new UploadStorageFailed("Provider unavailable");
            }

            Cancelled.Add(url);
            return Task.CompletedTask;
        }
    }

    private sealed class TestQueue : IImportQueue
    {
        public List<(Guid Team, Guid? File)> Added { get; } = [];
        public bool Fails { get; set; }

        public Task AddAsync(Guid team, Guid? file, CancellationToken cancel)
        {
            Added.Add((team, file));
            return Fails ? throw new AttemptFailed("The queue is unavailable.") : Task.CompletedTask;
        }
    }

    private const string Init = "/api/upload/init";
    private const string Commit = "/api/upload/commit";
    private const string ListFiles = "/api/files/list";
    private const string FirstPage = """{"before":null}""";
    private static readonly string Digest = new('a', 64);

    private static string FileBody(string name) => JsonSerializer.Serialize(new { name, size = 100L, sha256 = Digest, modifiedMs = 1700000000000L });

    [Fact]
    public async Task UploadRetriesReuseTheTeamReservationAndPublishOnce()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var storage = new TestStorage();
        var imports = new TestQueue { Fails = true }; // the file is stored all the same
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage).AddSingleton<IImportQueue>(imports));
        var owner = await EnrolAsync(site);
        var session = await SignInAsync(web, site, owner);
        var capabilities = (await web.ReadAsync(session)).Json;
        Assert.True(capabilities.GetProperty("uploadsEnabled").GetBoolean());
        Assert.True(capabilities.GetProperty("filesEnabled").GetBoolean());

        Task<WebAnswer> Send(string path, string body) => web.PostAsync(path, body, cookie: session.Cookie, mark: session.Mark);
        var empty = await Send(ListFiles, FirstPage);
        Assert.Equal((HttpStatusCode.OK, """{"files":[],"next":null}""", Private), (empty.Status, empty.Body, empty.CacheControl));
        var file = FileBody("one.XRK");
        Assert.Equal(HttpStatusCode.Forbidden, (await web.PostAsync(Init, file, origin: null, cookie: session.Cookie, mark: session.Mark)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await web.PostAsync(Init, file, cookie: session.Cookie, mark: "stale")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Init, FileBody("../one.xrk"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Init, FileBody("one.exe"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Init, file[..^1] + ",\"team\":\"foreign\"}")).Status);
        Assert.Empty(storage.Starts);

        var started = await Send(Init, file);
        Assert.Equal((HttpStatusCode.OK, Private), (started.Status, started.CacheControl));
        var id = started.Json.GetProperty("id").GetGuid();
        Assert.Equal("uploading", started.Json.GetProperty("status").GetString());
        Assert.Equal(started.Body, (await Send(Init, file)).Body);
        Assert.Equal((owner.Team, id, 100L), Assert.Single(storage.Starts));
        var pending = Assert.Single((await Send(ListFiles, FirstPage)).Json.GetProperty("files").EnumerateArray());
        Assert.Equal(new[] { "id", "name", "size", "status", "uploader", "createdAt", "storedAt" },
            pending.EnumerateObject().Select(property => property.Name));
        Assert.Equal((id, "one.XRK", 100L, "uploading", "Ada Owner"), (pending.GetProperty("id").GetGuid(),
            pending.GetProperty("name").GetString(), pending.GetProperty("size").GetInt64(), pending.GetProperty("status").GetString(),
            pending.GetProperty("uploader").GetString()));
        Assert.Equal(DateTimeKind.Utc, pending.GetProperty("createdAt").GetDateTime().Kind);
        Assert.Equal(JsonValueKind.Null, pending.GetProperty("storedAt").ValueKind);

        var second = await EnrolAsync(site, "Beta", "beta@example.com");
        var other = await SignInAsync(web, site, second);
        var body = JsonSerializer.Serialize(new { id });
        Assert.Empty((await web.PostAsync(ListFiles, FirstPage, cookie: other.Cookie, mark: other.Mark)).Json.GetProperty("files").EnumerateArray());
        Assert.Equal(HttpStatusCode.Conflict, (await web.PostAsync(Commit, body, cookie: other.Cookie, mark: other.Mark)).Status);
        Assert.Empty(storage.Commits);

        var stored = await Send(Commit, body);
        Assert.Equal(HttpStatusCode.OK, stored.Status);
        Assert.Equal("stored", stored.Json.GetProperty("status").GetString());
        Assert.False(stored.Json.TryGetProperty("url", out _));
        Assert.Equal(stored.Body, (await Send(Commit, body)).Body);
        Assert.Equal(stored.Body, (await Send(Init, FileBody("renamed.xrk"))).Body);
        Assert.Equal((owner.Team, id, 100L, Digest), Assert.Single(storage.Commits));
        Assert.Equal((owner.Team, id), Assert.Single(imports.Added));
        var listed = Assert.Single((await Send(ListFiles, FirstPage)).Json.GetProperty("files").EnumerateArray());
        Assert.Equal(id, listed.GetProperty("id").GetGuid());
        Assert.Equal("stored", listed.GetProperty("status").GetString());
        Assert.Equal("one.XRK", listed.GetProperty("name").GetString());
        Assert.Equal(pending.GetProperty("createdAt").GetDateTime(), listed.GetProperty("createdAt").GetDateTime());
        Assert.Equal(DateTimeKind.Utc, listed.GetProperty("storedAt").GetDateTime().Kind);
        var separate = await web.PostAsync(Init, file, cookie: other.Cookie, mark: other.Mark);
        Assert.NotEqual(id, separate.Json.GetProperty("id").GetGuid());
        Assert.Equal(second.Team, storage.Starts[1].Team);
        Assert.DoesNotContain(web.Log.Lines, line => line.Message.Contains("upload_id=private-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FileHistoryHasStablePagesAndUsesTheSessionsCurrentAccess()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(new TestStorage()));
        var owner = await EnrolAsync(site);
        var driver = await EnrolDriverAsync(site, owner);
        var ownerSession = await SignInAsync(web, site, owner);
        var driverSession = await SignInAsync(web, site, driver);

        // Twenty-six stored files, one pending from each uploader, and an expired reservation.
        // Use ordered UUIDv7 ids so even if the clock changes the page boundaries are known.
        await Hand(
            """
            insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, stored_at, session_url)
            select @team, ('019b0000-0000-7000-8000-' || lpad(i::text, 12, '0'))::uuid, lpad(i::text, 64, '0'),
              100, 'file-' || i || '.xrk', case when i = 28 then @owner else @driver end,
              case when i = 29 then now() - interval '25 hours' else now() end,
              case when i = 29 then now() - interval '1 hour' else now() + interval '24 hours' end,
              case when i <= 26 then 'stored' else 'uploading' end,
              case when i <= 26 then now() end,
              case when i > 26 then 'https://example.test/secret' end
            from generate_series(1, 29) i
            """, ("team", owner.Team), ("owner", owner.Person), ("driver", driver.Person));

        await Hand("update team.membership set role = 'viewer' where team_id = @team and person_id = @person",
            ("team", owner.Team), ("person", driver.Person));
        var read = (await web.ReadAsync(driverSession)).Json;
        Assert.Equal("viewer", read.GetProperty("role").GetString());
        Assert.True(read.GetProperty("filesEnabled").GetBoolean());
        Assert.False(read.TryGetProperty("uploadsEnabled", out _));

        Task<WebAnswer> Send(WebSession session, string body) => web.PostAsync(ListFiles, body, cookie: session.Cookie, mark: session.Mark);
        foreach (var malformed in new[] { "{}", """{"before":"invalid"}""", """{"before":null,"team":"foreign"}""", """{"before":null,"before":null}""" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Send(driverSession, malformed)).Status);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await web.PostAsync(ListFiles, FirstPage, origin: null, cookie: driverSession.Cookie, mark: driverSession.Mark)).Status);
        var stale = await web.PostAsync(ListFiles, FirstPage, cookie: driverSession.Cookie, mark: ownerSession.Mark);
        Assert.Equal(HttpStatusCode.Unauthorized, stale.Status);
        Assert.Empty(stale.SetCookies);

        var first = await Send(driverSession, FirstPage);
        Assert.Equal((HttpStatusCode.OK, Private), (first.Status, first.CacheControl));
        var files = first.Json.GetProperty("files").EnumerateArray().ToArray();
        Assert.Equal(Enumerable.Range(3, 25).Reverse().Select(i => $"file-{i}.xrk"), files.Select(f => f.GetProperty("name").GetString()));
        Assert.Equal("uploading", files[0].GetProperty("status").GetString());
        Assert.All(files.Skip(1), f => Assert.Equal("stored", f.GetProperty("status").GetString()));
        Assert.All(files, f => Assert.Equal("Bea Driver", f.GetProperty("uploader").GetString()));
        Assert.DoesNotContain("https://example.test/secret", first.Body, StringComparison.Ordinal);
        Assert.Equal(files[^1].GetProperty("id").GetGuid(), first.Json.GetProperty("next").GetGuid());

        var second = await Send(driverSession, JsonSerializer.Serialize(new { before = first.Json.GetProperty("next").GetGuid() }));
        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.Equal(new[] { "file-2.xrk", "file-1.xrk" },
            second.Json.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("name").GetString()));
        Assert.Equal(JsonValueKind.Null, second.Json.GetProperty("next").ValueKind);

        var ownersFiles = (await Send(ownerSession, FirstPage)).Json.GetProperty("files").EnumerateArray().ToArray();
        Assert.Equal("file-28.xrk", ownersFiles[0].GetProperty("name").GetString());
        Assert.Equal("Ada Owner", ownersFiles[0].GetProperty("uploader").GetString());
        Assert.Equal("file-26.xrk", ownersFiles[1].GetProperty("name").GetString());
        Assert.Equal("Bea Driver", ownersFiles[1].GetProperty("uploader").GetString());

        await Hand("update team.membership set scoped = true where team_id = @team and person_id = @person",
            ("team", owner.Team), ("person", driver.Person));
        var scoped = (await web.ReadAsync(driverSession)).Json;
        Assert.False(scoped.TryGetProperty("filesEnabled", out _));
        Assert.False(scoped.TryGetProperty("uploadsEnabled", out _));
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(driverSession, FirstPage)).Status);

        Assert.Equal(HttpStatusCode.OK, (await web.EndAsync(driverSession)).Status);
        var ended = await Send(driverSession, FirstPage);
        Assert.Equal(HttpStatusCode.Unauthorized, ended.Status);
        Assert.Equal([Cleared], ended.SetCookies);

        await using var disabled = new WebSite(cluster, WebSite.Calling(site));
        var disabledRead = (await disabled.ReadAsync(ownerSession)).Json;
        Assert.False(disabledRead.TryGetProperty("filesEnabled", out _));
        Assert.False(disabledRead.TryGetProperty("uploadsEnabled", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await disabled.PostAsync(ListFiles, FirstPage, cookie: ownerSession.Cookie, mark: ownerSession.Mark)).Status);
    }

    [Fact]
    public async Task FileLifecycleUsesTheCurrentTeamAndRoleAndRequiresExplicitReimport()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var storage = new TestStorage();
        var imports = new TestQueue();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage).AddSingleton<IImportQueue>(imports));
        var owner = await EnrolAsync(site);
        var driver = await EnrolDriverAsync(site, owner);
        var ownerSession = await SignInAsync(web, site, owner);
        var driverSession = await SignInAsync(web, site, driver);
        var otherSession = await SignInAsync(web, site, await EnrolAsync(site, "Beta", "beta@example.com"));
        Task<WebAnswer> Send(WebSession session, string path, string body) =>
            web.PostAsync(path, body, cookie: session.Cookie, mark: session.Mark);

        var file = FileBody("race.xrk");
        var started = await Send(ownerSession, Init, file);
        var id = started.Json.GetProperty("id").GetGuid();
        var body = JsonSerializer.Serialize(new { id });
        Assert.Equal(HttpStatusCode.OK, (await Send(ownerSession, Commit, body)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(driverSession, "/api/files/delete", body)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(otherSession, "/api/files/delete", body)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(otherSession, "/api/files/purge", body)).Status);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await web.PostAsync("/api/files/delete", body, origin: null, cookie: ownerSession.Cookie, mark: ownerSession.Mark)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await web.PostAsync("/api/files/delete", body, cookie: ownerSession.Cookie, mark: "stale")).Status);

        await Hand("update team.membership set role = 'engineer' where team_id = @team and person_id = @person",
            ("team", owner.Team), ("person", driver.Person));
        Assert.Equal(HttpStatusCode.OK, (await Send(driverSession, "/api/files/delete", body)).Status);
        Assert.Empty((await Send(ownerSession, ListFiles, FirstPage)).Json.GetProperty("files").EnumerateArray());
        var deleted = Assert.Single((await Send(driverSession, ListFiles, """{"before":null,"deleted":true}""")).Json.GetProperty("files").EnumerateArray());
        Assert.Equal("deleted", deleted.GetProperty("status").GetString());
        Assert.Equal(id, deleted.GetProperty("id").GetGuid());
        Assert.Equal(DateTimeKind.Utc, deleted.GetProperty("deletedAt").GetDateTime().Kind);
        Assert.Equal("deleted", (await Send(driverSession, Init, file)).Json.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(driverSession, "/api/files/purge", body)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(driverSession, "/api/files/restore", body)).Status);
        Assert.Single((await Send(ownerSession, ListFiles, FirstPage)).Json.GetProperty("files").EnumerateArray());

        Assert.Equal(HttpStatusCode.OK, (await Send(ownerSession, "/api/files/purge", body)).Status);
        Assert.Equal("""{"status":"purged"}""", (await Send(ownerSession, Init, file)).Body);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(ownerSession, Commit, body)).Status);
        Assert.Single(storage.Starts);
        var reimported = await Send(ownerSession, Init, file[..^1] + ",\"reimport\":true}");
        Assert.Equal("uploading", reimported.Json.GetProperty("status").GetString());
        var fresh = reimported.Json.GetProperty("id").GetGuid();
        Assert.NotEqual(fresh, id);
        Assert.Equal("""{"status":"purged"}""", (await Send(ownerSession, Init, file)).Body);
        Assert.Equal(HttpStatusCode.OK, (await Send(ownerSession, Commit, JsonSerializer.Serialize(new { id = fresh }))).Status);
        Assert.Equal("stored", (await Send(ownerSession, Init, file)).Json.GetProperty("status").GetString());
        Assert.Equal(2, storage.Starts.Count);
        // Stored, deleted, restored and purged, each once and none for a refusal. Then the new file.
        Assert.Equal([id, id, id, id, fresh], imports.Added.Select(of => of.File!.Value));
        Assert.All(imports.Added, of => Assert.Equal(owner.Team, of.Team));
    }

    [Fact]
    public async Task InvalidOrDeadTransfersAreRetiredOnlyForTheirUploader()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
        var owner = await EnrolAsync(site);
        var session = await SignInAsync(web, site, owner);
        var driver = await SignInAsync(web, site, await EnrolDriverAsync(site, owner));
        Task<WebAnswer> Send(string path, string body) => web.PostAsync(path, body, cookie: session.Cookie, mark: session.Mark);
        string CommitBody(WebAnswer answer) =>
            JsonSerializer.Serialize(new { id = answer.Json.GetProperty("id").GetGuid() });

        var file = FileBody("transfer.xrk");
        var init = await Send(Init, file);
        storage.DuringCommit = () => throw new UploadStorageFailed("internal provider diagnostics");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Send(Commit, CommitBody(init))).Status);
        Assert.Equal(init.Body, (await Send(Init, file)).Body);

        storage.DuringCommit = () => throw new UploadMismatch();
        Assert.Equal(HttpStatusCode.Conflict, (await web.PostAsync(Commit, CommitBody(init),
            cookie: driver.Cookie, mark: driver.Mark)).Status);
        Assert.Equal(init.Body, (await Send(Init, file)).Body);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(Commit, CommitBody(init))).Status);

        var second = await Send(Init, file);
        Assert.NotEqual(init.Json.GetProperty("id").GetGuid(), second.Json.GetProperty("id").GetGuid());
        Assert.NotEqual(init.Json.GetProperty("url").GetString(), second.Json.GetProperty("url").GetString());
        storage.DuringCommit = () => throw new UploadNotReady();
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Commit, CommitBody(second))).Status);

        var third = await Send(Init, file);
        Assert.NotEqual(second.Json.GetProperty("id").GetGuid(), third.Json.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Commit, CommitBody(second))).Status);
        Assert.Equal(third.Body, (await Send(Init, file)).Body);

        // The old storage URL may die after a completed transfer. Verify and publish if possible.
        storage.DuringCommit = null;
        var stored = await Send(Commit, CommitBody(third));
        Assert.Equal(HttpStatusCode.OK, stored.Status);
        Assert.Equal("stored", stored.Json.GetProperty("status").GetString());
        Assert.Equal(stored.Body, (await Send(Commit, CommitBody(third))).Body);
        Assert.Equal(stored.Body, (await Send(Init, file)).Body);
        Assert.Equal(3, storage.Starts.Count);
        Assert.DoesNotContain(web.Log.Lines, line => line.Message.Contains("internal provider diagnostics", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SigningOutDuringStorageVerificationPreventsCatalogPublication(bool uploader)
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
        var owner = await EnrolAsync(site);
        var session = await SignInAsync(web, site, owner);
        var token = await LinkedAsync(owner, kind: "uploader");
        Task<WebAnswer> Send(string path, string body) =>
            uploader ? ClientPostAsync(web, token, path, body) : web.PostAsync(path, body, cookie: session.Cookie, mark: session.Mark);
        var file = FileBody("sample.xrz");
        var init = await Send(Init, file);
        Assert.Equal(HttpStatusCode.OK, init.Status);
        var id = init.Json.GetProperty("id").GetGuid();
        storage.DuringCommit = async () => Assert.Equal(HttpStatusCode.OK, uploader ? (await site.RevokeAsync(token)).Status : (await web.EndAsync(session)).Status);
        var commit = await Send(Commit, JsonSerializer.Serialize(new { id }));
        Assert.Equal(HttpStatusCode.Conflict, commit.Status);
        var again = await SignInAsync(web, site, owner);
        var retry = await web.PostAsync(Init, file, cookie: again.Cookie, mark: again.Mark);
        Assert.Equal("uploading", retry.Json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task BrowserCleanupRetriesExpiredAndRevokedSessionsAndKeepsActiveAndStoredFiles()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
        var owner = await EnrolAsync(site);
        var driver = await EnrolDriverAsync(site, owner);
        var ownerSession = await SignInAsync(web, site, owner);
        var driverSession = await SignInAsync(web, site, driver);

        async Task<DeviceCancellation> Start(WebSession session, char digest)
        {
            var body = JsonSerializer.Serialize(new { name = "test.xrk", size = 100, sha256 = new string(digest, 64), modifiedMs = 0 });
            var answer = await web.PostAsync(Init, body, cookie: session.Cookie, mark: session.Mark);
            Assert.Equal(HttpStatusCode.OK, answer.Status);
            return new(owner.Team, answer.Json.GetProperty("id").GetGuid(), answer.Json.GetProperty("url").GetString());
        }

        var stored = await Start(driverSession, 'a');
        Assert.Equal(HttpStatusCode.OK, (await web.PostAsync(Commit, JsonSerializer.Serialize(new { id = stored.Id }),
            cookie: driverSession.Cookie, mark: driverSession.Mark)).Status);
        var expired = await Start(ownerSession, 'b');
        var revoked = await Start(driverSession, 'c');
        var active = await Start(ownerSession, 'c');
        var unattached = Guid.CreateVersion7();
        await Hand("""
            insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state)
            values (@team, @id, repeat('d', 64), 100, 'test.xrk', @person, now(), now() + interval '24 hours', 'uploading')
            """, ("team", owner.Team), ("id", unattached), ("person", driver.Person));

        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        var runner = new SystemDatabase(jobs);
        Assert.Empty(await runner.DeviceCancellationsAsync(Cancel));
        await Hand("""
            update team.raw_file set created_at = now() - interval '25 hours', expires_at = now() - interval '1 hour'
            where team_id = @team and id = @id
            """, ("team", owner.Team), ("id", expired.Id));
        await Hand("delete from team.membership where team_id = @team and person_id = @person",
            ("team", owner.Team), ("person", driver.Person));

        // Replacing an expired transfer must not lose the old URL before cancellation.
        var replacement = await Start(ownerSession, 'b');
        Assert.NotEqual(expired.Id, replacement.Id);
        var candidates = await runner.DeviceCancellationsAsync(Cancel);
        Assert.Equal(new[] { expired.Id, revoked.Id, unattached }.Order(), candidates.Select(item => item.Id).Order());
        Assert.Null(Assert.Single(candidates, item => item.Id == unattached).SessionUrl);
        Assert.False(await runner.FinishDeviceCancellationAsync(active, Cancel));
        Assert.False(await runner.FinishDeviceCancellationAsync(expired with { SessionUrl = null }, Cancel));
        Assert.False(await runner.FinishDeviceCancellationAsync(stored with { SessionUrl = null }, Cancel));

        storage.CancelFails = true;
        Assert.False(await DeviceCleanup.RunAsync(runner, storage, Cancel));
        Assert.Equal(new[] { expired.Id, revoked.Id }.Order(), (await runner.DeviceCancellationsAsync(Cancel)).Select(item => item.Id).Order());
        Assert.Empty(storage.Cancelled);
        storage.CancelFails = false;
        Assert.True(await DeviceCleanup.RunAsync(runner, storage, Cancel));
        Assert.Empty(await runner.DeviceCancellationsAsync(Cancel));
        Assert.Equal(new[] { expired.SessionUrl, revoked.SessionUrl }.Order(), storage.Cancelled.Order());

        var listed = await web.PostAsync(ListFiles, FirstPage, cookie: ownerSession.Cookie, mark: ownerSession.Mark);
        Assert.Equal(new[] { active.Id, stored.Id, replacement.Id }.Order(), listed.Json.GetProperty("files").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Order());
        Assert.Equal(active, await Start(ownerSession, 'c'));
        Assert.Equal(replacement, await Start(ownerSession, 'b'));
    }

    [Fact]
    public async Task FailedAndExpiredIncomingObjectsFillTheQuotaUntilRetentionEnds()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
        var owner = await EnrolAsync(site);
        var token = await LinkedAsync(owner, kind: "uploader");
        var session = await SignInAsync(web, site, owner);
        Task<WebAnswer> Browser(string path, string body) => web.PostAsync(path, body, cookie: session.Cookie, mark: session.Mark);
        Task<WebAnswer> Uploader(string path, string body) => ClientPostAsync(web, token, path, body);

        // Leave room for exactly three transfers.
        await Hand("""
            insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, stored_at)
            values (@team, @id, repeat('a', 64), @size, 'existing.xrk', @person, now(), now() + interval '24 hours', 'stored', now())
            """, ("team", owner.Team), ("id", Guid.CreateVersion7()), ("person", owner.Person), ("size", (50L << 30) - 300));
        var file = JsonSerializer.Serialize(new { name = "test.xrk", size = 100, sha256 = new string('b', 64), modifiedMs = 0 });
        var expired = (await Browser(Init, file)).Json.GetProperty("id").GetGuid();
        await Hand("""
            update team.raw_file set created_at = now() - interval '25 hours', expires_at = now() - interval '1 hour'
            where team_id = @team and id = @id
            """, ("team", owner.Team), ("id", expired));
        storage.Incoming[expired] = DateTime.UtcNow.AddDays(15);

        storage.DuringCommit = () => throw new UploadNotReady();
        foreach (var send in new Func<string, string, Task<WebAnswer>>[] { Browser, Uploader })
        {
            var empty = (await send(Init, file)).Json.GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.Conflict, (await send(Commit, JsonSerializer.Serialize(new { id = empty }))).Status);
        }

        storage.DuringCommit = () => throw new UploadMismatch();
        async Task FailAsync(Func<string, string, Task<WebAnswer>> send)
        {
            var start = await send(Init, file);
            Assert.Equal(HttpStatusCode.OK, start.Status);
            var id = start.Json.GetProperty("id").GetGuid();
            storage.Incoming.Add(id, DateTime.UtcNow.AddDays(16));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await send(Commit, JsonSerializer.Serialize(new { id }))).Status);
        }

        async Task FullAsync()
        {
            Assert.Equal((HttpStatusCode)413, (await Browser(Init, file)).Status);
            Assert.Equal((HttpStatusCode)413, (await Uploader(Init, file)).Status);
        }

        await FailAsync(Browser);
        await FailAsync(Uploader);
        await FullAsync();

        await using var database = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        var jobs = new SystemDatabase(database);
        Assert.True(await DeviceCleanup.RunAsync(jobs, storage, Cancel));
        Assert.Empty(await jobs.DeviceCancellationsAsync(Cancel));
        await FullAsync();

        await Hand("update team.raw_file set retain_until = now() - interval '1 hour' where team_id = @team and retain_until is not null", ("team", owner.Team));
        var full = JsonSerializer.Serialize(new { name = "full.xrk", size = 200, sha256 = new string('c', 64), modifiedMs = 0 });
        Assert.Equal(HttpStatusCode.OK, (await Browser(Init, full)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Uploader(Init, file)).Status);
        Assert.True(await DeviceCleanup.RunAsync(jobs, storage, Cancel));
        Assert.Empty(await jobs.DeviceCancellationsAsync(Cancel));
        Assert.Equal(3L, await Look<long>("select count(*) from team.raw_file where team_id = @team", ("team", owner.Team)));
    }

    [Fact]
    public async Task FailingCancellationsInOneTeamDoNotHoldBackAnotherTeams()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        // The failing team sorts first by team, so the healthy row is behind every failing one in that order.
        var (failing, healthy) = await Look<bool>("select @a < @b", ("a", alpha.Team), ("b", bravo.Team)) ? (alpha, bravo) : (bravo, alpha);
        const string Url = "https://storage.googleapis.com/upload/storage/v1/b/test/o?upload_id=";
        await Hand("""
            insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, session_url)
            select @team, gen_random_uuid(), lpad(to_hex(n), 64, '0'), 100, 'test.xrk', @person, now(), now() + interval '24 hours',
                'closed', @url || 'failing-' || n
            from generate_series(1, 120) n
            """, ("team", failing.Team), ("person", failing.Person), ("url", Url));
        await Hand("""
            insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, session_url)
            values (@team, gen_random_uuid(), repeat('a', 64), 100, 'test.xrk', @person, now(), now() + interval '24 hours', 'closed', @url)
            """, ("team", healthy.Team), ("person", healthy.Person), ("url", Url + "healthy"));

        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        var runner = new SystemDatabase(jobs);
        var storage = new TestStorage { CancelFailsFor = url => url.Contains("failing", StringComparison.Ordinal) };
        var tried = new List<int>();
        for (var run = 0; run < 2; run++)
        {
            var before = storage.Attempted.Count;
            Assert.False(await DeviceCleanup.RunAsync(runner, storage, Cancel));
            tried.Add(storage.Attempted.Count - before);
        }

        // Each run keeps the bound, and every reservation is tried once before any is tried twice.
        Assert.Equal([100, 100], tried);
        Assert.Equal(121, storage.Attempted.Distinct().Count());
        Assert.Equal(Url + "healthy", Assert.Single(storage.Cancelled));
        Assert.Equal(0L, await Look<long>("select count(*) from team.raw_file where team_id = @team", ("team", healthy.Team)));
        Assert.Equal(120L, await Look<long>("select count(*) from team.raw_file where team_id = @team", ("team", failing.Team)));
    }
}
