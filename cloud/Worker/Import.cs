using InfernoCloud.Data;

namespace InfernoCloud.Worker;

/// <summary>
/// Takes one stored file into its team's dataset: parse, record, load, mark. Every step replaces what an
/// earlier attempt left, so the queue may deliver a file twice. An exception is a failed attempt.
/// </summary>
public sealed class Import(WorkerDatabase database, RawLinks links, Parser parser, Warehouse warehouse)
{
    public async Task<string> RunAsync(Guid team, Guid file, CancellationToken cancel)
    {
        var start = await database.StartAsync(team, file, cancel);
        if (start is not { Status: "parsing" or "parsed", Sha256: { } sha256 })
        {
            return start.Status is null ? "gone" : "already " + start.Status;
        }

        var reply = await parser.ParseAsync(await links.ToAsync(team, sha256, cancel), cancel);
        if (reply is ParserReply.Rejected rejected)
        {
            await database.EndAsync(team, file, "rejected", rejected.Reason, cancel);
            return "rejected";
        }

        var parsed = (ParserReply.Parsed)reply;
        if (await database.ParsedAsync(team, file, [parsed.Row], cancel) is not [var recording])
        {
            return "gone";
        }

        // No car until a logger can be assigned to one (#438).
        await warehouse.LoadAsync(team, recording, parsed, null, cancel);
        return await database.EndAsync(team, file, "loaded", null, cancel) ? "loaded" : "gone";
    }
}
