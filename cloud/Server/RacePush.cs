using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using WebPush;

namespace InfernoCloud.Server;

// No payload: the worker needs only a wake-up. Never pass the capability
// URL through IHttpClientFactory (whose default handlers log request URIs).
public sealed partial class RacePush(HttpMessageHandler handler, string? resource, string contact) : IDisposable
{
    private const string Metadata = "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes=https://www.googleapis.com/auth/cloud-platform";
    private readonly HttpClient client = new(handler) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 16 * 1024 };
    private readonly SemaphoreSlim loading = new(1, 1);
    private VapidDetails? key;
    private DateTimeOffset refresh;

    public static HttpMessageHandler Handler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ActivityHeadersPropagator = null,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

    [GeneratedRegex(@"\Aprojects/[a-z][a-z0-9-]{4,28}[a-z0-9]/secrets/[A-Za-z0-9_-]{1,255}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SecretName();

    // Match the entire spelling before URI parsing. Neither a URL with userinfo
    // nor an alternate port, query, encoded slash or redirect can select a host.
    [GeneratedRegex(@"\Ahttps://(?:fcm\.googleapis\.com/(?:fcm/send|wp)/|updates\.push\.services\.mozilla\.com/wpush/v[12]/|web\.push\.apple\.com/)[A-Za-z0-9_:-]{8,2048}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PushService();

    private async Task<VapidDetails?> KeyAsync(CancellationToken cancel)
    {
        if (resource == null || !SecretName().IsMatch(resource)) return null;
        await loading.WaitAsync(cancel);
        try
        {
            if (DateTimeOffset.UtcNow < refresh) return key;
            refresh = DateTimeOffset.UtcNow.AddSeconds(30);
            key = null;
            using var metadata = new HttpRequestMessage(HttpMethod.Get, Metadata);
            metadata.Headers.Add("Metadata-Flavor", "Google");
            using var access = await GetAsync(metadata, cancel);
            using var fetch = new HttpRequestMessage(HttpMethod.Get, $"https://secretmanager.googleapis.com/v1/{resource}/versions/latest:access");
            fetch.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.RootElement.GetProperty("access_token").GetString() ?? throw new FormatException());
            using var secret = await GetAsync(fetch, cancel);
            using var pair = JsonDocument.Parse(secret.RootElement.GetProperty("payload").GetProperty("data").GetBytesFromBase64());
            var candidate = new VapidDetails(contact, pair.RootElement.GetProperty("publicKey").GetString(), pair.RootElement.GetProperty("privateKey").GetString());
            using var signer = new WebPushClient(client);
            signer.SetVapidDetails(candidate);
            key = candidate;
            refresh = DateTimeOffset.UtcNow.AddMinutes(10);
            return key;
        }
        finally { loading.Release(); }
    }

    private async Task<JsonDocument> GetAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        using var result = await client.SendAsync(request, cancel);
        result.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(cancel));
    }

    public async Task<string?> PublicKeyAsync(CancellationToken cancel)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            return (await KeyAsync(deadline.Token))?.PublicKey;
        }
        catch (Exception) { return null; }
    }

    public async Task<bool> TryAlertAsync(string status, string? endpoint, CancellationToken cancel)
    {
        if (status != "conflict" || endpoint == null || !PushService().IsMatch(endpoint)) return false;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            if (await KeyAsync(deadline.Token) is not { } details) return false;
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent([]) };
            // WebPush exposes the compact ES256 JWT in its legacy WebPush header.
            // Send it with its key in the modern RFC 8292 authorization scheme.
            var audience = request.RequestUri!.GetLeftPart(UriPartial.Authority);
            var headers = VapidHelper.GetVapidHeaders(audience, details.Subject, details.PublicKey, details.PrivateKey);
            var jwt = headers["Authorization"].Split(' ', 2)[1];
            request.Headers.Authorization = new AuthenticationHeaderValue("vapid", $"t={jwt}, k={details.PublicKey}");
            request.Headers.Add("TTL", "300");
            request.Headers.Add("Topic", "race-conflict");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception) { return false; }
    }

    public void Dispose()
    {
        loading.Dispose();
        client.Dispose();
    }
}
