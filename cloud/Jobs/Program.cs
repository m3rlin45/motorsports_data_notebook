using InfernoCloud.Data;
using InfernoCloud.Jobs;

// The job runner (#434 B8): a Cloud Run job of the one image, started every hour by Cloud
// Scheduler or by hand (gcloud run jobs execute jobs), under its own login:
//   jobs/InfernoCloud.Jobs.dll run
// What a run does is JobRun's; this adds the database the environment names and Ctrl+C.

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};

return await JobRun.RunAsync(args, () => MainDatabase.FromEnvironment(ConnectionBudget.Job), Console.Out, Console.Error, stop.Token);
