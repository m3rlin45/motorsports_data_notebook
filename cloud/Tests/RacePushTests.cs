using System.Net;
using System.Text.Json;
using InfernoCloud.Server;
using WebPush;

namespace InfernoCloud.Tests;

public sealed class RacePushTests
{
    private const string Endpoint = "https://web.push.apple.com/example_token";

    [Fact]
    public async Task OnlyAConflictGoesToTheProviderAndItsEmptyBodyDisclosesNothing()
    {
        var transport = new Transport();
        using var push = new RacePush(transport, "projects/test-project/secrets/test", "https://example.com");
        foreach (var path in new[]{Endpoint+"?key=x",Endpoint+"#bad","http://web.push.apple.com/token_value",
            "https://web.push.apple.com@untrusted.example/abcdefgh","https://127.0.0.1/abc12345","https://web.push.apple.com:443/example_token"})
            Assert.False(await push.TryAlertAsync("conflict", path, CancellationToken.None));
        Assert.False(await push.TryAlertAsync("stored", Endpoint, CancellationToken.None));
        Assert.False(await push.TryAlertAsync("denied", Endpoint, CancellationToken.None));
        Assert.Empty(transport.Sent);
        Assert.Equal(transport.Keys.PublicKey, await push.PublicKeyAsync(CancellationToken.None));
        Assert.True(await push.TryAlertAsync("conflict", Endpoint, CancellationToken.None));
        Assert.False(await push.TryAlertAsync("conflict", Endpoint, CancellationToken.None));
        Assert.True(transport.Signed);
        Assert.Equal([0, 0], transport.Lengths);
        Assert.Equal(4, transport.Sent.Count);
        Assert.Equal(Endpoint, transport.Sent[^1]);
    }

    private sealed class Transport : HttpMessageHandler
    {
        public VapidDetails Keys { get; } = VapidHelper.GenerateVapidKeys();
        public List<string> Sent { get; } = [];
        public bool Signed { get; private set; }
        public List<int> Lengths { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Sent.Add(request.RequestUri!.AbsoluteUri);
            switch (request.RequestUri.Host)
            {
                case "metadata.google.internal":
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"test"}""") };
                case "secretmanager.googleapis.com":
                    var data = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { publicKey = Keys.PublicKey, privateKey = Keys.PrivateKey }));
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { payload = new { data } })) };
                case "web.push.apple.com":
                    Lengths.Add((await request.Content!.ReadAsByteArrayAsync(cancel)).Length);
                    Signed = request.Headers.GetValues("Authorization").Single().StartsWith("vapid ", StringComparison.OrdinalIgnoreCase);
                    return new HttpResponseMessage(Lengths.Count == 1 ? HttpStatusCode.Created : HttpStatusCode.Gone);
                default: throw new InvalidOperationException();
            }
        }
    }
}
