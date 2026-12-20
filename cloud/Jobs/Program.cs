using System.Reflection;
using InfernoCloud.Data;

// The job runner (#434 B8): a Cloud Run job of the one image, started every hour by Cloud
// Scheduler or by hand (gcloud run jobs execute jobs), under its own login:
//   jobs/InfernoCloud.Jobs.dll run
// A run is the sweep of the account tables, then the clearing of closed invitations' addresses,
// then the deletion of audit entries past their 180 days, these two team by team, then that of
// the support reader's entries past theirs, then that of the operator's records past their ages.
// A kind of row that fails, or gives up waiting for a row a person's step holds, is told and the
// next is still done; the run fails, by a code that is not 0, if any kind failed (giving up is
// not failing: the next run goes on). What it prints is the job's log, which stays in the project.

if (args is not ["run"])
{
    Console.Error.WriteLine("usage: InfernoCloud.Jobs run");
    return 2;
}

// The job is made only where the environment has a database: none is a mistake in the
// infrastructure, not a run with nothing to do.
await using var database =
    MainDatabase.FromEnvironment(ConnectionBudget.Job)
    ?? throw new InvalidOperationException(
        $"No database: {DatabaseSettings.InstanceVariable} is not set. The job runs only where the environment has one."
    );
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};

// The commit is compiled into every assembly of the image (Directory.Build.props).
var commit = typeof(SystemDatabase)
    .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
    .First(attribute => attribute.Key == "Commit")
    .Value;
Console.WriteLine($"run: commit {commit}.");

var runner = new SystemDatabase(database);
var swept = await runner.SweepAsync(stop.Token);
foreach (var kind in swept)
{
    Console.WriteLine($"sweep: {kind}");
}

var cleared = await runner.ClearAddressesAsync(stop.Token);
Console.WriteLine($"clear: {cleared}");

var aged = await runner.DeleteAgedAuditEntriesAsync(stop.Token);
Console.WriteLine($"audit: {aged}");

var entries = await runner.DeleteAgedSupportEntriesAsync(stop.Token);
Console.WriteLine($"support: {entries}");

var forgotten = await runner.DeleteAgedOperatorRecordsAsync(stop.Token);
Console.WriteLine($"operator: {forgotten}");

if (swept.Append(cleared).Append(aged).Append(entries).Append(forgotten).Any(kind => kind.End == SweepEnd.Failed))
{
    Console.WriteLine("run failed: a kind did not finish; the next run takes what is left.");
    return 1;
}

Console.WriteLine("run: done.");
return 0;
