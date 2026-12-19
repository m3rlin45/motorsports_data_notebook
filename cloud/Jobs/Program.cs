using InfernoCloud.Data;
using InfernoCloud.Jobs;

// The job runner (#434 B8): a Cloud Run job of the one image, started every hour by Cloud
// Scheduler or by hand (gcloud run jobs execute jobs), under its own login:
//   jobs/InfernoCloud.Jobs.dll run
//   jobs/InfernoCloud.Jobs.dll run --purge-up-to=N    (by hand: infra/bootstrap/purge_up_to.sh)
// What a run does is JobRun's; this adds the database, the ledger and the operator's log the
// environment names, and Ctrl+C.

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};

// The ledger is made only where the environment has the job: none is a mistake in the
// infrastructure, and the purge then takes no team and fails the run.
using var ledger = StorageLedger.FromEnvironment();
// The operator's log, where the purge writes the ending of a break-glass it ends: none, and a team
// with a break-glass still live is left claimed, failing the run.
using var operatorLog = StorageLedger.FromEnvironment(StorageLedger.OperatorLogVariable);
return await JobRun.RunAsync(args, () => MainDatabase.FromEnvironment(ConnectionBudget.Job), ledger, operatorLog, Console.Out, Console.Error, stop.Token);
