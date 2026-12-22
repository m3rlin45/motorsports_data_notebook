using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Inferno.Uploader;

/// <summary>Device uploads. Every attempt starts with an authenticated reservation.</summary>
public sealed class DeviceSender : IFileSender, IDisposable
{
    private const string App = UploaderEnvironment.AppOrigin;
    private const string StorageHost = "storage.googleapis.com";
    private const string StoragePath = "/upload/storage/v1/b/" + UploaderEnvironment.StorageBucket + "/o";
    private const int ChunkSize = 8 * 1024 * 1024;
    private const long MaxSize = 256L * 1024 * 1024;

    private readonly string token;
    private readonly DeviceGrant grant;
    private readonly HttpClient http;

    public DeviceSender(string token, DeviceGrant grant) : this(token, grant, DeviceApproval.CreateHandler())
    {
    }

    /// <summary>Allows an offline test to substitute the HTTP handler.</summary>
    public DeviceSender(string token, DeviceGrant grant, HttpMessageHandler handler)
    {
        if (!DeviceApproval.ValidBearer(token))
            throw new ArgumentException("Invalid device credential.", nameof(token));
        if (grant is not { Valid: true })
            throw new ArgumentException("Invalid device grant.", nameof(grant));

        this.token = token;
        this.grant = grant;
        // An 8 MiB chunk can take several minutes on a slow track connection.
        http = new HttpClient(handler) { MaxResponseContentBufferSize = 16 * 1024, Timeout = TimeSpan.FromMinutes(15) };
    }

    public async Task<SendResult> SendAsync(Stream content, string name, long modifiedMs, string sha256, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            // The queue has already calculated the digest and holds the source open against writers.
            if (!content.CanSeek || !content.CanRead || !Valid(name, content.Length, modifiedMs, sha256))
            {
                return SendResult.Rejected;
            }

            var size = content.Length;
            var request = new UploadInit(name, size, sha256, modifiedMs);
            var answer = await PostAsync("init", JsonSerializer.SerializeToUtf8Bytes(request, UploadJson.Default.UploadInit), cancel);
            if (answer.Status == "stored" && answer.Url is null)
            {
                return SendResult.Stored;
            }

            if (answer.Status != "uploading" || !TrySession(answer.Url, answer.Id, out var session))
            {
                return SendResult.Retry;
            }

            await TransferAsync(content, size, session, cancel);
            var commit = new UploadCommit(answer.Id);
            var result = await PostAsync("commit", JsonSerializer.SerializeToUtf8Bytes(commit, UploadJson.Default.UploadCommit), cancel);
            return result.Id == answer.Id && result.Status == "stored" && result.Url is null
                ? SendResult.Stored
                : SendResult.Retry;
        }
        catch (TransferFailure failed)
        {
            return failed.Result;
        }
        catch (Exception failed) when (failed is HttpRequestException or IOException or JsonException
            || (failed is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            // Provider errors may contain the resumable URL or an echoed device credential.
            return SendResult.Retry;
        }
    }

    private static bool Valid(string name, long size, long modifiedMs, string sha256) =>
        size is > 0 and <= MaxSize
        && modifiedMs is >= -62135596800000 and <= 253402300799999
        && name.Length is > 4 and <= 255
        && !name.Any(c => char.IsControl(c) || c is '/' or '\\')
        && (name.EndsWith(".xrk", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".xrz", StringComparison.OrdinalIgnoreCase))
        && sha256.Length == 64 && sha256.All(char.IsAsciiHexDigitLower);

    private async Task<UploadAnswer> PostAsync(string operation, byte[] json, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{App}/api/upload/{operation}")
        {
            Content = new ByteArrayContent(json),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-Inferno-Device", grant.Id.ToString("D"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(100));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new TransferFailure((int)response.StatusCode switch
            {
                401 or 403 => SendResult.Revoked,
                413 => SendResult.QuotaExceeded,
                410 when operation == "init" => SendResult.Skipped,
                422 when operation == "commit" => SendResult.Retry,
                400 or 422 => SendResult.Rejected,
                _ => SendResult.Retry,
            });
        }

        await response.Content.LoadIntoBufferAsync(http.MaxResponseContentBufferSize, timeout.Token);
        var body = await response.Content.ReadAsByteArrayAsync(timeout.Token);
        var answer = JsonSerializer.Deserialize(body, UploadJson.Default.UploadAnswer);
        if (answer is null || answer.Id == Guid.Empty)
        {
            throw new TransferFailure(SendResult.Retry);
        }

        return answer;
    }

    private bool TrySession(string? address, Guid id, out Uri session)
    {
        session = null!;
        if (address is null || !address.StartsWith($"https://{StorageHost}{StoragePath}?", StringComparison.Ordinal)
            || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.Host != StorageHost
            || !uri.IsDefaultPort
            || uri.UserInfo.Length != 0
            || uri.Fragment.Length != 0
            || uri.AbsolutePath != StoragePath
            || uri.Query.Length < 2)
        {
            return false;
        }

        // A returned session is a scoped credential. Accept the same path and query
        // parameters as the server's GCS validator, with the configured bucket.
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var parameter in uri.Query[1..].Split('&'))
        {
            var pair = parameter.Split('=', 2);
            if (pair.Length != 2
                || pair[0] is not ("upload_id" or "uploadType" or "name" or "ifGenerationMatch")
                || !query.TryAdd(pair[0], Uri.UnescapeDataString(pair[1])))
            {
                return false;
            }
        }

        if (!query.TryGetValue("upload_id", out var uploadId) || uploadId.Length == 0
            || uploadId.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
            || !query.TryGetValue("uploadType", out var uploadType) || uploadType != "resumable"
            || (query.TryGetValue("ifGenerationMatch", out var generation) && generation != "0")
            || (query.TryGetValue("name", out var name) && !IsIncomingName(name, id)))
        {
            return false;
        }

        session = uri;
        return true;
    }

    private bool IsIncomingName(string name, Guid id) => name == $"incoming/{grant.TeamId:D}/{id:D}";

    private async Task TransferAsync(Stream content, long size, Uri session, CancellationToken cancel)
    {
        // Probe first, including after a restart or lost final chunk response.
        var progress = await PutAsync(session, size, null, [], 0, cancel);
        if (progress is null)
            return;
        long offset = progress.Value;
        var buffer = new byte[Math.Min(size - offset, ChunkSize)];
        while (offset < size)
        {
            var count = (int)Math.Min(size - offset, ChunkSize);
            content.Position = offset;
            await content.ReadExactlyAsync(buffer.AsMemory(0, count), cancel);
            var next = await PutAsync(session, size, offset, buffer, count, cancel);
            if (next is null)
                return;
            if (next <= offset || next > offset + count)
            {
                throw new TransferFailure(SendResult.Retry);
            }

            offset = next.Value;
        }
    }

    private async Task<long?> PutAsync(Uri session, long size, long? offset, byte[] buffer, int count, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, session)
        {
            Content = new ByteArrayContent(buffer, 0, count),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentRange = offset is { } start
            ? new ContentRangeHeaderValue(start, start + count - 1, size)
            : new ContentRangeHeaderValue(size);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        // A 308 with no Location is the GCS incomplete-upload protocol, never a redirect.
        if (response.Headers.Contains("Location"))
        {
            throw new TransferFailure(SendResult.Retry);
        }

        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created)
        {
            return size;
        }

        if ((int)response.StatusCode == 308)
        {
            if (!response.Headers.TryGetValues("Range", out var values))
            {
                return 0;
            }

            if (values.ToArray() is [var range] && range.StartsWith("bytes=0-", StringComparison.Ordinal)
                && long.TryParse(range.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var last)
                && last >= 0 && last < size - 1)
            {
                return last + 1;
            }
        }

        // A lost final response can also leave a dead session. Proceed to commit
        // so the API verifies the completed object or retires the reservation.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            return null;
        throw new TransferFailure(SendResult.Retry);
    }

    public void Dispose() => http.Dispose();

    private sealed class TransferFailure(SendResult result) : Exception
    {
        public SendResult Result { get; } = result;
    }
}

internal sealed record UploadInit(string Name, long Size, string Sha256, long ModifiedMs);
internal sealed record UploadCommit(Guid Id);
internal sealed record UploadAnswer([property: JsonRequired] Guid Id, [property: JsonRequired] string Status, string? Url);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(UploadInit))]
[JsonSerializable(typeof(UploadCommit))]
[JsonSerializable(typeof(UploadAnswer))]
[JsonSerializable(typeof(DeviceGrant))]
internal sealed partial class UploadJson : JsonSerializerContext { }
