using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace InfernoCloud.Cli;

/// <summary>What a command ends with, for a script to tell the failures apart.</summary>
public enum Exit
{
    Done = 0,
    Refused = 1,
    Usage = 2,
    SignedOut = 3,
    Unavailable = 4,
}

/// <summary>Why a command failed, in words that hold no credential.</summary>
public sealed class Failed(Exit exit, string message) : Exception(message)
{
    public Exit Exit => exit;
}

/// <summary>The calls: a linked client's form to the services (infra/README.md), and an upload's bytes to storage.</summary>
public sealed class ServiceClient(Hosts hosts, HttpMessageHandler handler)
{
    private const int ChunkSize = 8 * 1024 * 1024;

    private readonly HttpClient http = new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>The answer's bytes as they were sent. The token goes to the services alone, and only as a bearer.</summary>
    public async Task<byte[]> PostAsync(string origin, string path, object body, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, origin + path) { Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body)) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        using var answer = await SendAsync(request, TimeSpan.FromSeconds(100));
        var said = await answer.Content.ReadAsByteArrayAsync();
        var status = (int)answer.StatusCode;
        return status == 200
            ? said
            : throw new Failed(status is 401 ? Exit.SignedOut : status is >= 400 and < 500 and not (408 or 429) ? Exit.Refused : Exit.Unavailable, $"{ErrorIn(said)} (HTTP {status})");
    }

    /// <summary>Sends what storage does not have yet. After it, only the commit says whether the file is stored.</summary>
    public async Task TransferAsync(Stream content, string address)
    {
        if (!address.StartsWith(Hosts.Storage, StringComparison.Ordinal))
        {
            throw new Failed(Exit.Unavailable, "the service answered with an address that is not its storage's");
        }

        // The first PUT carries nothing and asks how far an earlier run got.
        var size = content.Length;
        var stored = await PutAsync(address, new ContentRangeHeaderValue(size), default);
        var buffer = new byte[Math.Min(size, ChunkSize)];
        while (stored is { } start && start < size)
        {
            var chunk = buffer.AsMemory(0, (int)Math.Min(size - start, buffer.Length));
            content.Position = start;
            await content.ReadExactlyAsync(chunk);
            stored = await PutAsync(address, new ContentRangeHeaderValue(start, start + chunk.Length - 1, size), chunk);
            if (stored <= start || stored > start + chunk.Length)
            {
                throw Interrupted("answered with no progress");
            }
        }
    }

    // How many bytes storage has, or null where the session is dead, which a lost last answer also leaves.
    private async Task<long?> PutAsync(string address, ContentRangeHeaderValue range, ReadOnlyMemory<byte> chunk)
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

        using var answer = await SendAsync(request, TimeSpan.FromMinutes(15));
        switch ((int)answer.StatusCode)
        {
            case 200 or 201:
                return range.Length;
            case 404 or 410 or 499:
                return null;
            case 308 when !answer.Headers.Contains("Location"):
                if (!answer.Headers.TryGetValues("Range", out var got))
                {
                    return 0;
                }

                return string.Join(',', got) is var text && text.StartsWith("bytes=0-", StringComparison.Ordinal)
                    && long.TryParse(text.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var last)
                    ? last + 1
                    : throw Interrupted("answered with no progress");
            case var status:
                throw Interrupted($"answered HTTP {status}");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, TimeSpan limit)
    {
        using var late = new CancellationTokenSource(limit);
        try
        {
            return await http.SendAsync(request, late.Token);
        }
        catch (Exception failed) when (failed is HttpRequestException or IOException or OperationCanceledException)
        {
            // Not the exception's own words, which could hold an upload's address.
            throw request.Method == HttpMethod.Put ? Interrupted("could not be reached") : new Failed(Exit.Unavailable, "the service could not be reached");
        }
    }

    private static Failed Interrupted(string why) => new(Exit.Unavailable, $"storage {why}. Run the upload again to resume it");

    // An answer that is not JSON is not the service's, and reads as one the command does not know.
    private static string ErrorIn(byte[] said) =>
        JsonElement.Parse(said) is { ValueKind: JsonValueKind.Object } body && body.TryGetProperty("error", out var error) ? Printer.Clean(error.ToString()) : "failed";
}
