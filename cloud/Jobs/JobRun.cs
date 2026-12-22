using System.Reflection;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Jobs;

public static class JobRun
{
    public static async Task<int> RunAsync(string[] args, Func<MainDatabase?> open, TextWriter output, TextWriter error, CancellationToken cancel, IUploadStorage? storage = null, IRawCleanupStorage? rawStorage = null)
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

        var cleaned = rawStorage is null || await RawCleanup.RunAsync(runner, rawStorage, output, cancel);
        var cancelled = true;
        if (storage is not null)
        {
            cancelled = await DeviceCleanup.RunAsync(runner, storage, cancel);
            await output.WriteLineAsync(cancelled ? "upload cancellation: done." : "upload cancellation: retry pending.");
        }

        if (!cleaned || !cancelled || swept.Append(cleared).Append(aged).Append(entries).Append(forgotten).Any(kind => kind.End == SweepEnd.Failed))
        {
            await output.WriteLineAsync("run failed: a kind did not finish; the next run takes what is left.");
            return 1;
        }

        await output.WriteLineAsync("run: done.");
        return 0;
    }
}
