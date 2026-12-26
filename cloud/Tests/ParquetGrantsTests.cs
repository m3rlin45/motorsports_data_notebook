using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using InfernoCloud.Service;

namespace InfernoCloud.Tests;

public sealed class ParquetGrantsTests
{
    private sealed class Storage : HttpMessageHandler, IGoogleIdentity
    {
        public List<string> Signatures { get; } = [];
        public JsonObject Listing { get; } = [];
        public string? Listed { get; private set; }

        public Task<string> AccessTokenAsync(CancellationToken cancel) => Task.FromResult("access");
        public Task<string> IdentityTokenAsync(string audience, CancellationToken cancel) => throw new InvalidOperationException();
        public Task<string> EmailAsync(CancellationToken cancel) => throw new InvalidOperationException();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                Listed = request.RequestUri!.AbsoluteUri;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = GoogleApi.Json(Listing) };
            }

            Assert.Equal("https://iamcredentials.googleapis.com/v1/projects/-/serviceAccounts/parquet-reader%40example.iam.gserviceaccount.com:signBlob",
                request.RequestUri!.AbsoluteUri);
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            Signatures.Add(Encoding.UTF8.GetString(Convert.FromBase64String((string)body["payload"]!)));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"signedBlob":"q80="}""") };
        }
    }

    [Fact]
    public async Task SignatureCoversTheExactEscapedGetAndExpiry()
    {
        using var storage = new Storage();
        using var http = new HttpClient(storage);
        var grants = new ParquetGrants(new GoogleApi(http, storage), "example");
        var team = Guid.NewGuid();
        var recording = Guid.NewGuid();
        var url = new Uri(await grants.SampleAsync(team, recording, TestContext.Current.CancellationToken));
        var signed = Assert.Single(storage.Signatures).Split('\n');
        var path = $"/example-samples/t/{team:D}/parsed/samples/recording_id%3D{recording:D}/samples.parquet";
        Assert.Equal(path, url.AbsolutePath);
        var query = $"X-Goog-Algorithm=GOOG4-RSA-SHA256&X-Goog-Credential=parquet-reader%40example.iam.gserviceaccount.com%2F{signed[1][..8]}%2Fauto%2Fstorage%2Fgoog4_request"
            + $"&X-Goog-Date={signed[1]}&X-Goog-Expires=300&X-Goog-SignedHeaders=host";
        Assert.Equal($"?{query}&X-Goog-Signature=abcd", url.Query);
        var canonical = $"GET\n{path}\n{query}\nhost:storage.googleapis.com\n\nhost\nUNSIGNED-PAYLOAD";
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))), signed[3]);
    }

    [Fact]
    public async Task ValidateAllShardsBeforeSigningAny()
    {
        var cancel = TestContext.Current.CancellationToken;
        using var storage = new Storage();
        using var http = new HttpClient(storage);
        var grants = new ParquetGrants(new GoogleApi(http, storage), "example");
        var team = Guid.NewGuid();
        var selection = Guid.NewGuid();
        var prefix = $"t/{team:D}/selections/{selection:N}/";
        await Assert.ThrowsAsync<AttemptFailed>(() => grants.ExportAsync(prefix + "../", cancel));
        Assert.Null(storage.Listed);

        var first = prefix + "part-000000000000.parquet";
        var second = prefix + "part-000000000001.parquet";
        foreach (var tampered in new[] { "../" + second, prefix + "../part-000000000001.parquet", second + "?x", first, prefix + "part-000000000002.parquet" })
        {
            storage.Listing["items"] = new JsonArray(new JsonObject { ["name"] = first }, new JsonObject { ["name"] = tampered });
            await Assert.ThrowsAsync<AttemptFailed>(() => grants.ExportAsync(prefix, cancel));
        }
        storage.Listing["items"] = new JsonArray(new JsonObject { ["name"] = first }, new JsonObject { ["name"] = second });
        storage.Listing["nextPageToken"] = "more";
        await Assert.ThrowsAsync<AttemptFailed>(() => grants.ExportAsync(prefix, cancel));
        Assert.Empty(storage.Signatures);

        storage.Listing.Remove("nextPageToken");
        var links = await grants.ExportAsync(prefix, cancel);
        Assert.StartsWith($"https://storage.googleapis.com/storage/v1/b/example-selections/o?prefix={Uri.EscapeDataString(prefix)}&", storage.Listed, StringComparison.Ordinal);
        Assert.Equal(new[] { "/example-selections/" + first, "/example-selections/" + second }, links.Select(link => new Uri(link).AbsolutePath));
    }
}
