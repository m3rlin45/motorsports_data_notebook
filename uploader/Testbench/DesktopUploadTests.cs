using Inferno.Uploader;
using System.Security.Cryptography;
using System.Net;
using System.Text.Json;
using InfernoCloud.Service;
using InfernoCloud.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

public sealed partial class WebApiTests
{
    private const string Bucket = "inferno-racing-staging-raw";
    private const string Local = "http://127.0.0.1:18736";

    // Only the transport connects to Testbench. Keep the production session URL checks.
    private sealed class LocalObjectStore() : DelegatingHandler(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
    })
    {
        public int Promoted;
        public int Started;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken cancel)
        {
            var url = req.RequestUri!;
            if (url.Host == "metadata.google.internal")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { access_token = "local-fixture" }),
                };
            }
            Assert.Equal("storage.googleapis.com", url.Host);
            req.RequestUri = new Uri(Local + url.PathAndQuery);
            if (req.Headers.Remove("Origin"))
                req.Headers.Add("Origin", Local);
            var reply = await base.SendAsync(req, cancel);
            if (url.AbsolutePath.StartsWith("/upload/") && req.Method == HttpMethod.Post)
            {
                Started++;
                if (reply.Headers.Location is { } location)
                    reply.Headers.Location = new Uri("https://storage.googleapis.com" + location.PathAndQuery);
            }
            if (url.AbsolutePath.Contains("/rewriteTo/") && req.Method == HttpMethod.Post && reply.IsSuccessStatusCode)
            {
                using var result = JsonDocument.Parse(await reply.Content.ReadAsStringAsync(cancel));
                if (result.RootElement.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True)
                    Promoted++;
            }
            return reply;
        }
    }

    [Fact]
    public async Task DesktopResumesAfterOfflineRestartAndLostChunkReply()
    {
        await World.DeployAsync(cluster, Cancel);
        using var storage = new LocalObjectStore();
        using var client = new HttpClient(storage);
        await using var site = new SignInSite(cluster, uploadsEnabled: true);
        await using var web = new WebSite(cluster, WebSite.Calling(site), svc => svc.AddSingleton<IUploadStorage>(new UploadStorage(client, Bucket, WebSite.Origin)));
        var owner = await EnrolAsync(site);
        var session = await SignInAsync(web, site, owner);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var folder = dir.CreateSubdirectory("RaceStudio").FullName;
            var state = Path.Combine(dir.FullName, "state.json");
            var queue = UploadQueue.Create(state, owner.Team, folder, false);
            var source = Directory.GetFiles(Environment.GetEnvironmentVariable("SOURCE_DIR")!, "*.xrz").Single();
            File.Copy(source, Path.Combine(folder, "test.xrz"));
            var secret = DeviceApproval.CreateSecret();
            var token = DeviceApproval.Bearer(secret);
            using var approval = new DeviceApproval(new Bridge(web) { Online = true });
            Assert.Null(await approval.ContactAsync(token, Cancel));
            await ApproveAsync(site, owner, DeviceApproval.PairingCode(secret));
            var grant = Assert.IsType<DeviceGrant>(await approval.ContactAsync(token, Cancel));
            Assert.Equal(owner.Team, grant.TeamId);
            var bridge = new Bridge(web);
            using var sender = new DeviceSender(token, grant, bridge);
            async Task StepUntil(Func<bool> done)
            {
                for (int i = 0; i < 35 && !done(); i++)
                {
                    await queue.RunOnceAsync(sender, true, Cancel);
                    if (done()) break;
                    await Task.Delay(1000, Cancel);
                }
                Assert.True(done(), string.Join(" ", bridge.Calls));
            }
            await StepUntil(() => bridge.OfflineSeen);
            queue = UploadQueue.Open(state, owner.Team);
            bridge.Online = true;
            await StepUntil(() => bridge.Dropped);
            queue = UploadQueue.Open(state, owner.Team);
            await StepUntil(() => storage.Promoted == 1);
            queue = UploadQueue.Open(state, owner.Team);
            var status = await queue.RunOnceAsync(sender, false, Cancel);
            Assert.Equal(1, status.Stored);
            Assert.Equal(1, storage.Started);
            Assert.Equal(1, storage.Promoted);
            Assert.Equal(1, bridge.FirstChunks);
            var list = await web.PostAsync("/api/files/list", "{\"before\":null}", cookie: session.Cookie, mark: session.Mark);
            var row = Assert.Single(list.Json.GetProperty("files").EnumerateArray());
            Assert.Equal("stored", row.GetProperty("status").GetString());
            Assert.Equal(new FileInfo(source).Length, row.GetProperty("size").GetInt64());
            using var local = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
            var bytes = await File.ReadAllBytesAsync(source, Cancel);
            var digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var key = Uri.EscapeDataString($"t/{owner.Team:D}/raw/{digest}");
            var stored = await local.GetByteArrayAsync($"{Local}/storage/v1/b/{Bucket}/o/{key}?alt=media", Cancel);
            Assert.True(bytes.AsSpan().SequenceEqual(stored));
            Assert.True(File.Exists(Path.Combine(folder, "test.xrz")));
            // Leave a second transfer open when the approval ends. Check that the job
            // cancels the provider session as well as retiring the database record.
            var credential = new Secret(token, SHA256.HashData(secret));
            var pending = await DevicePostAsync(web, credential, grant.Id, Init, FileBody("second.xrk"));
            Assert.Equal(HttpStatusCode.OK, pending.Status);
            var url = new Uri(pending.Json.GetProperty("url").GetString()!);
            Assert.Equal("storage.googleapis.com", url.Host);
            await RevokeAsync(site, owner, grant.Id);
            Assert.Null(await approval.ContactAsync(token, Cancel));
            await using var database = cluster.Service(TestCluster.Logins.Jobs, pool: InfernoCloud.Data.ConnectionBudget.Job);
            var jobs = new InfernoCloud.Data.SystemDatabase(database);
            Assert.True(await DeviceCleanup.RunAsync(jobs, new UploadStorage(client, Bucket, WebSite.Origin), Cancel));
            Assert.Empty(await jobs.DeviceCancellationsAsync(Cancel));
            using var probe = new ByteArrayContent([]);
            probe.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(100);
            using var gone = await local.PutAsync(Local + url.PathAndQuery, probe, Cancel);
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    // Use the in-process application for first-party requests. Preserve the device headers
    // and deliberately omit browser credentials. Storage requests must carry neither.
    private sealed class Bridge(WebSite web) : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
    {
        public bool Online, OfflineSeen, Dropped;
        public int FirstChunks;
        public List<string> Calls = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "staging.inferno.racing")
            {
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                if (!Online)
                {
                    OfflineSeen = true;
                    Calls.Add("offline");
                    throw new HttpRequestException();
                }
                Assert.True(uri.AbsolutePath is Contact or Init or Commit);
                var reply = await web.PostAsync(uri.AbsolutePath, await request.Content!.ReadAsStringAsync(cancel),
                    origin: null, header: null, dress: forwarded =>
                    {
                        foreach (var header in request.Headers)
                        {
                            forwarded.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        }
                    });
                Calls.Add(uri.AbsolutePath + " " + (int)reply.Status);
                return new HttpResponseMessage(reply.Status) { Content = new StringContent(reply.Body, System.Text.Encoding.UTF8, "application/json") };
            }
            Assert.Equal("storage.googleapis.com", uri.Host);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains(ApiRoutes.DeviceUpload.IdHeader));
            request.RequestUri = new Uri(Local + uri.PathAndQuery);
            var res = await base.SendAsync(request, cancel);
            var range = request.Content!.Headers.ContentRange!;
            Calls.Add($"{range} {(int)res.StatusCode}");
            if (range.From == 0)
            {
                FirstChunks++;
                if (!Dropped)
                {
                    Assert.Equal(308, (int)res.StatusCode);
                    Dropped = true;
                    res.Dispose();
                    throw new HttpRequestException();
                }
            }
            return res;
        }
    }
}
