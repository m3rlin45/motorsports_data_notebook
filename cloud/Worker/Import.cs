using InfernoCloud.Data;

namespace InfernoCloud.Worker;

/// <summary>
/// Takes one stored file into its team's dataset: parse, record, load, mark. Every step can be repeated,
/// so the queue may deliver a file twice. An exception is a failed attempt. A recording none of whose files
/// can be seen is removed (#1117): the queue is told of a deleted, restored or purged file as of a new one.
/// </summary>
public sealed class Import(WorkerDatabase database, RawLinks links, Parser parser, Warehouse warehouse)
{
    public async Task<string> RunAsync(Guid team, Guid file, CancellationToken cancel)
    {
        var ticket = Guid.CreateVersion7();
        var start = await database.StartAsync(team, file, cancel, ticket);
        if (start is not { Status: "parsing" or "parsed", Sha256: { } sha256 })
        {
            await RemoveLeavingAsync(team, cancel);
            return start.Status is null ? "gone" : "already " + start.Status;
        }

        // The ticket names the parser's one create-only upload. The database keeps that ID
        // on the first import of a fingerprint. A matching source reuses the earlier ID.
        var reply = await parser.ParseAsync(await links.ReadAsync(team, sha256, cancel), await links.WriteAsync(team, ticket, cancel), cancel);
        if (reply is ParserReply.Rejected rejected)
        {
            await database.EndAsync(team, file, "rejected", rejected.Reason, cancel, ticket);
            return "rejected";
        }

        var parsed = (ParserReply.Parsed)reply;
        if (await database.ParsedAsync(team, file, [parsed.Row], cancel, ticket) is not [var recording])
        {
            await warehouse.DeleteAsync(team, ticket, cancel);
            return "gone";
        }

        await warehouse.AcceptAsync(team, ticket, recording, cancel);
        if (await database.EndAsync(team, file, "loaded", null, cancel, ticket))
        {
            return "loaded";
        }

        await RemoveAsync(team, recording, cancel);
        return "gone";
    }

    /// <summary>
    /// Compares a team's recordings with what is stored. Removes what no recording keeps, and marks a recording
    /// that is not whole to be imported again.
    /// </summary>
    public async Task<(int Removed, int Missing)> CheckAsync(Guid team, CancellationToken cancel)
    {
        var (removed, missing) = (await RemoveLeavingAsync(team, cancel), 0);
        // In this order: whatever is expected was stored before the list is read.
        var expected = await database.StoredAsync(team, cancel);
        var stored = await warehouse.ListAsync(team, cancel);
        foreach (var recording in stored.Except(expected))
        {
            removed += await RemoveAsync(team, recording, cancel) ? 1 : 0;
        }

        // Repair missing recordings through the restore queue, one batch per pass.
        var children = expected.Except(stored).Order().Take(100).ToArray();
        if (children.Length > 0)
        {
            missing = await database.ReplayAsync(team, Guid.CreateVersion7(), children, cancel);
        }

        if (stored.Overlaps(expected))
        {
            await warehouse.PublishViewsAsync(team, cancel);
        }

        return (removed, missing);
    }

    private async Task<int> RemoveLeavingAsync(Guid team, CancellationToken cancel)
    {
        var removed = 0;
        foreach (var recording in await database.LeavingAsync(team, 1000, cancel))
        {
            removed += await RemoveAsync(team, recording, cancel) ? 1 : 0;
        }

        return removed;
    }

    private Task<bool> RemoveAsync(Guid team, Guid recording, CancellationToken cancel) =>
        database.RemoveAsync(team, recording, token => warehouse.RemoveAsync(team, recording, token), cancel);
}
