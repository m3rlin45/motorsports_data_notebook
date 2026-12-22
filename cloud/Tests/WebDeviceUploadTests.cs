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
        await using var site = new SignInSite(cluster);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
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
        var listed = await web.PostAsync(ListFiles, FirstPage, cookie: browser.Cookie, mark: browser.Mark);
        Assert.Single(listed.Json.GetProperty("files").EnumerateArray());
        Assert.DoesNotContain(web.Log.Lines, line => line.Message.Contains(secret.Text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RevocationDuringDeviceCommitBlocksPublicationAndTheJobCancelsTheSession()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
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
