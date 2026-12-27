using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Inferno.Uploader;

namespace Inferno.Client;

/// <summary>Why a call failed, in words that hold no credential.</summary>
/// <param name="status">What the service answered, or 0 where the service or its storage gave no usable answer.</param>
/// <param name="unread">Set where the service's answer was not JSON.</param>
public sealed class CallFailed(int status, string message, JsonException? unread = null) : Exception(message, unread)
{
    public int Status => status;
}

/// <summary>How an upload ended: stored, deleted, purged or refused, the last with the import's reason.</summary>
public sealed record Upload(string Status, Guid? Id, string? Reason);

/// <summary>The calls: a linked client's form to the services (infra/README.md), and an upload's bytes to storage.</summary>
public sealed class ServiceClient(Hosts hosts, HttpMessageHandler handler)
{
    private const int ChunkSize = 8 * 1024 * 1024;
    private const string Storage = "https://storage.googleapis.com/upload/storage/v1/b/" + UploaderEnvironment.StorageBucket + "/o?";

    private static readonly JsonSerializerOptions AnswersActedOn = new(JsonSerializerDefaults.Web);

    private readonly HttpClient http = new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

    public Hosts Hosts => hosts;

    /// <summary>A handler that follows no redirect and adds nothing to a request.</summary>
    public static SocketsHttpHandler CreateHandler() => new() { AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null };

    /// <summary>The answer's bytes as they were sent. The token goes to the services alone, and only as a bearer.</summary>
    public async Task<byte[]> PostAsync(string origin, string path, object body, string? token, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, origin + path) { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body)) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        using var answer = await SendAsync(request, TimeSpan.FromSeconds(100), cancel);
        var said = await answer.Content.ReadAsByteArrayAsync(cancel);
        var status = (int)answer.StatusCode;
        if (status == 200)
        {
            return said;
        }

        try
        {
            var error = JsonElement.Parse(said) is { ValueKind: JsonValueKind.Object } refusal && refusal.TryGetProperty("error", out var named) ? named.ToString() : "failed";
            throw new CallFailed(status, $"{error} (HTTP {status})");
        }
        catch (JsonException unread)
        {
            throw new CallFailed(status, $"failed (HTTP {status})", unread);
        }
    }

    /// <summary>Ends the link at the service. The caller then forgets it.</summary>
    public Task UnlinkAsync(Linked linked, CancellationToken cancel = default) =>
        PostAsync(hosts.SignIn, "/server/revoke", new { token = linked.Token }, token: null, cancel);

    /// <summary>Reserves the file, sends what storage does not have yet, and commits. Run again, it goes on from where it stopped.</summary>
    /// <param name="routes">The two routes, init and commit: inferno's come from its table of commands.</param>
    public async Task<Upload> UploadAsync(IReadOnlyList<string> routes, Linked linked, Stream content, string name, long modifiedMs, string sha256, CancellationToken cancel = default)
    {
        var upload = await CallAsync(routes[0], new { name, size = content.Length, sha256, modifiedMs });
        if (upload is { Status: "uploading", Id: { } id, Url: { } address })
        {
            if (!IsSession(address, id, linked.Team))
            {
                throw new CallFailed(0, "the service answered with an address that is not its storage's");
            }

            await TransferAsync(content, address, cancel);
            upload = await CallAsync(routes[1], new { id });
            if (upload.Status == "stored" && upload.Id != id)
            {
                throw new JsonException();
            }
        }

        return upload is { Status: "stored", Id: not null } or { Status: "deleted" or "purged" or "refused" }
            ? new(upload.Status, upload.Id, upload.Reason)
            : throw new JsonException();

        async Task<UploadAnswer> CallAsync(string route, object body) => Read<UploadAnswer>(await PostAsync(hosts.Web, route, body, linked.Token, cancel));
    }

    // Fields added to an answer later are passed over.
    internal static T Read<T>(byte[] answer) => JsonSerializer.Deserialize<T>(answer, AnswersActedOn) ?? throw new JsonException();

    // The address is a credential for one object. The rules are the server's own (UploadStorage.SessionUri), for this file and this build's bucket.
    private static bool IsSession(string address, Guid id, Guid? team)
    {
        // The parsed address must be the same text: "..", a port or a user would change it.
        if (!address.StartsWith(Storage, StringComparison.Ordinal) || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || uri.GetLeftPart(UriPartial.Path) + "?" != Storage || uri.Fragment.Length != 0)
        {
            return false;
        }

        var query = new Dictionary<string, string>();
        foreach (var parameter in address[Storage.Length..].Split('&'))
        {
            if (parameter.Split('=', 2) is not [("upload_id" or "uploadType" or "name" or "ifGenerationMatch") and var key, var value]
                || !query.TryAdd(key, Uri.UnescapeDataString(value)))
            {
                return false;
            }
        }

        return query.GetValueOrDefault("upload_id") is { Length: > 0 } session && !session.Any(each => char.IsWhiteSpace(each) || char.IsControl(each))
            && query.GetValueOrDefault("uploadType") == "resumable"
            && query.GetValueOrDefault("ifGenerationMatch", "0") == "0"
            && (!query.TryGetValue("name", out var name)
                || name.Split('/') is ["incoming", var owner, var file] && file == $"{id:D}"
                && (team is null ? Guid.TryParseExact(owner, "D", out _) : owner == $"{team:D}"));
    }

    // After it, only the commit says whether the file is stored.
    private async Task TransferAsync(Stream content, string address, CancellationToken cancel)
    {
        // The first PUT carries nothing and asks how far an earlier run got.
        var size = content.Length;
        var stored = await PutAsync(address, new ContentRangeHeaderValue(size), default, cancel);
        var buffer = new byte[Math.Min(size, ChunkSize)];
        while (stored is { } start && start < size)
        {
            var chunk = buffer.AsMemory(0, (int)Math.Min(size - start, buffer.Length));
            content.Position = start;
            await content.ReadExactlyAsync(chunk, cancel);
            stored = await PutAsync(address, new ContentRangeHeaderValue(start, start + chunk.Length - 1, size), chunk, cancel);
            if (stored <= start || stored > start + chunk.Length)
            {
                throw Interrupted("answered with no progress");
            }
        }
    }

    // How many bytes storage has, or null where the session is dead, which a lost last answer also leaves.
    private async Task<long?> PutAsync(string address, ContentRangeHeaderValue range, ReadOnlyMemory<byte> chunk, CancellationToken cancel)
    {
        // A desk's web server passes the bytes on, as it does the page's.
        var desk = hosts == Hosts.Local;
        using var request = new HttpRequestMessage(HttpMethod.Put, desk ? $"{hosts.Web}/local-storage" : address) { Content = new ReadOnlyMemoryContent(chunk) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentRange = range;
        if (desk)
        {
            request.Headers.Add("X-Inferno-Upload-Session", address);
        }

        using var answer = await SendAsync(request, TimeSpan.FromMinutes(15), cancel);
        switch ((int)answer.StatusCode)
        {
            case var status when answer.Headers.Contains("Location"):
                throw Interrupted($"answered HTTP {status} with another address");
            case 200 or 201:
                return range.Length;
            case 404 or 410 or 499:
                return null;
            case 308:
                if (!answer.Headers.TryGetValues("Range", out var got))
                {
                    return 0;
                }

                return string.Join(',', got) is var text && text.StartsWith("bytes=0-", StringComparison.Ordinal)
                    && long.TryParse(text.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var last) && last < range.Length - 1
                    ? last + 1
                    : throw Interrupted("answered with no progress");
            case var status:
                throw Interrupted($"answered HTTP {status}");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, TimeSpan limit, CancellationToken cancel)
    {
        using var late = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        late.CancelAfter(limit);
        try
        {
            return await http.SendAsync(request, late.Token);
        }
        catch (Exception failed) when (failed is HttpRequestException or IOException || failed is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            // Not the exception's own words, which could hold an upload's address.
            throw request.Method == HttpMethod.Put ? Interrupted("could not be reached") : new CallFailed(0, "the service could not be reached");
        }
    }

    private static CallFailed Interrupted(string why) => new(0, $"storage {why}. Run the upload again to resume it");

    // A stored file's address is a credential too: no more than its status, id and reason leaves here.
    private sealed record UploadAnswer(Guid? Id, string? Status, string? Url, string? Reason);
}
