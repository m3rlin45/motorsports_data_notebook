using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfernoCloud.Data;

public sealed record ImportFile(string? Status, string? Sha256, long? Size);

public sealed record ParsedRecording(
    string Fingerprint, string? DeviceSerial, long? T0UtcMs, string ClockSource, long DurationMs, long Samples,
    DeclaredDetails Declared, string[]? ChannelNames = null, string[]? ChannelUnits = null
);

/// <summary>What someone typed into the logger or RaceStudio. Null where they typed nothing.</summary>
public sealed record DeclaredDetails(string? Driver, string? Vehicle, string? Venue, string? Series, string? Session, string? Comment);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(IReadOnlyList<ParsedRecording>))]
internal sealed partial class ParsedJson : JsonSerializerContext;

/// <summary>What the import worker does in the database (#437), by the guard's functions alone.</summary>
public sealed class WorkerDatabase(MainDatabase database)
{
    internal const string Role = "worker_role";

    public Task<ImportFile> StartAsync(Guid team, Guid file, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<ImportFile>(
            "select * from guard.import_start(@Team, @File)", new { Team = team, File = file }), cancel);

    public Task<Guid[]?> ParsedAsync(Guid team, Guid file, IReadOnlyList<ParsedRecording> recordings, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<Guid[]?>(
            "select guard.import_parsed(@Team, @File, @Parsed::jsonb)",
            new { Team = team, File = file, Parsed = JsonSerializer.Serialize(recordings, ParsedJson.Default.IReadOnlyListParsedRecording) }), cancel);

    public Task<bool> EndAsync(Guid team, Guid file, string outcome, string? reason, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<bool>(
            "select guard.import_end(@Team, @File, @Outcome, @Reason)", new { Team = team, File = file, Outcome = outcome, Reason = reason }), cancel);
}
