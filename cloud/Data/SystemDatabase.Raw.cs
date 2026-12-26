namespace InfernoCloud.Data;

public enum RawCleanupResult { Retained, Deleted, Changed }

public sealed record RawStoredFile(Guid TeamId, Guid Id, string Sha256);

public sealed partial class SystemDatabase
{
    public Task<int> PurgeRaceDataAsync(CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<int>("select guard.race_purge_due()", null), cancel);

    public Task<int> PurgeExpiredFilesAsync(CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<int>("select guard.raw_purge_due()", null), cancel);

    public Task<string?> RawObjectCursorAsync(CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<string?>("select guard.raw_object_cursor()", null), cancel);

    public Task SaveRawObjectCursorAsync(string? page, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<bool>("select guard.raw_save_page(@Page)", new { Page = page }), cancel);

    public Task SaveRawStoredCursorAsync(RawStoredFile? last, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<bool>("select guard.raw_save_position(@TeamId, @Id)",
            new { TeamId = last?.TeamId, Id = last?.Id }), cancel);

    public Task<IReadOnlyList<RawStoredFile>> RawStoredBatchAsync(int limit, CancellationToken cancel) =>
        database.InTransactionAsync<IReadOnlyList<RawStoredFile>>(Role, async tx =>
        {
            var batch = await tx.WayInAsync<StoredBatch>("select * from guard.raw_stored_batch(@Limit)", new { Limit = limit });
            return batch.Ids.Select((id, index) => new RawStoredFile(batch.TeamIds[index], id, batch.Hashes[index])).ToArray();
        }, cancel);

    public Task<string> ImportProgressAsync(CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<string>("select guard.import_progress()", null), cancel);

    /// <summary>Fails the imports that stopped part way and answers the files still waiting to be parsed or loaded, in team order within each round.</summary>
    public Task<IReadOnlyList<(Guid Team, Guid File)>> OverdueImportsAsync(int limit, CancellationToken cancel) =>
        database.InTransactionAsync<IReadOnlyList<(Guid Team, Guid File)>>(Role, async tx =>
        {
            var batch = await tx.WayInAsync<StoredBatch>("select * from guard.import_overdue(@Limit)", new { Limit = limit });
            return batch.TeamIds.Zip(batch.Ids).ToArray();
        }, cancel);

    /// <summary>The files whose import was given up on in the last hour or has waited for more than two.</summary>
    public Task<IReadOnlyList<(Guid Team, Guid File)>> TroubledImportsAsync(int limit, CancellationToken cancel) =>
        database.InTransactionAsync<IReadOnlyList<(Guid Team, Guid File)>>(Role, async tx =>
        {
            var batch = await tx.WayInAsync<StoredBatch>("select * from guard.import_troubled(@Limit)", new { Limit = limit });
            return batch.TeamIds.Zip(batch.Ids).ToArray();
        }, cancel);

    /// <summary>The teams with a recording to remove, and those whose storage is compared in this hour of the day.</summary>
    public Task<Guid[]> TeamsToCheckAsync(int hour, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<Guid[]>("select guard.recording_teams_due(@Hour)", new { Hour = hour }), cancel);

    private sealed class StoredBatch
    {
        public Guid[] TeamIds { get; init; } = [];
        public Guid[] Ids { get; init; } = [];
        public string[] Hashes { get; init; } = [];
    }

    public Task<bool> RawStoredStillPresentAsync(RawStoredFile file, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<bool>("select guard.raw_still_stored(@TeamId, @Id, @Sha256)", file), cancel);

    // The same team lock serializes reservation, restore, publication and deletion.
    // Only the conditional DELETE runs inside this transaction, never the bucket scan.
    public Task<RawCleanupResult> DeleteRawIfOrphanedAsync(Guid teamId, string sha256, bool olderThan48Hours,
        Func<CancellationToken, Task<bool>> delete, CancellationToken cancel) =>
        database.InTransactionAsync(Role, async tx =>
        {
            await tx.WaitAtMostAsync(LongestWait);
            if (!await tx.WayInAsync<bool>("select guard.raw_removable(@TeamId, @Sha256, @Old)",
                new { TeamId = teamId, Sha256 = sha256, Old = olderThan48Hours }))
            {
                return RawCleanupResult.Retained;
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            return await delete(deadline.Token) ? RawCleanupResult.Deleted : RawCleanupResult.Changed;
        }, cancel);
}
