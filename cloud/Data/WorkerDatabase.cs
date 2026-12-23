namespace InfernoCloud.Data;

public sealed record ImportFile(string? Status, string? Sha256, long? Size);

public sealed record ParsedRecording(string Fingerprint, string? DeviceSerial, long? T0UtcMs, string ClockSource, long DurationMs, long Samples);

/// <summary>What the import worker does in the database (#437), by the guard's functions alone.</summary>
public sealed class WorkerDatabase(MainDatabase database)
{
    internal const string Role = "worker_role";

    public Task<ImportFile> StartAsync(Guid team, Guid file, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<ImportFile>(
            "select * from guard.import_start(@Team, @File)", new { Team = team, File = file }), cancel);

    public Task<Guid[]?> ParsedAsync(Guid team, Guid file, IReadOnlyList<ParsedRecording> recordings, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<Guid[]?>(
            "select guard.import_parsed(@Team, @File, @Fingerprints, @Serials, @StartsMs, @Clocks, @Durations, @Counts)",
            new
            {
                Team = team,
                File = file,
                Fingerprints = recordings.Select(one => one.Fingerprint).ToArray(),
                Serials = recordings.Select(one => one.DeviceSerial).ToArray(),
                StartsMs = recordings.Select(one => one.T0UtcMs).ToArray(),
                Clocks = recordings.Select(one => one.ClockSource).ToArray(),
                Durations = recordings.Select(one => one.DurationMs).ToArray(),
                Counts = recordings.Select(one => one.Samples).ToArray(),
            }), cancel);

    public Task<bool> EndAsync(Guid team, Guid file, string outcome, string? reason, CancellationToken cancel) =>
        database.InTransactionAsync(Role, tx => tx.WayInAsync<bool>(
            "select guard.import_end(@Team, @File, @Outcome, @Reason)", new { Team = team, File = file, Outcome = outcome, Reason = reason }), cancel);
}
