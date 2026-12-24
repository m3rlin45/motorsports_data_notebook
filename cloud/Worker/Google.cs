using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using InfernoCloud.Service;

namespace InfernoCloud.Worker;

/// <summary>An attempt that another may finish. The message is logged, so it never holds a link, a token or a reply.</summary>
public sealed class AttemptFailed(string message) : Exception(message);

public interface IGoogleIdentity
{
    Task<string> AccessTokenAsync(CancellationToken cancel);
    Task<string> IdentityTokenAsync(string audience, CancellationToken cancel);
    Task<string> EmailAsync(CancellationToken cancel);
}

public sealed class MetadataIdentity(HttpClient http) : IGoogleIdentity
{
    private const string Account = "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/";

    public async Task<string> AccessTokenAsync(CancellationToken cancel) =>
        (string?)JsonNode.Parse(await AskAsync("token?scopes=https://www.googleapis.com/auth/cloud-platform", cancel))?["access_token"]
        ?? throw new AttemptFailed("The metadata server answered no token.");

    public Task<string> IdentityTokenAsync(string audience, CancellationToken cancel) =>
        AskAsync("identity?audience=" + Uri.EscapeDataString(audience), cancel);

    public Task<string> EmailAsync(CancellationToken cancel) => AskAsync("email", cancel);

    private async Task<string> AskAsync(string what, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Account + what);
        request.Headers.Add("Metadata-Flavor", "Google");
        using var reply = await http.SendAsync(request, cancel);
        return reply.IsSuccessStatusCode
            ? (await reply.Content.ReadAsStringAsync(cancel)).Trim()
            : throw new AttemptFailed($"The metadata server answered {(int)reply.StatusCode}.");
    }
}

/// <summary>Google's JSON APIs as the worker's own account.</summary>
public sealed class GoogleApi(HttpClient http, IGoogleIdentity identity)
{
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string address, HttpContent? body, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(method, address) { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await identity.AccessTokenAsync(cancel));
        return await http.SendAsync(request, cancel);
    }

    public async Task<JsonNode> JsonAsync(HttpMethod method, string address, JsonNode? body, string what, CancellationToken cancel)
    {
        using var reply = await SendAsync(method, address, body is null ? null : Json(body), cancel);
        return await ReadAsync(reply, what, cancel);
    }

    public static async Task<JsonNode> ReadAsync(HttpResponseMessage reply, string what, CancellationToken cancel) =>
        reply.IsSuccessStatusCode
            ? JsonNode.Parse(await reply.Content.ReadAsStringAsync(cancel)) ?? throw new AttemptFailed($"Google answered nothing to {what}.")
            : throw new AttemptFailed($"Google answered {(int)reply.StatusCode} to {what}.");

    public static StringContent Json(JsonNode body) => new(body.ToJsonString(), Encoding.UTF8, "application/json");
}

/// <summary>A link that reads one stored file for ten minutes (a V4 signed URL), which is all the parser is given.</summary>
public sealed class RawLinks(GoogleApi api, IGoogleIdentity identity, string bucket, TimeProvider clock)
{
    private const string Host = "storage.googleapis.com";

    public async Task<string> ToAsync(Guid team, string sha256, CancellationToken cancel)
    {
        var email = await identity.EmailAsync(cancel);
        var now = clock.GetUtcNow();
        var stamp = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var scope = $"{stamp[..8]}/auto/storage/goog4_request";
        var path = $"/{bucket}/{UploadStorage.RawName(team, sha256)}";
        var query = $"X-Goog-Algorithm=GOOG4-RSA-SHA256&X-Goog-Credential={Uri.EscapeDataString($"{email}/{scope}")}"
            + $"&X-Goog-Date={stamp}&X-Goog-Expires=600&X-Goog-SignedHeaders=host";
        var canonical = $"GET\n{path}\n{query}\nhost:{Host}\n\nhost\nUNSIGNED-PAYLOAD";
        var toSign = $"GOOG4-RSA-SHA256\n{stamp}\n{scope}\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var signed = await api.JsonAsync(
            HttpMethod.Post,
            $"https://iamcredentials.googleapis.com/v1/projects/-/serviceAccounts/{Uri.EscapeDataString(email)}:signBlob",
            new JsonObject { ["payload"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(toSign)) },
            "signing a link",
            cancel
        );
        var signature = (string?)signed["signedBlob"] ?? throw new AttemptFailed("Google answered no signature.");
        return $"https://{Host}{path}?{query}&X-Goog-Signature={Convert.ToHexStringLower(Convert.FromBase64String(signature))}";
    }
}
