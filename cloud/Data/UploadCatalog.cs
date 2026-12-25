using System.Text.Json.Serialization;

namespace InfernoCloud.Data;

/// <summary>A raw file in the request's team, with a session only while its uploader can use it.</summary>
public sealed record RawUpload(
    Guid Id,
    string Sha256,
    long Size,
    string Name,
    long? ModifiedMs,
    Guid Person,
    DateTime CreatedAt,
    DateTime ExpiresAt,
    string State,
    string? SessionUrl,
    DateTime? StoredAt = null,
    string? Reason = null
);

public sealed record UploadReservation(string Status, RawUpload? Upload = null);

public sealed record RawFileSummary(Guid Id, string Name, long Size, string Status, string Uploader, DateTime CreatedAt, DateTime? StoredAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? DeletedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Import = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTime? RecordedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? DurationMs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Venue = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Vehicle = null);

public sealed record RawFilePage(IReadOnlyList<RawFileSummary> Files, Guid? Next);

public static class UploadCatalog
{
    private const int FilePageSize = 25;

    public static bool CanReadFiles(TeamRequest request) => !request.Scoped;

    public static bool CanDelete(TeamRequest request) =>
        !request.Scoped && request.Role is "owner" or "admin" or "engineer";

    public static bool CanPurge(TeamRequest request) =>
        !request.Scoped && request.Role is "owner" or "admin";

    public static bool CanUpload(TeamRequest request) =>
        !request.Scoped && request.Role is "owner" or "admin" or "engineer" or "driver";

    public static async Task<UploadReservation> ReserveAsync(
        TeamRequest request, string sha256, long size, string name, long? modifiedMs, long quotaBytes, bool reimport = false
    )
    {
        if (!CanUpload(request))
        {
            return new("forbidden");
        }

        if (size <= 0 || quotaBytes < 0 || name.Length is < 1 or > 255 ||
            sha256.Length != 64 || !sha256.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            return new("conflict");
        }

        // The anchor lock is shared by reservation and state changes. The quota is the sum of
        // immutable originals and unexpired reservations, examined after acquiring the lock.
        await request.ReadOneAsync(TeamSql.LockUploads, None.Value);
        await request.RunAsync(TeamSql.ExpireRawUpload, new RawHash(sha256));
        var purged = await request.ReadOneAsync(TeamSql.WasPurged, new RawHash(sha256));
        if (purged.Purged && !reimport)
        {
            return new("purged");
        }

        var found = await request.ReadOptionalAsync(TeamSql.RawUploadByHash, new RawHashForPerson(sha256, request.Person));
        if (found is not null)
        {
            if (found.Size != size)
            {
                return new("conflict");
            }

            return found.State is "deleted" or "refused"
                ? new(found.State, found)
                : new(found.State == "stored" ? "exists" : "reserved", found);
        }

        var available = await request.ReadOneAsync(TeamSql.RawQuota, new RawQuotaRequest(size, quotaBytes));
        if (!available.Allowed)
        {
            return new("quota");
        }

        var now = DateTime.UtcNow;
        var id = Guid.CreateVersion7();
        await request.RunAsync(TeamSql.ReserveRawUpload, new RawReservation(id, sha256, size, name, modifiedMs, request.Person, now, now.AddHours(24)));
        return new("reserved", await request.ReadOneAsync(TeamSql.RawUploadByHash, new RawHashForPerson(sha256, request.Person)));
    }

    public static Task<RawUpload?> ReadAsync(TeamRequest request, Guid id) =>
        CanUpload(request)
            ? request.ReadOptionalAsync(TeamSql.ReadRawUpload, new RawAccess(id, request.Person))
            : Task.FromResult<RawUpload?>(null);

    public static async Task<RawFilePage?> ListAsync(TeamRequest request, Guid? before, bool deleted = false)
    {
        if (!CanReadFiles(request) || deleted && !CanDelete(request))
        {
            return null;
        }

        var rows = await request.ReadAsync(TeamSql.ListRawFiles, new RawPageAt(request.Person, before, deleted));
        var files = rows.Take(FilePageSize).ToList();
        return new RawFilePage(files, rows.Count > FilePageSize ? files[^1].Id : null);
    }

    public static async Task<string> ChangeFileAsync(TeamRequest request, Guid id, string action)
    {
        if (!CanDelete(request) || action == "purge" && !CanPurge(request))
        {
            return "forbidden";
        }

        await request.ReadOneAsync(TeamSql.LockUploads, None.Value);
        var at = new RawFileAt(id);
        var changed = action switch
        {
            "delete" => await request.RunAsync(TeamSql.DeleteRawFile, at),
            "restore" => await request.RunAsync(TeamSql.RestoreRawFile, at),
            "purge" => await PurgeAsync(),
            // The worker takes a failed import up again when it is queued. A refused file stays refused.
            "retry" => await request.ReadOptionalAsync(TeamSql.FailedImport, at) is null ? 0 : 1,
            _ => 0,
        };
        return changed == 1 ? "ok" : "missing";

        async Task<int> PurgeAsync()
        {
            var file = await request.ReadOptionalAsync(TeamSql.LifecycleFile, at);
            if (file is null)
            {
                return 0;
            }

            var removed = await request.RunAsync(TeamSql.PurgeRawFile, at);
            await request.RunAsync(TeamSql.RememberPurge, new RawPurge(Guid.CreateVersion7(), file.Sha256));
            return removed;
        }
    }

    /// <summary>The uploaders that sent files, for whoever may delete all of one's.</summary>
    public static async Task<IReadOnlyList<SendingUploader>?> UploadersAsync(TeamRequest request) =>
        CanPurge(request) ? await request.ReadAsync(TeamSql.UploadersWithFiles, None.Value) : null;

    /// <summary>How many files an uploader sent since a time, or how many of them were deleted now.</summary>
    public static async Task<SentCount?> SentAsync(TeamRequest request, SentSince sent, bool delete)
    {
        if (!CanPurge(request))
        {
            return null;
        }

        if (!delete)
        {
            return await request.ReadOneAsync(TeamSql.CountSent, sent);
        }

        await request.ReadOneAsync(TeamSql.LockUploads, None.Value);
        return new SentCount(await request.RunAsync(TeamSql.DeleteSent, sent));
    }

    public static async Task<RawUpload?> AttachSessionAsync(TeamRequest request, Guid id, string sessionUrl)
    {
        if (!CanUpload(request))
        {
            return null;
        }

        await request.ReadOneAsync(TeamSql.LockUploads, None.Value);
        await request.RunAsync(TeamSql.AttachRawSession, new RawSession(id, request.Person, sessionUrl));
        return await ReadAsync(request, id);
    }

    public static async Task<RawUpload?> RetireAsync(TeamRequest request, Guid id)
    {
        if (!CanUpload(request))
        {
            return null;
        }

        await request.ReadOneAsync(TeamSql.LockUploads, None.Value);
        await request.RunAsync(TeamSql.RetireRawUpload, new RawAccess(id, request.Person));
        return await ReadAsync(request, id);
    }

    public static async Task<RawUpload?> MarkStoredAsync(TeamRequest request, Guid id)
    {
        if (!CanUpload(request))
        {
            return null;
        }

        await request.ReadOneAsync(TeamSql.LockUploads, None.Value);
        var changed = await request.RunAsync(TeamSql.StoreRawUpload, new RawAccess(id, request.Person));
        var file = await ReadAsync(request, id);
        if (changed == 1 && file is not null)
        {
            // Release the other uploaders' reservations before dropping the team lock.
            await request.RunAsync(TeamSql.ExpireRawUpload, new RawHash(file.Sha256, Stored: true));
            await request.RunAsync(TeamSql.ForgetPurge, new RawHash(file.Sha256));
        }

        return file;
    }
}
