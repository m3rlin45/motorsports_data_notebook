using System.Reflection;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Jobs;

public static class JobRun
{
    public static async Task<int> RunAsync(string[] args, Func<MainDatabase?> open, TextWriter output, TextWriter error, CancellationToken cancel, IUploadStorage? storage = null, IRawCleanupStorage? rawStorage = null, IImportQueue? imports = null)
    {
        if (args is not ["run"])
        {
            await error.WriteLineAsync("usage: InfernoCloud.Jobs run");
            return 2;
        }

        await using var database =
            open()
            ?? throw new InvalidOperationException(
                $"No database: {DatabaseSettings.InstanceVariable} is not set. The job runs only where the environment has one."
            );

        var commit = typeof(SystemDatabase)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .First(attribute => attribute.Key == "Commit")
            .Value;
        await output.WriteLineAsync($"run: commit {commit}.");

        var runner = new SystemDatabase(database);
        var swept = await runner.SweepAsync(cancel);
        foreach (var kind in swept)
        {
            await output.WriteLineAsync($"sweep: {kind}");
        }

        var cleared = await runner.ClearAddressesAsync(cancel);
        await output.WriteLineAsync($"clear: {cleared}");

        var aged = await runner.DeleteAgedAuditEntriesAsync(cancel);
        await output.WriteLineAsync($"audit: {aged}");

        var entries = await runner.DeleteAgedSupportEntriesAsync(cancel);
        await output.WriteLineAsync($"support: {entries}");

        var forgotten = await runner.DeleteAgedOperatorRecordsAsync(cancel);
        await output.WriteLineAsync($"operator: {forgotten}");

        await runner.PurgeRaceDataAsync(cancel);
        var cleaned = rawStorage is null || await RawCleanup.RunAsync(runner, rawStorage, output, cancel);
        var cancelled = true;
        if (storage is not null)
        {
            cancelled = await DeviceCleanup.RunAsync(runner, storage, cancel);
            await output.WriteLineAsync(cancelled ? "upload cancellation: done." : "upload cancellation: retry pending.");
        }

        var queued = imports is null || await QueueImportsAsync(runner, imports, output, cancel);
        if (!cleaned || !cancelled || !queued || swept.Append(cleared).Append(aged).Append(entries).Append(forgotten).Any(kind => kind.End == SweepEnd.Failed))
        {
            await output.WriteLineAsync("run failed: a kind did not finish; the next run takes what is left.");
            return 1;
        }

        await output.WriteLineAsync("run: done.");
        return 0;
    }

    // The files whose import never started or stopped before its end. Those the parser refused are not among them.
    private static async Task<bool> QueueImportsAsync(SystemDatabase database, IImportQueue imports, TextWriter output, CancellationToken cancel)
    {
        var overdue = await database.OverdueImportsAsync(200, cancel);
        try
        {
            foreach (var (team, file) in overdue)
            {
                await imports.AddAsync(team, file, cancel);
            }
        }
        catch (Exception failed) when (failed is AttemptFailed or HttpRequestException || (failed is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            await output.WriteLineAsync($"imports: not all of {overdue.Count} queued. {(failed is AttemptFailed ? failed.Message : failed.GetType().Name)}");
            return false;
        }

        await output.WriteLineAsync($"imports: {overdue.Count} queued.");
        return true;
    }
}
