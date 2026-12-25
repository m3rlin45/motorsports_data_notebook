using System.Buffers.Text;
using System.Net;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Jobs;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

public sealed partial class WebApiTests
{
    private const string Contact = "/api/upload/device";

    private static async Task<string> DevicePassAsync(SignInSite site, Enrolled member)
    {
        var begun = await site.BeginAsync();
        var signed = await site.FinishAsync(begun.Ceremony, member.Key.Assert(begun.Options, SignInSite.Origin));
        var team = await site.TeamAsync(signed.Json.GetProperty("pass").GetString()!, member.Team);
        return team.Json.GetProperty("pass").GetString()!;
    }

    private static async Task ApproveAsync(SignInSite site, Enrolled member, string code)
    {
        var body = JsonSerializer.Serialize(new { pass = await DevicePassAsync(site, member), code, name = "Track laptop" });
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.ApproveDevicePath, body)).Status);
    }

    private static async Task RevokeAsync(SignInSite site, Enrolled member, Guid id)
    {
        var body = JsonSerializer.Serialize(new { pass = await DevicePassAsync(site, member), id });
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.RevokeDevicePath, body)).Status);
    }

    private static Task<WebAnswer> DevicePostAsync(WebSite web, Secret secret, Guid? id, string path, string body = "{}") =>
        web.PostAsync(path, body, origin: null, header: null, dress: request =>
        {
            request.Headers.Add("Authorization", "Bearer " + secret.Text);
            if (id.HasValue)
            {
                request.Headers.Add(ApiRoutes.DeviceUpload.IdHeader, id.Value.ToString("D"));
            }
        });

    [Fact]
    public async Task UploadCredentialIsBoundToItsGrantAndCannotReadOrReuseABrowserReservation()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster, uploadsEnabled: true);
        var storage = new TestStorage();
        var imports = new TestQueue();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage).AddSingleton<IImportQueue>(imports));
        var owner = await EnrolAsync(site);
        var browser = await SignInAsync(web, site, owner);
        var secret = Secret.New();
        var file = FileBody("day.xrz");
        Assert.Equal(HttpStatusCode.Unauthorized, (await DevicePostAsync(web, secret, null, Contact)).Status);
        await ApproveAsync(site, owner, Base64Url.EncodeToString(secret.Hash));
        var answer = await DevicePostAsync(web, secret, null, Contact);
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal(Private, answer.CacheControl);
        Assert.Empty(answer.SetCookies);
        var device = answer.Json.GetProperty("id").GetGuid();
        Assert.Equal(owner.Team, answer.Json.GetProperty("teamId").GetGuid());

        Assert.Equal(HttpStatusCode.Forbidden, (await DevicePostAsync(web, secret, device, ListFiles, FirstPage)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DevicePostAsync(web, secret, null, Init, file)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DevicePostAsync(web, secret, Guid.NewGuid(), Init, file)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DevicePostAsync(web, Secret.New(), device, Init, file)).Status);
        var mixed = await web.PostAsync(Init, file, cookie: browser.Cookie, mark: browser.Mark,
            dress: request => request.Headers.Add("Authorization", "Bearer " + secret.Text));
        Assert.Equal(HttpStatusCode.Forbidden, mixed.Status);
        Assert.Empty(storage.Starts);

        var browserStart = await web.PostAsync(Init, file, cookie: browser.Cookie, mark: browser.Mark);
        var browserId = browserStart.Json.GetProperty("id").GetGuid();
        var commit = JsonSerializer.Serialize(new { id = browserId });
        Assert.Equal(HttpStatusCode.Conflict, (await DevicePostAsync(web, secret, device, Commit, commit)).Status);
        Assert.Empty(storage.Commits);
        Assert.Equal(HttpStatusCode.OK, (await web.PostAsync(Commit, commit, cookie: browser.Cookie, mark: browser.Mark)).Status);

        // The team already has the bytes. Another device still has to supply them.
        var start = await DevicePostAsync(web, secret, device, Init, file);
        Assert.Equal("uploading", start.Json.GetProperty("status").GetString());
        var id = start.Json.GetProperty("id").GetGuid();
        Assert.NotEqual(browserId, id);
        Assert.Equal(start.Body, (await DevicePostAsync(web, secret, device, Init, file)).Body);
        Assert.Equal(2, storage.Starts.Count);
        var deviceCommit = JsonSerializer.Serialize(new { id });
        var done = await DevicePostAsync(web, secret, device, Commit, deviceCommit);
        Assert.Equal("stored", done.Json.GetProperty("status").GetString());
        Assert.Equal(done.Body, (await DevicePostAsync(web, secret, device, Commit, deviceCommit)).Body);
        Assert.Equal(2, storage.Commits.Count);
        Assert.Equal([(owner.Team, browserId), (owner.Team, (Guid?)id)], imports.Added); // the worker finds the second gone
        var listed = await web.PostAsync(ListFiles, FirstPage, cookie: browser.Cookie, mark: browser.Mark);
        Assert.Single(listed.Json.GetProperty("files").EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await web.PostAsync("/api/files/delete", commit, cookie: browser.Cookie, mark: browser.Mark)).Status);
        Assert.Equal(HttpStatusCode.OK, (await web.PostAsync("/api/files/purge", commit, cookie: browser.Cookie, mark: browser.Mark)).Status);
        Assert.Equal(HttpStatusCode.Gone, (await DevicePostAsync(web, secret, device, Init, file)).Status);
        Assert.Equal(2, storage.Starts.Count);
        Assert.DoesNotContain(web.Log.Lines, line => line.Message.Contains(secret.Text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailedAndExpiredIncomingObjectsFillTheSharedQuotaUntilRetentionEnds()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster, uploadsEnabled: true);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
        var owner = await EnrolAsync(site);
        var secret = Secret.New();
        await ApproveAsync(site, owner, Base64Url.EncodeToString(secret.Hash));
        var device = (await DevicePostAsync(web, secret, null, Contact)).Json.GetProperty("id").GetGuid();
        var session = await SignInAsync(web, site, owner);
        Task<WebAnswer> Browser(string path, string body) => web.PostAsync(path, body, cookie: session.Cookie, mark: session.Mark);
        Task<WebAnswer> Device(string path, string body) => DevicePostAsync(web, secret, device, path, body);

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
        foreach (var send in new Func<string, string, Task<WebAnswer>>[] { Browser, Device })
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

        await FailAsync(Browser);
        await FailAsync(Device);
        Assert.Equal((HttpStatusCode)413, (await Browser(Init, file)).Status);
        Assert.Equal((HttpStatusCode)413, (await Device(Init, file)).Status);

        await using var database = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        var jobs = new SystemDatabase(database);
        Assert.True(await DeviceCleanup.RunAsync(jobs, storage, Cancel));
        Assert.Empty(await jobs.DeviceCancellationsAsync(Cancel));
        Assert.Equal((HttpStatusCode)413, (await Browser(Init, file)).Status);
        Assert.Equal((HttpStatusCode)413, (await Device(Init, file)).Status);

        await Hand("""
            update team.raw_file set retain_until = now() - interval '1 hour' where team_id = @team and retain_until is not null;
            update team.device_upload set retain_until = now() - interval '1 hour' where team_id = @team and retain_until is not null
            """, ("team", owner.Team));
        var full = JsonSerializer.Serialize(new { name = "full.xrk", size = 200, sha256 = new string('c', 64), modifiedMs = 0 });
        Assert.Equal(HttpStatusCode.OK, (await Browser(Init, full)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Device(Init, file)).Status);
        Assert.True(await DeviceCleanup.RunAsync(jobs, storage, Cancel));
        Assert.Empty(await jobs.DeviceCancellationsAsync(Cancel));
    }

    [Fact]
    public async Task DeviceCanReplaceItsFailedReservationAndKeepCompletedBytes()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster, uploadsEnabled: true);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
        var owner = await EnrolAsync(site);
        var secret = Secret.New();
        var other = Secret.New();
        await ApproveAsync(site, owner, Base64Url.EncodeToString(secret.Hash));
        await ApproveAsync(site, owner, Base64Url.EncodeToString(other.Hash));
        var device = (await DevicePostAsync(web, secret, null, Contact)).Json.GetProperty("id").GetGuid();
        var otherDevice = (await DevicePostAsync(web, other, null, Contact)).Json.GetProperty("id").GetGuid();

        var file = FileBody("race.xrk");
        Task<WebAnswer> Send(string path, string body) => DevicePostAsync(web, secret, device, path, body);
        string CommitBody(WebAnswer answer) =>
            JsonSerializer.Serialize(new { id = answer.Json.GetProperty("id").GetGuid() });

        var start = await Send(Init, file);
        storage.DuringCommit = () => throw new UploadStorageFailed("provider unavailable");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Send(Commit, CommitBody(start))).Status);
        Assert.Equal(start.Body, (await Send(Init, file)).Body);
        storage.DuringCommit = () => throw new UploadNotReady();
        Assert.Equal(HttpStatusCode.Conflict, (await DevicePostAsync(web, other, otherDevice, Commit, CommitBody(start))).Status);
        Assert.Equal(start.Body, (await Send(Init, file)).Body);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Commit, CommitBody(start))).Status);

        var second = await Send(Init, file);
        Assert.NotEqual(start.Json.GetProperty("id").GetGuid(), second.Json.GetProperty("id").GetGuid());
        Assert.NotEqual(start.Json.GetProperty("url").GetString(), second.Json.GetProperty("url").GetString());
        storage.DuringCommit = () => throw new UploadMismatch();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Send(Commit, CommitBody(second))).Status);

        var third = await Send(Init, file);
        Assert.NotEqual(second.Json.GetProperty("id").GetGuid(), third.Json.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await Send(Commit, CommitBody(second))).Status);
        Assert.Equal(third.Body, (await Send(Init, file)).Body);

        await using var database = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        var jobs = new SystemDatabase(database);
        Assert.Equal(start.Json.GetProperty("url").GetString(), Assert.Single(storage.Cancelled));
        var pending = await jobs.DeviceCancellationsAsync(Cancel);
        Assert.Equal(second.Json.GetProperty("url").GetString(), Assert.Single(pending, item => item.SessionUrl is not null).SessionUrl);
        Assert.True(await DeviceCleanup.RunAsync(jobs, storage, Cancel));
        Assert.Empty(await jobs.DeviceCancellationsAsync(Cancel));

        storage.DuringCommit = null;
        var stored = await Send(Commit, CommitBody(third));
        Assert.Equal(HttpStatusCode.OK, stored.Status);
        Assert.Equal("stored", stored.Json.GetProperty("status").GetString());
        Assert.Equal(stored.Body, (await Send(Commit, CommitBody(third))).Body);
        Assert.Equal(stored.Body, (await Send(Init, file)).Body);
        Assert.Equal(3, storage.Starts.Count);
    }

    [Fact]
    public async Task RevocationDuringDeviceCommitBlocksPublicationAndTheJobCancelsTheSession()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster, uploadsEnabled: true);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
        var owner = await EnrolAsync(site);
        var secret = Secret.New();
        await ApproveAsync(site, owner, Base64Url.EncodeToString(secret.Hash));
        var device = (await DevicePostAsync(web, secret, null, Contact)).Json.GetProperty("id").GetGuid();
        var start = await DevicePostAsync(web, secret, device, Init, FileBody("race.xrk"));
        var id = start.Json.GetProperty("id").GetGuid();
        var body = JsonSerializer.Serialize(new { id });
        storage.DuringCommit = () => RevokeAsync(site, owner, device);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DevicePostAsync(web, secret, device, Commit, body)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DevicePostAsync(web, secret, null, Contact)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DevicePostAsync(web, secret, device, Commit, body)).Status);
        Assert.Single(storage.Commits);
        var browser = await SignInAsync(web, site, owner);
        var listed = await web.PostAsync(ListFiles, FirstPage, cookie: browser.Cookie, mark: browser.Mark);
        Assert.Empty(listed.Json.GetProperty("files").EnumerateArray());

        await using var database = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        var jobs = new SystemDatabase(database);
        storage.CancelFails = true;
        Assert.False(await DeviceCleanup.RunAsync(jobs, storage, Cancel));
        storage.CancelFails = false;
        Assert.True(await DeviceCleanup.RunAsync(jobs, storage, Cancel));
        Assert.Equal(start.Json.GetProperty("url").GetString(), Assert.Single(storage.Cancelled));
        Assert.Empty(await jobs.DeviceCancellationsAsync(Cancel));
    }
}
