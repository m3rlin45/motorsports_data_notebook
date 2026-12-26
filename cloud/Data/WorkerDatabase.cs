using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfernoCloud.Data;

public sealed record ImportFile(string? Status, string? Sha256, long? Size);

public sealed record ParsedRecording(
    string Fingerprint, string? DeviceSerial, long? T0UtcMs, string ClockSource, long DurationMs, long Samples,
    DeclaredDetails Declared, string[]? ChannelNames = null, string[]? ChannelUnits = null, RecordedPeriod[]? Periods = null
);

public sealed record RecordedPeriod(long StartMs, long LimitMs, int Proof);

/// <summary>What someone typed into the logger or RaceStudio. Null where they typed nothing.</summary>
public sealed record DeclaredDetails(string? Driver, string? Vehicle, string? Venue, string? Series, string? Session, string? Comment);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(IReadOnlyList<ParsedRecording>))]
internal sealed partial class ParsedJson : JsonSerializerContext;

/// <summary>What the import worker does in the database (#437), by the guard's functions alone.</summary>
public sealed class WorkerDatabase(MainDatabase database)
{
    internal const string Role = "worker_role";

    public Task<ImportFile> StartAsync(Guid team, Guid file, CancellationToken cancel, Guid? ticket = null) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<ImportFile>(
            "select * from guard.import_start(guard.import_scope(@Team, @Ticket), @File)", new { Team = team, Ticket = ticket, File = file }), cancel);

    public Task<Guid[]?> ParsedAsync(Guid team, Guid file, IReadOnlyList<ParsedRecording> recordings, CancellationToken cancel, Guid? ticket = null) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<Guid[]?>(
            "select guard.import_parsed(guard.import_scope(@Team, @Ticket), @File, @Parsed::jsonb)",
            new { Team = team, Ticket = ticket, File = file, Parsed = JsonSerializer.Serialize(recordings, ParsedJson.Default.IReadOnlyListParsedRecording) }), cancel);

    public Task<bool> EndAsync(Guid team, Guid file, string outcome, string? reason, CancellationToken cancel, Guid? ticket = null) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<bool>(
            "select guard.import_end(guard.import_scope(@Team, @Ticket), @File, @Outcome, @Reason)", new { Team = team, Ticket = ticket, File = file, Outcome = outcome, Reason = reason }), cancel);

    /// <summary>The recordings with no file left to see, which are to be removed.</summary>
    public Task<Guid[]> LeavingAsync(Guid team, int limit, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<Guid[]>(
            "select guard.recording_leaving(@Team, @Limit)", new { Team = team, Limit = limit }), cancel);

    /// <summary>The recordings whose Parquet has to be in storage.</summary>
    public Task<Guid[]> StoredAsync(Guid team, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<Guid[]>("select guard.recording_stored(@Team)", new { Team = team }), cancel);

    public Task<int> ReplayAsync(Guid team, Guid batch, Guid[] children, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<int>("select guard.import_replay(@Team, @Batch, @Children)",
            new { Team = team, Batch = batch, Children = children }), cancel);

    public Task<bool> MissingAsync(Guid team, Guid recording, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<bool>(
            "select guard.recording_missing(@Team, @Recording)", new { Team = team, Recording = recording }), cancel);

    /// <summary>
    /// Removes a recording none of whose files can be seen. The team lock is held until its Parquet is gone, so a
    /// file restored meanwhile is imported after it.
    /// </summary>
    public Task<bool> RemoveAsync(Guid team, Guid recording, Func<CancellationToken, Task> delete, CancellationToken cancel) =>
        database.InTransactionAsync(Role, async tx =>
        {
            var named = new { Team = team, Recording = recording };
            if (!await tx.WayInAsync<bool>("select guard.recording_removable(@Team, @Recording)", named))
            {
                return false;
            }

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            await delete(deadline.Token);
            return await tx.WayInAsync<bool>("select guard.recording_removed(@Team, @Recording)", named);
        }, cancel);
}
