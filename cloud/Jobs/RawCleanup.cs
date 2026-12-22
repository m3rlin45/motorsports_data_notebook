using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Jobs;

public static class RawCleanup
{
    // At most 20 metadata checks and 20 conditional deletions, each with a three-second
    // deadline, leave time for upload cancellation and the other hourly sweeps.
    private const int Batch = 20;
    private static readonly TimeSpan OrphanAge = TimeSpan.FromHours(48);

    public static async Task<bool> RunAsync(SystemDatabase database, IRawCleanupStorage storage, TextWriter output, CancellationToken cancel)
    {
        var purged = true;
        try
        {
            var count = await database.PurgeExpiredFilesAsync(cancel);
            await output.WriteLineAsync($"raw purge: {count} expired catalog files.");
        }
        catch (DatabaseException)
        {
            purged = false;
            await output.WriteLineAsync("raw purge: catalog cleanup failed.");
        }

        var objects = await ScanObjectsAsync(database, storage, output, cancel);
        var catalog = await ScanCatalogAsync(database, storage, output, cancel);
        return purged && objects && catalog;
    }

    private static async Task<bool> ScanObjectsAsync(SystemDatabase database, IRawCleanupStorage storage, TextWriter output, CancellationToken cancel)
    {
        var removed = 0;
        var retained = 0;
        var changed = 0;
        var failed = 0;
        try
        {
            var cursor = await database.RawObjectCursorAsync(cancel);
            var page = await storage.ListRawAsync(cursor, Batch, cancel);
            var oldBefore = DateTimeOffset.UtcNow - OrphanAge;
            foreach (var item in page.Items)
            {
                try
                {
                    var result = await database.DeleteRawIfOrphanedAsync(
                        item.TeamId,
                        item.Sha256,
                        item.CreatedAt < oldBefore,
                        token => storage.DeleteRawAsync(item, token),
                        cancel
                    );
                    switch (result)
                    {
                        case RawCleanupResult.Deleted:
                            removed++;
                            await output.WriteLineAsync($"raw removed or gone: team {item.TeamId}, hash {item.Sha256}.");
                            break;
                        case RawCleanupResult.Retained:
                            retained++;
                            break;
                        case RawCleanupResult.Changed:
                            changed++;
                            break;
                    }
                }
                catch (Exception error) when (Failed(error, cancel))
                {
                    failed++;
                    await output.WriteLineAsync($"raw cleanup failed: team {item.TeamId}, hash {item.Sha256}.");
                }
            }

            // Advance even past failed deletions. They are visited on the next full pass.
            // An empty final page also resets the cursor for a new pass.
            await database.SaveRawObjectCursorAsync(page.NextCursor, cancel);
            await output.WriteLineAsync(
                $"raw objects: {removed} removed or gone, {retained} retained, {changed} changed, {page.InvalidCount} invalid, {failed} failed."
            );
            return failed == 0 && page.InvalidCount == 0;
        }
        catch (Exception error) when (Failed(error, cancel))
        {
            await output.WriteLineAsync("raw objects: listing or cursor update failed.");
            return false;
        }
    }

    private static async Task<bool> ScanCatalogAsync(SystemDatabase database, IRawCleanupStorage storage, TextWriter output, CancellationToken cancel)
    {
        var missing = 0;
        var failed = 0;
        try
        {
            var rows = await database.RawStoredBatchAsync(Batch, cancel);
            foreach (var row in rows)
            {
                try
                {
                    if (!await storage.RawExistsAsync(row.TeamId, row.Sha256, cancel) && await database.RawStoredStillPresentAsync(row, cancel))
                    {
                        missing++;
                        await output.WriteLineAsync($"raw missing: team {row.TeamId}, file {row.Id}.");
                    }
                }
                catch (Exception error) when (Failed(error, cancel))
                {
                    failed++;
                    await output.WriteLineAsync($"raw metadata check failed: team {row.TeamId}, file {row.Id}.");
                }
            }

            await database.SaveRawStoredCursorAsync(rows.Count < Batch ? null : rows[^1], cancel);
            await output.WriteLineAsync($"raw catalog: {rows.Count} checked, {missing} missing, {failed} failed.");
            return missing == 0 && failed == 0;
        }
        catch (Exception error) when (Failed(error, cancel))
        {
            await output.WriteLineAsync("raw catalog: batch or cursor update failed.");
            return false;
        }
    }

    private static bool Failed(Exception error, CancellationToken cancel) =>
        error is DatabaseException or UploadStorageFailed || (error is OperationCanceledException && !cancel.IsCancellationRequested);
}
