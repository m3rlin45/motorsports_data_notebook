using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Master;

// The master tool (#434 B9; slice 8): the operator's service, a Cloud Run service of the one image behind
// Identity-Aware Proxy on its own run.app address (infra/modules/platform/master.tf), which only a Google identity
// granted access reaches. It serves its own pages (`MasterPages`) in every build, since it has no Hosting site,
// and the pipeline's two routes; where it was told its environment and its database, its JSON API (`MasterApi`):
// an operator's enrolment, sign-in with a security key, and their keys. Told its environment, it takes no request
// without the assertion IAP signs for it (`IapAssertion`). The same program holds the command that lets an
// operator's first key in, `enrol` (`MasterEnrolCommand`), started by its name as the first argument; started with
// no command, it is the service.
public sealed class MasterService
{
    private MasterService() { }

    public static int Main(string[] args)
    {
        if (args is [MasterEnrolCommand.Name, .. var arguments])
        {
            return Command(cancel => MasterEnrolCommand.RunAsync(arguments, CommandDatabase, Console.Out, cancel));
        }

        var builder = ServiceApp.CreateBuilder(args, ConnectionBudget.MasterPool);
        builder.Services.AddSingleton<IIapKeys>(new GoogleIapKeys(new HttpClient { Timeout = TimeSpan.FromSeconds(10) }));

        if (CloudRunActionJob.JobOf(Environment.GetEnvironmentVariable(CloudRunActionJob.Variable)) is { } actionJob)
        {
            builder.Services.AddSingleton<IOperatorActionJob>(services => new CloudRunActionJob(
                new HttpClient { Timeout = TimeSpan.FromSeconds(10) },
                actionJob,
                services.GetRequiredService<ILoggerFactory>().CreateLogger("InfernoCloud.Master.ActionJob")
            ));
        }
        var app = builder.Build();

        var deployment = app.Services.GetService<Deployment>();
        if (deployment?.MasterIapAudience is { } audience)
        {
            app.UseIapAssertion(audience);
        }

        app.MapPipelineRoutes("master");
        if (deployment is not null && app.Services.GetService<MainDatabase>() is { } database)
        {
            app.MapMasterApi(deployment, database);
        }

        app.MapMasterPages();
        app.Run();
        return 0;
    }

    private static int Command(Func<CancellationToken, Task<int>> run)
    {
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, pressed) =>
        {
            pressed.Cancel = true;
            stop.Cancel();
        };
        return run(stop.Token).GetAwaiter().GetResult();
    }

    private static MainDatabase? CommandDatabase()
    {
#if DEBUG
        if (Deployment.FromEnvironment() == Deployment.Local)
        {
            return MainDatabase.FromLocalEnvironment(ConnectionBudget.Command);
        }
#endif
        return MainDatabase.FromEnvironment(ConnectionBudget.Command);
    }
}
