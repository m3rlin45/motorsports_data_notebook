using InfernoCloud.Data;
using InfernoCloud.Jobs;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};

return await JobRun.RunAsync(args, () => MainDatabase.FromEnvironment(ConnectionBudget.Job), Console.Out, Console.Error, stop.Token);
