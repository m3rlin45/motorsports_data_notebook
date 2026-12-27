using InfernoCloud.Data;
using InfernoCloud.Service;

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

        // The first import of a fingerprint keeps the ticket as the recording ID.
        var reply = await parser.ParseAsync(await links.ReadAsync(team, sha256, cancel),
            await links.WriteAsync(RecordingFiles.Samples(team, ticket), cancel),
            await links.WriteAsync(RecordingFiles.Laps(team, ticket), cancel), cancel);
        if (reply is ParserReply.Rejected rejected)
        {
            await database.EndAsync(team, file, "rejected", rejected.Reason, cancel, ticket);
            return "rejected";
        }

        var row = ((ParserReply.Parsed)reply).Row;
        var laps = await warehouse.VerifyAsync(team, ticket, row.Fingerprint, cancel);
        row = row with { Periods = Proposals(laps, row) };
        if (await database.ParsedAsync(team, file, [row], cancel, ticket) is not [var recording])
        {
            await warehouse.DeleteAsync(team, ticket, cancel);
            return "gone";
        }

        await warehouse.AcceptAsync(team, ticket, recording, row.Fingerprint, laps, cancel);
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
        foreach (var recording in stored.Samples.Union(stored.Laps).Except(expected))
        {
            removed += await RemoveAsync(team, recording, cancel) ? 1 : 0;
        }

        // Repair missing recordings through the restore queue, one batch per pass.
        var complete = stored.Samples.Intersect(stored.Laps).ToHashSet();
        var children = expected.Except(complete).Order().Take(100).ToArray();
        if (children.Length > 0)
        {
            missing = await database.ReplayAsync(team, Guid.CreateVersion7(), children, cancel);
        }

        if (complete.Overlaps(expected))
        {
            await warehouse.PublishViewsAsync(team, cancel);
        }

        return (removed, missing);
    }

    // Native logger labels suggest intervals for review. Only a verified speed trace can prove an edge.
    internal static RecordedPeriod[] Proposals(LoggerLap[] laps, ParsedRecording row)
    {
        if (row.T0UtcMs == null || row.DurationMs >= 315_576_000_000) return [];
        var periods = new List<RecordedPeriod>();
        for (var i = 0; i < laps.Length; i++)
        {
            var first = laps[i];
            while (i + 1 < laps.Length && first.Session == laps[i + 1].Session && laps[i].Kind != "in"
                && laps[i + 1].Kind != "out" && laps[i].EndMs == laps[i + 1].StartMs) i++;
            var start = Math.Max(0, first.StartMs);
            var end = Math.Min(row.DurationMs + 1, laps[i].EndMs);
            if (start >= end || periods.Count >= 256 || periods.Count > 0 && start < periods[^1].LimitMs) return [];
            periods.Add(new(start, end, 0));
        }

        return [.. periods];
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
