using System.Net;
using System.Text.Json;
using InfernoCloud.Server;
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

        public Task CancelAsync(string url, CancellationToken cancel) => throw new InvalidOperationException("Unexpected cancellation");
    }

    private const string Init = "/api/upload/init";
    private const string Commit = "/api/upload/commit";
    private static readonly string Digest = new('a', 64);

    private static string FileBody(string name) => JsonSerializer.Serialize(new { name, size = 100L, sha256 = Digest, modifiedMs = 1700000000000L });

    [Fact]
    public async Task UploadRetriesReuseTheTeamReservationAndPublishOnce()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
        var owner = await EnrolAsync(site);
        var session = await SignInAsync(web, site, owner);
        Assert.True((await web.ReadAsync(session)).Json.GetProperty("uploadsEnabled").GetBoolean());

        Task<WebAnswer> Send(string path, string body) => web.PostAsync(path, body, cookie: session.Cookie, mark: session.Mark);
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

        var second = await EnrolAsync(site, "Beta", "beta@example.com");
        var other = await SignInAsync(web, site, second);
        var body = JsonSerializer.Serialize(new { id });
        Assert.Equal(HttpStatusCode.Conflict, (await web.PostAsync(Commit, body, cookie: other.Cookie, mark: other.Mark)).Status);
        Assert.Empty(storage.Commits);

        var stored = await Send(Commit, body);
        Assert.Equal(HttpStatusCode.OK, stored.Status);
        Assert.Equal("stored", stored.Json.GetProperty("status").GetString());
        Assert.False(stored.Json.TryGetProperty("url", out _));
        Assert.Equal(stored.Body, (await Send(Commit, body)).Body);
        Assert.Equal(stored.Body, (await Send(Init, FileBody("renamed.xrk"))).Body);
        Assert.Equal((owner.Team, id, 100L, Digest), Assert.Single(storage.Commits));
        var separate = await web.PostAsync(Init, file, cookie: other.Cookie, mark: other.Mark);
        Assert.NotEqual(id, separate.Json.GetProperty("id").GetGuid());
        Assert.Equal(second.Team, storage.Starts[1].Team);
        Assert.DoesNotContain(web.Log.Lines, line => line.Message.Contains("upload_id=private-", StringComparison.Ordinal));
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

    [Fact]
    public async Task SigningOutDuringStorageVerificationPreventsCatalogPublication()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
        var owner = await EnrolAsync(site);
        var session = await SignInAsync(web, site, owner);
        var file = FileBody("sample.xrz");
        var init = await web.PostAsync(Init, file, cookie: session.Cookie, mark: session.Mark);
        Assert.Equal(HttpStatusCode.OK, init.Status);
        var id = init.Json.GetProperty("id").GetGuid();
        storage.DuringCommit = async () => Assert.Equal(HttpStatusCode.OK, (await web.EndAsync(session)).Status);
        var commit = await web.PostAsync(Commit, JsonSerializer.Serialize(new { id }), cookie: session.Cookie, mark: session.Mark);
        Assert.Equal(HttpStatusCode.Conflict, commit.Status);
        var again = await SignInAsync(web, site, owner);
        var retry = await web.PostAsync(Init, file, cookie: again.Cookie, mark: again.Mark);
        Assert.Equal("uploading", retry.Json.GetProperty("status").GetString());
    }
}
