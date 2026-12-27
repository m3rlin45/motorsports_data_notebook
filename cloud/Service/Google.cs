using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace InfernoCloud.Service;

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

/// <summary>Google's JSON APIs as the program's own account.</summary>
public sealed class GoogleApi(HttpClient http, IGoogleIdentity identity)
{
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string address, HttpContent? body, CancellationToken cancel, string? etag = null, bool headersOnly = false)
    {
        using var request = new HttpRequestMessage(method, address) { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await identity.AccessTokenAsync(cancel));
        if (etag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        }

        return await http.SendAsync(request, headersOnly ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, cancel);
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
