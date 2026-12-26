using System.Reflection;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Jobs;

public static class JobRun
{
    public static async Task<int> RunAsync(string[] args, Func<MainDatabase?> open, TextWriter output, TextWriter error, CancellationToken cancel, IUploadStorage? storage = null, IRawCleanupStorage? rawStorage = null, IImportQueue? imports = null, EnteredCopy? copy = null)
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
        var entered = copy is null || await CheckEnteredAsync(runner, copy, output, cancel);
        if (!entered || !cleaned || !cancelled || !queued || swept.Append(cleared).Append(aged).Append(entries).Append(forgotten).Any(kind => kind.End == SweepEnd.Failed))
        {
            await output.WriteLineAsync("run failed: a kind did not finish or an import is in trouble; the next run takes what is left.");
            return 1;
        }

        await output.WriteLineAsync("run: done.");
        return 0;
    }

    private static async Task<bool> CheckEnteredAsync(SystemDatabase db, EnteredCopy copy, TextWriter output, CancellationToken cancel)
    {
        var completed = true;
        var checkedRows = 0;
        var gaps = 0;
        foreach (var team in await db.EnteredTeamsAsync(cancel))
        {
            try
            {
                // No open SQL transaction during network I/O. A newer concurrent
                // save is safe: repair and the live path carry the same version.
                var facts = await db.EnteredRowsAsync(team, cancel);
                var report = await copy.RepairAsync(team, facts, cancel);
                checkedRows += report.Checked;
                gaps += report.Missing;
            }
            catch (Exception failed) when (failed is AttemptFailed or HttpRequestException or System.Text.Json.JsonException or DatabaseException ||
                (failed is OperationCanceledException && !cancel.IsCancellationRequested))
            {
                await output.WriteLineAsync($"entered: verification incomplete ({failed.GetType().Name}).");
                completed = false;
            }
        }
        await output.WriteLineAsync($"entered: {checkedRows} keys verified, {gaps} differences sent again.");
        return completed;
    }

    // The files whose import never started or stopped before its end. Those the parser refused are not among them.
    // Then the teams whose recordings the worker is to compare with what is stored (#1117).
    private static async Task<bool> QueueImportsAsync(SystemDatabase database, IImportQueue imports, TextWriter output, CancellationToken cancel)
    {
        var overdue = await database.OverdueImportsAsync(200, cancel);
        var teams = await database.TeamsToCheckAsync(DateTime.UtcNow.Hour, cancel);
        try
        {
            foreach (var (team, file) in overdue)
            {
                await imports.AddAsync(team, file, cancel);
            }

            foreach (var team in teams)
            {
                await imports.AddAsync(team, null, cancel);
            }
        }
        catch (Exception failed) when (failed is AttemptFailed or HttpRequestException || (failed is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            await output.WriteLineAsync($"imports: not all of {overdue.Count} and of {teams.Length} teams to check queued. {(failed is AttemptFailed ? failed.Message : failed.GetType().Name)}");
            return false;
        }

        await output.WriteLineAsync($"imports: {overdue.Count} queued.");
        await output.WriteLineAsync($"recordings: {teams.Length} teams to check.");

        await output.WriteLineAsync($"import batches: {await database.ImportProgressAsync(cancel)}");

        // Failing the run is what mails the operator, once for all of them (infra/modules/platform/runner_alert.tf).
        var troubled = await database.TroubledImportsAsync(20, cancel);
        foreach (var (team, file) in troubled)
        {
            await output.WriteLineAsync($"imports: file {file} of team {team} failed, or has waited for over two hours.");
        }

        return troubled.Count == 0;
    }
}
