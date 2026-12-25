using InfernoCloud.Data;
using InfernoCloud.Jobs;
using InfernoCloud.Service;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};

// Only staging has upload storage. Session cancellation and raw-object cleanup share the client.
using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null })
{
    Timeout = TimeSpan.FromSeconds(3),
};
var storage = Deployment.FromEnvironment() == Deployment.Staging
    ? new UploadStorage(http, "inferno-racing-staging-raw", Deployment.Staging.WebOrigin)
    : null;
using var enteredHttp = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null }) { Timeout = TimeSpan.FromSeconds(30) };
return await JobRun.RunAsync(args, () => MainDatabase.FromEnvironment(ConnectionBudget.Job), Console.Out, Console.Error, stop.Token, storage, storage,
    ImportQueue.From(Environment.GetEnvironmentVariable(ImportQueue.Variable), http), EnteredCopy.From(Environment.GetEnvironmentVariable(EnteredCopy.Variable), enteredHttp));
