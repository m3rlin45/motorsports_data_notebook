using System.Reflection;
using InfernoCloud.Data;

namespace InfernoCloud.Jobs;

/// <summary>
/// One run of the job runner (#434 B8), as the job's entry point starts it (Program.cs): the
/// sweep of the account tables, then the clearing of closed invitations' addresses, then the
/// deletion of audit entries past their 180 days, these two team by team, then that of the
/// support reader's entries past theirs, then that of the operator's records past their ages. A kind of row that fails, or gives up waiting for a row a
/// person's step holds, is told and the next is still done; the run fails, by a code that is not 0,
/// if any kind failed (giving up is not failing: the next run goes on). What it prints is the
/// job's log, which stays in the project. Apart from the entry point so that a test runs the whole
/// of it against a database: the entry point adds only the database the environment names and
/// Ctrl+C.
/// </summary>
public static class JobRun
{
    /// <summary>Runs the job as its command line asks.</summary>
    /// <param name="args">The command line: <c>run</c>, and nothing else.</param>
    /// <param name="open">Opens the database; null where the environment names none.</param>
    /// <param name="output">Where the job's log goes.</param>
    /// <param name="error">Where a mistake in the command line is told.</param>
    /// <param name="cancel">Stops the run between two statements.</param>
    /// <returns>0 when every kind finished or gave up; 1 when one failed; 2 for a wrong command line.</returns>
    public static async Task<int> RunAsync(string[] args, Func<MainDatabase?> open, TextWriter output, TextWriter error, CancellationToken cancel)
    {
        if (args is not ["run"])
        {
            await error.WriteLineAsync("usage: InfernoCloud.Jobs run");
            return 2;
        }

        // The job is made only where the environment has a database: none is a mistake in the
        // infrastructure, not a run with nothing to do.
        await using var database =
            open()
            ?? throw new InvalidOperationException(
                $"No database: {DatabaseSettings.InstanceVariable} is not set. The job runs only where the environment has one."
            );

        // The commit is compiled into every assembly of the image (Directory.Build.props).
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

        if (swept.Append(cleared).Append(aged).Append(entries).Append(forgotten).Any(kind => kind.End == SweepEnd.Failed))
        {
            await output.WriteLineAsync("run failed: a kind did not finish; the next run takes what is left.");
            return 1;
        }

        await output.WriteLineAsync("run: done.");
        return 0;
    }
}
