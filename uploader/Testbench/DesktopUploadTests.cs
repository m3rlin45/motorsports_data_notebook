using Inferno.Client;
using Inferno.Uploader;
using System.Security.Cryptography;
using System.Net;
using System.Text.Json;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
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
        using var provider = new HttpClient(storage);
        await using var site = new SignInSite(cluster, uploadsEnabled: true);
        await using var web = new WebSite(cluster, WebSite.Calling(site), svc => svc.AddSingleton<IUploadStorage>(new UploadStorage(provider, Bucket, WebSite.Origin)));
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
            var bridge = new Bridge(site, web) { Online = true };
            var client = new ServiceClient(Hosts.Built, bridge);
            var linking = new Linking(client, "Track laptop", Linking.Uploader);
            var fragment = System.Web.HttpUtility.ParseQueryString(new Uri(linking.Address).Fragment[1..]);
            var begun = await site.BeginAsync();
            var signed = await site.FinishAsync(begun.Ceremony, owner.Key.Assert(begun.Options, SignInSite.Origin));
            var pass = (await site.TeamAsync(signed.Json.GetProperty("pass").GetString()!, owner.Team)).Json.GetProperty("pass").GetString();
            var approved = await site.PostAsync(SignInApi.LinkClientPath, JsonSerializer.Serialize(
                new { pass, challenge = fragment["challenge"], name = fragment["name"], readOnly = false, kind = fragment["kind"] }));
            var linked = Assert.IsType<Linked>(await linking.RedeemAsync(approved.Json.GetProperty("paste").GetString(), Cancel));
            Assert.Equal(owner.Team, linked.Team);
            var sender = new LinkedSender(client, linked);
            bridge.Online = false;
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
            // Ended, it stops the queue at the next file.
            await client.UnlinkAsync(linked, Cancel);
            File.WriteAllBytes(Path.Combine(folder, "second.xrk"), [1, 2, 3]);
            await StepUntil(() => bridge.Calls[^1] == Init + " 401");
            Assert.True((await queue.RunOnceAsync(sender, false, Cancel)).Revoked);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    // Use the in-process services for first-party requests. Storage requests must carry no credential.
    private sealed class Bridge(SignInSite site, WebSite web) : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
    {
        public bool Online, OfflineSeen, Dropped;
        public int FirstChunks;
        public List<string> Calls = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "auth.staging.inferno.racing")
                return await new HttpMessageInvoker(site.Handler()).SendAsync(request, cancel);
            if (uri.Host == "staging.inferno.racing")
            {
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                if (!Online)
                {
                    OfflineSeen = true;
                    Calls.Add("offline");
                    throw new HttpRequestException();
                }
                Assert.True(uri.AbsolutePath is Init or Commit);
                var reply = await new HttpMessageInvoker(web.Handler()).SendAsync(request, cancel);
                Calls.Add(uri.AbsolutePath + " " + (int)reply.StatusCode);
                return reply;
            }
            Assert.Equal("storage.googleapis.com", uri.Host);
            Assert.Null(request.Headers.Authorization);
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
