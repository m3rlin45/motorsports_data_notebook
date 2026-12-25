using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace InfernoCloud.Service;

public interface IUploadStorage
{
    Task<string> StartAsync(Guid teamId, Guid id, long size, CancellationToken cancel);
    Task CommitAsync(Guid teamId, Guid id, long size, string sha256, CancellationToken cancel);
    Task<bool> CancelEmptyAsync(Guid teamId, Guid id, string url, CancellationToken cancel);
    Task<DateTime?> IncomingRetentionAsync(Guid teamId, Guid id, CancellationToken cancel);
    Task CancelAsync(string url, CancellationToken cancel);
}

public sealed class UploadNotReady() : Exception("The incoming upload is not complete.");
public sealed class UploadMismatch() : Exception("The incoming file does not match the reserved size or SHA-256.");
public sealed class UploadStorageFailed(string message) : Exception(message);

/// <summary>
/// Server-opened Cloud Storage JSON resumable sessions (#436 D2). The caller supplies the
/// team and upload ID resolved by the database and keeps the incoming object until expiry
/// so that a successful promotion can be retried after a lost commit response.
/// </summary>
/// <remarks>
/// Use a direct HttpClient with redirects, cookies and automatic decompression disabled,
/// and without logging handlers or default credentials. The session URI is a credential.
/// </remarks>
public sealed partial class UploadStorage : IUploadStorage, IRawCleanupStorage
{
    public const string Variable = "INFERNO_RAW_BUCKET";

    private const string StorageHost = "storage.googleapis.com";
    private const string Storage = "https://" + StorageHost;
    private const string TokenAddress =
        "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token"
        + "?scopes=https://www.googleapis.com/auth/devstorage.read_write";

    private readonly HttpClient http;
    private readonly string bucket;
    private readonly string origin;
    private readonly string uploadPath;
    private readonly string objects;

    public UploadStorage(HttpClient http, string bucket, string origin)
    {
        if (
            bucket.Length is < 3 or > 63
            || !bucket.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_')
            || !char.IsAsciiLetterOrDigit(bucket[0])
            || !char.IsAsciiLetterOrDigit(bucket[^1])
        )
        {
            throw new ArgumentException("The raw bucket has an invalid name.", nameof(bucket));
        }

        if (
            !Uri.TryCreate(origin, UriKind.Absolute, out var site)
            || site.Scheme is not ("http" or "https")
            || site.GetLeftPart(UriPartial.Authority) != origin
            || site.UserInfo.Length != 0
        )
        {
            throw new ArgumentException("The upload origin is not an origin.", nameof(origin));
        }

        this.http = http;
        this.bucket = bucket;
        this.origin = origin;
        uploadPath = $"/upload/storage/v1/b/{bucket}/o";
        objects = $"/storage/v1/b/{bucket}/o/";
    }

    public async Task<string> StartAsync(Guid teamId, Guid id, long size, CancellationToken cancel)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        var name = Incoming(teamId, id);
        var token = await TokenAsync(cancel);
        using var request = Authorized(
            HttpMethod.Post,
            $"{Storage}{uploadPath}?uploadType=resumable&ifGenerationMatch=0&name={Uri.EscapeDataString(name)}",
            token
        );
        request.Headers.Add("Origin", origin);
        request.Headers.Add("X-Upload-Content-Type", "application/octet-stream");
        request.Headers.Add("X-Upload-Content-Length", size.ToString(CultureInfo.InvariantCulture));
        request.Content = ObjectMetadata();
        using var response = await SendAsync(request, cancel);
        RequireOk(response, "opening the upload");

        // GCS returns an absolute session URI. Inspect its scope before sharing it with the client.
        var location = response.Headers.Location;
        var session = SessionUri(location is { IsAbsoluteUri: true } ? location.AbsoluteUri : null, name);
        return session.AbsoluteUri;
    }

    public async Task CommitAsync(Guid teamId, Guid id, long size, string sha256, CancellationToken cancel)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        if (!IsSha256(sha256))
        {
            throw new ArgumentException("The SHA-256 must be 64 lowercase hex digits.", nameof(sha256));
        }

        var token = await TokenAsync(cancel);
        var incoming = Incoming(teamId, id);
        var source = await ObjectAsync(incoming, token, cancel) ?? throw new UploadNotReady();
        await VerifyAsync(incoming, source, size, sha256, token, cancel);

        var raw = RawName(teamId, sha256);
        var rewrite =
            $"{ObjectUrl(incoming)}/rewriteTo/b/{bucket}/o/{Uri.EscapeDataString(raw)}"
            + $"?sourceGeneration={source.Generation}&ifSourceGenerationMatch={source.Generation}&ifGenerationMatch=0";
        string? rewriteToken = null;
        do
        {
            var address = rewriteToken is null ? rewrite : $"{rewrite}&rewriteToken={Uri.EscapeDataString(rewriteToken)}";
            using var request = Authorized(HttpMethod.Post, address, token);
            request.Content = ObjectMetadata();
            using var response = await SendAsync(request, cancel);
            if (response.StatusCode == HttpStatusCode.PreconditionFailed)
            {
                // A concurrent upload or a lost response may already have created the destination.
                // Verify its bytes too. A source precondition failure alone cannot prove promotion.
                var existing = await ObjectAsync(raw, token, cancel)
                    ?? throw new UploadStorageFailed("The source changed during promotion.");
                try
                {
                    await VerifyAsync(raw, existing, size, sha256, token, cancel);
                }
                catch (UploadMismatch)
                {
                    throw new UploadStorageFailed("The existing raw object does not match its expected bytes.");
                }

                return;
            }

            RequireOk(response, "promoting the upload");
            using var result = await ReadJsonAsync(response, cancel);
            if (result.RootElement.ValueKind == JsonValueKind.Object && result.RootElement.TryGetProperty("done", out var done))
            {
                if (done.ValueKind == JsonValueKind.True)
                {
                    if (
                        result.RootElement.TryGetProperty("resource", out var resource)
                        && ParseObject(resource, raw).Size == size
                    )
                    {
                        return;
                    }

                    throw new UploadStorageFailed("Storage returned invalid promotion metadata.");
                }

                if (done.ValueKind == JsonValueKind.False && StringOf(result.RootElement, "rewriteToken") is { Length: > 0 } next)
                {
                    rewriteToken = next;
                    continue;
                }
            }

            throw new UploadStorageFailed("Storage returned an invalid promotion result.");
        } while (true);
    }

    public async Task CancelAsync(string url, CancellationToken cancel)
    {
        // The session URI authorizes cancellation without a bearer token.
        using var request = new HttpRequestMessage(HttpMethod.Delete, SessionUri(url))
        {
            Content = new ByteArrayContent([]),
        };
        using var response = await SendAsync(request, cancel);
        if ((int)response.StatusCode is not (200 or 499 or 404 or 410))
        {
            throw new UploadStorageFailed($"Storage answered {(int)response.StatusCode} to cancellation.");
        }
    }

    public async Task<bool> CancelEmptyAsync(Guid teamId, Guid id, string url, CancellationToken cancel)
    {
        // A final PUT can win between the failed commit's GET and cancellation.
        // Within the reservation window the two-day lifecycle cannot have run yet.
        await CancelAsync(url, cancel);
        return await ObjectAsync(Incoming(teamId, id), await TokenAsync(cancel), cancel) is null;
    }

    public async Task<DateTime?> IncomingRetentionAsync(Guid teamId, Guid id, CancellationToken cancel)
    {
        using var timeout = Deadline(cancel);
        var token = await TokenAsync(timeout.Token);
        var name = Incoming(teamId, id);
        // Check live first so a concurrent lifecycle delete cannot hide the object
        // between reads. Create-only uploads have a single generation per reservation.
        return await DeadlineAsync(name, token, false, timeout.Token)
            ?? await DeadlineAsync(name, token, true, timeout.Token);
    }

    private async Task<DateTime?> DeadlineAsync(string name, string token, bool deleted, CancellationToken cancel)
    {
        var field = deleted ? "hardDeleteTime" : "timeCreated";
        var address = $"{Storage}{objects.TrimEnd('/')}?prefix={Uri.EscapeDataString(name)}"
            + $"&maxResults=1&fields=kind,items(bucket,name,{field}),nextPageToken";
        using var request = Authorized(HttpMethod.Get, deleted ? address + "&softDeleted=true" : address, token);
        using var response = await SendAsync(request, cancel);
        RequireOk(response, "listing incoming objects");
        using var result = await ReadJsonAsync(response, cancel);
        var root = result.RootElement;
        if (StringOf(root, "kind") != "storage#objects" || root.TryGetProperty("nextPageToken", out _))
        {
            throw new UploadStorageFailed("Incomplete incoming object list.");
        }

        if (!root.TryGetProperty("items", out var items) || items.ValueKind == JsonValueKind.Array && items.GetArrayLength() == 0)
        {
            return null;
        }

        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() != 1
            || StringOf(items[0], "bucket") != bucket || StringOf(items[0], "name") != name
            || StringOf(items[0], field) is not { } timestamp || !timestamp.EndsWith('Z')
            || !items[0].GetProperty(field).TryGetDateTime(out var instant) || instant > DateTime.MaxValue.AddDays(-16))
        {
            throw new UploadStorageFailed("Unexpected incoming object metadata.");
        }

        // Two days to lifecycle deletion, then fourteen days of soft delete.
        // Lifecycle processing can lag. A still-live object has its full
        // soft-delete window ahead of it even if already eligible for deletion.
        if (deleted)
        {
            return instant;
        }

        var minimum = DateTime.UtcNow.AddDays(14);
        var planned = instant.AddDays(16);
        return planned < minimum ? minimum : planned;
    }

    private static string Incoming(Guid teamId, Guid id) => $"incoming/{teamId:D}/{id:D}";

    private string ObjectUrl(string name) => $"{Storage}{objects}{Uri.EscapeDataString(name)}";

    private static StringContent ObjectMetadata() =>
        new("""{"contentType":"application/octet-stream","cacheControl":"no-transform"}""", Encoding.UTF8, "application/json");

#if DEBUG
    public Uri ValidateLocalSession(string url) => SessionUri(url);
#endif

    private Uri SessionUri(string? url, string? expectedName = null)
    {
        if (
            !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.Host != StorageHost
            || !uri.IsDefaultPort
            || uri.UserInfo.Length != 0
            || uri.Fragment.Length != 0
            || uri.AbsolutePath != uploadPath
        )
        {
            throw new UploadStorageFailed("Storage supplied an invalid upload session.");
        }

        var query = QueryHelpers.ParseQuery(uri.Query);
        if (
            query.Any(pair => pair.Value.Count != 1 || pair.Key is not ("upload_id" or "uploadType" or "name" or "ifGenerationMatch"))
            || !query.TryGetValue("upload_id", out var uploadId)
            || string.IsNullOrEmpty(uploadId[0])
            || !query.TryGetValue("uploadType", out var type)
            || type[0] != "resumable"
            || (query.TryGetValue("ifGenerationMatch", out var generation) && generation[0] != "0")
            || (query.TryGetValue("name", out var name) && !IsIncomingName(name[0], expectedName))
        )
        {
            throw new UploadStorageFailed("Storage supplied an invalid upload session.");
        }

        return uri;
    }

    private static bool IsIncomingName(string? name, string? expectedName)
    {
        if (expectedName is not null)
        {
            return name == expectedName;
        }

        return name?.Split('/') is ["incoming", var teamId, var id]
            && Guid.TryParseExact(teamId, "D", out _)
            && Guid.TryParseExact(id, "D", out _);
    }

    private async Task<string> TokenAsync(CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, TokenAddress);
        request.Headers.Add("Metadata-Flavor", "Google");
        using var response = await SendAsync(request, cancel);
        RequireOk(response, "obtaining a token");
        using var result = await ReadJsonAsync(response, cancel);
        return StringOf(result.RootElement, "access_token") is { Length: > 0 and <= 4096 } token
            && token.All(c => c is > ' ' and <= '~')
            ? token
            : throw new UploadStorageFailed("The metadata server returned no token.");
    }

    private sealed record StoredObject(string Generation, long Size);

    private async Task<StoredObject?> ObjectAsync(string name, string token, CancellationToken cancel)
    {
        using var request = Authorized(HttpMethod.Get, $"{ObjectUrl(name)}?fields=bucket,name,generation,size", token);
        using var response = await SendAsync(request, cancel);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        RequireOk(response, "reading object metadata");
        using var result = await ReadJsonAsync(response, cancel);
        return ParseObject(result.RootElement, name);
    }

    private StoredObject ParseObject(JsonElement value, string name)
    {
        if (
            StringOf(value, "bucket") != bucket
            || StringOf(value, "name") != name
            || StringOf(value, "generation") is not { } generation
            || !ulong.TryParse(generation, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            || number == 0
            || !long.TryParse(StringOf(value, "size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size)
        )
        {
            throw new UploadStorageFailed("Storage returned invalid object metadata.");
        }

        return new StoredObject(number.ToString(CultureInfo.InvariantCulture), size);
    }

    private async Task VerifyAsync(string name, StoredObject source, long size, string sha256, string token, CancellationToken cancel)
    {
        if (source.Size != size)
        {
            throw new UploadMismatch();
        }

        using var request = Authorized(HttpMethod.Get, $"{ObjectUrl(name)}?alt=media&generation={source.Generation}&ifGenerationMatch={source.Generation}", token);
        // Ask for the actual stored bytes, including for an object marked as gzip-encoded.
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        using var response = await SendAsync(request, cancel);
        RequireOk(response, "reading object bytes");
        if (response.Content.Headers.ContentLength is { } length && length != size)
        {
            throw new UploadMismatch();
        }

        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancel);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long read = 0;
            int count;
            while ((count = await body.ReadAsync(buffer, cancel)) != 0)
            {
                if (count > size - read)
                {
                    throw new UploadMismatch();
                }

                read += count;
                hash.AppendData(buffer, 0, count);
            }

            if (read != size || Convert.ToHexStringLower(hash.GetHashAndReset()) != sha256)
            {
                throw new UploadMismatch();
            }
        }
        catch (Exception failed) when (ProviderFailure(failed, cancel))
        {
            throw new UploadStorageFailed("Storage could not finish reading the object bytes.");
        }
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string address, string token)
    {
        var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        }
        catch (Exception failed) when (ProviderFailure(failed, cancel))
        {
            // Never include request URLs, provider messages or bodies: a session URI is a credential.
            throw new UploadStorageFailed("The storage service could not be reached.");
        }
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancel);
            return await JsonDocument.ParseAsync(body, cancellationToken: cancel);
        }
        catch (Exception failed) when (ProviderFailure(failed, cancel))
        {
            throw new UploadStorageFailed("The storage service returned an unreadable response.");
        }
    }

    private static bool ProviderFailure(Exception failed, CancellationToken cancel) =>
        failed is HttpRequestException or IOException or JsonException
        || (failed is OperationCanceledException && !cancel.IsCancellationRequested);

    private static void RequireOk(HttpResponseMessage response, string operation)
    {
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new UploadStorageFailed($"The storage service answered {(int)response.StatusCode} while {operation}.");
        }
    }

    private static string? StringOf(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
}
