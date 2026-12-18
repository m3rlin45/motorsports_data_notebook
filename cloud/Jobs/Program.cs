using System.Reflection;
using InfernoCloud.Data;

// The job runner (#434 B8): a Cloud Run job of the one image, started every hour by Cloud
// Scheduler or by hand (gcloud run jobs execute jobs), under its own login:
//   jobs/InfernoCloud.Jobs.dll run
//   jobs/InfernoCloud.Jobs.dll run --purge-up-to=N    (by hand: infra/bootstrap/purge_up_to.sh)
// A run is the sweep of the account tables, then the clearing of closed invitations' addresses,
// team by team, then the purge of the teams whose 14 days are over. A kind of row that fails, or
// gives up waiting for a row a person's step holds, is told and the next is still done; the run
// fails, by a code that is not 0, if any kind or the purge failed (giving up is not failing: the
// next run goes on). The purge takes at most 5 teams due in a run, and none where more are due,
// failing the run for a person to look; a run by hand with --purge-up-to lets up to N through,
// once. What it prints is the job's log, which stays in the project, and names no team.

const string usage = "usage: InfernoCloud.Jobs run [--purge-up-to=N], N from 1 to 100";
int most;
switch (args)
{
    case ["run"]:
        most = SystemDatabase.MostPurged;
        break;
    case ["run", var upTo] when upTo.StartsWith("--purge-up-to=", StringComparison.Ordinal)
        && int.TryParse(upTo["--purge-up-to=".Length..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out most)
        && most is >= 1 and <= 100:
        break;
    default:
        Console.Error.WriteLine(usage);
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

// The ledger is made only where the environment has the job: none is a mistake in the
// infrastructure, and the purge then takes no team and fails the run.
using var ledger = StorageLedger.FromEnvironment();
// The operator's log, where the purge writes the ending of a break-glass it ends: none, and a team
// with a break-glass still live is left claimed, failing the run.
using var operatorLog = StorageLedger.FromEnvironment(StorageLedger.OperatorLogVariable);
var purged = await runner.PurgeAsync(ledger, operatorLog, most, Environment.GetEnvironmentVariable("CLOUD_RUN_EXECUTION"), stop.Token);
Console.WriteLine($"purge: {purged}");

if (swept.Append(cleared).Any(kind => kind.End == SweepEnd.Failed) || purged.End == PurgeEnd.Failed)
{
    Console.WriteLine("run failed: the sweep, the clearing or the purge did not finish; the next run takes what is left.");
    return 1;
}

Console.WriteLine("run: done.");
return 0;
