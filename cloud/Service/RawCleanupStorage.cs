using System.Globalization;
using System.Net;
using System.Text.Json;

namespace InfernoCloud.Service;

public sealed record RawObject(Guid TeamId, string Sha256, ulong Generation, DateTimeOffset CreatedAt);

public sealed record RawObjectPage(IReadOnlyList<RawObject> Items, int InvalidCount, string? NextCursor);

public interface IRawCleanupStorage
{
    Task<RawObjectPage> ListRawAsync(string? cursor, int limit, CancellationToken cancel);
    Task<bool> RawExistsAsync(Guid teamId, string sha256, CancellationToken cancel);
    Task<bool> DeleteRawAsync(RawObject item, CancellationToken cancel);
}

public sealed partial class UploadStorage
{
    public Task<RawObjectPage> ListRawAsync(string? cursor, int limit, CancellationToken cancel) =>
        ListAsync("t/", "t/*/raw/*", cursor, limit, cancel);

    private async Task<RawObjectPage> ListAsync(string prefix, string glob, string? cursor, int limit, CancellationToken cancel)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 100);
        using var deadline = Deadline(cancel);
        var token = await TokenAsync(deadline.Token);
        var address = $"{Storage}/storage/v1/b/{bucket}/o?prefix={Uri.EscapeDataString(prefix)}&matchGlob={Uri.EscapeDataString(glob)}&maxResults={limit}"
            + "&fields=items(bucket,name,generation,timeCreated),nextPageToken";
        if (cursor is not null)
        {
            address += $"&pageToken={Uri.EscapeDataString(cursor)}";
        }

        using var request = Authorized(HttpMethod.Get, address, token);
        using var response = await SendAsync(request, deadline.Token);
        RequireOk(response, "listing originals");
        using var result = await ReadJsonAsync(response, deadline.Token);
        var root = result.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new UploadStorageFailed("Storage returned an invalid original listing.");
        }

        var items = new List<RawObject>();
        var invalid = 0;
        if (root.TryGetProperty("items", out var entries))
        {
            if (entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > limit)
            {
                throw new UploadStorageFailed("Storage returned an invalid original listing.");
            }

            foreach (var entry in entries.EnumerateArray())
            {
                if (ParseRaw(entry) is { } item)
                {
                    items.Add(item);
                }
                else
                {
                    invalid++;
                }
            }
        }

        return new RawObjectPage(items, invalid, NextCursor(root, cursor));
    }

    public async Task<bool> RawExistsAsync(Guid teamId, string sha256, CancellationToken cancel)
    {
        var name = RawName(teamId, sha256);
        var page = await ListAsync(name, name, null, 1, cancel);
        if (page.Items is [var item] && item.TeamId == teamId && item.Sha256 == sha256)
        {
            return true;
        }

        // Only a complete, empty page proves absence.
        if (page.Items.Count != 0 || page.InvalidCount != 0 || page.NextCursor is not null)
        {
            throw new UploadStorageFailed("Storage returned an incomplete or invalid original existence response.");
        }

        return false;
    }

    public async Task<bool> DeleteRawAsync(RawObject item, CancellationToken cancel)
    {
        ArgumentOutOfRangeException.ThrowIfZero(item.Generation);
        using var deadline = Deadline(cancel);
        var token = await TokenAsync(deadline.Token);
        var generation = item.Generation.ToString(CultureInfo.InvariantCulture);
        var address = $"{ObjectUrl(RawName(item.TeamId, item.Sha256))}?generation={generation}&ifGenerationMatch={generation}";
        using var request = Authorized(HttpMethod.Delete, address, token);
        using var response = await SendAsync(request, deadline.Token);
        return response.StatusCode switch
        {
            HttpStatusCode.NoContent or HttpStatusCode.NotFound => true,
            HttpStatusCode.PreconditionFailed => false,
            _ => throw new UploadStorageFailed($"The storage service answered {(int)response.StatusCode} while deleting an original."),
        };
    }

    private static string? NextCursor(JsonElement root, string? cursor)
    {
        var next = StringOf(root, "nextPageToken");
        if (root.TryGetProperty("nextPageToken", out _)
            && (next is not { Length: > 0 and <= 4096 } || next == cursor || !next.All(character => character is > ' ' and <= '~')))
        {
            throw new UploadStorageFailed("Storage returned an invalid original listing cursor.");
        }

        return next;
    }

    private static CancellationTokenSource Deadline(CancellationToken cancel)
    {
        // Bound the complete operation, including metadata authorization and reading JSON.
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        return deadline;
    }

    private RawObject? ParseRaw(JsonElement item)
    {
        if (StringOf(item, "bucket") != bucket
            || StringOf(item, "name")?.Split('/') is not ["t", var team, "raw", var hash]
            || !Guid.TryParseExact(team, "D", out var teamId)
            || team != teamId.ToString("D")
            || !IsSha256(hash)
            || !ulong.TryParse(StringOf(item, "generation"), NumberStyles.None, CultureInfo.InvariantCulture, out var generation)
            || generation == 0
            || !DateTimeOffset.TryParseExact(
                StringOf(item, "timeCreated"),
                "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var created
            ))
        {
            return null;
        }

        return new RawObject(teamId, hash, generation, created);
    }

    private static bool IsSha256(string hash) =>
        hash.Length == 64 && hash.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    private static string RawName(Guid teamId, string hash) =>
        IsSha256(hash) ? $"t/{teamId:D}/raw/{hash}" : throw new ArgumentException("The SHA-256 must be 64 lowercase hex digits.", nameof(hash));
}
