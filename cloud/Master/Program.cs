using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Master;

// The master tool runs behind IAP on its own Cloud Run address. Its pages and pipeline
// probes can also be served without a deployment configured. The operator API is mapped
// only when the service has both an IAP audience and a database.
public sealed class MasterService
{
    private MasterService() { }

    public static int Main(string[] args)
    {
        if (args is ["enrol", ..])
        {
            Console.Error.WriteLine("Operator access is managed through Identity-Aware Proxy.");
            return 2;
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
            app.UseIapAssertion(deployment, audience);
        }

        app.MapPipelineRoutes("master");
        if (deployment?.MasterIapAudience is not null && app.Services.GetService<MainDatabase>() is { } database)
        {
            app.MapMasterApi(deployment, database);
        }

        app.MapMasterPages();
        app.Run();
        return 0;
    }
}
