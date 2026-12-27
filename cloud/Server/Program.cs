using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Server;

public sealed class WebServer
{
    private WebServer() { }

    public static void Main(string[] args)
    {
        var builder = ServiceApp.CreateBuilder(args);

        builder.Services.AddSingleton(services => new RacePush(RacePush.Handler(), builder.Configuration["RACE_PUSH_SECRET"],
            services.GetRequiredService<Deployment>().WebOrigin));

        builder.Services.AddSingleton<ISignInService>(services => new SignInClient(services.GetRequiredService<Deployment>()));

        if (Deployment.FromEnvironment() is { } here && builder.Configuration[UploadStorage.Variable] is { Length: > 0 } bucket)
        {
            // Do not let an HTTP logging handler record a resumable session URL.
            builder.Services.AddSingleton(_ => new HttpClient(StorageHandler(here)) { Timeout = TimeSpan.FromSeconds(45) });
            builder.Services.AddSingleton<IUploadStorage>(services =>
                new UploadStorage(services.GetRequiredService<HttpClient>(), bucket, here.WebOrigin)
            );
            if (builder.Configuration[EnteredCopy.Variable] is { Length: > 0 } project)
            {
                builder.Services.AddSingleton(services => EnteredCopy.From(project, services.GetRequiredService<HttpClient>(), builder.Configuration[LoggerLap.BucketVariable])!);
            }
            if (builder.Configuration[ImportQueue.Variable] is { Length: > 0 } queue)
            {
                builder.Services.AddSingleton(services => ImportQueue.From(queue, services.GetRequiredService<HttpClient>())!);
            }
        }

        var app = builder.Build();
        app.MapPipelineRoutes("server");

        var deployment = app.Services.GetService<Deployment>();
#if DEBUG
        // A run at a desk serves the pages Hosting serves elsewhere (a Debug build only).
        if (deployment == Deployment.Local && app.Configuration[LocalPages.Variable] is { Length: > 0 } pages)
        {
            app.UseLocalPages(pages);
        }

        if (deployment == Deployment.Local && app.Services.GetService<IUploadStorage>() is UploadStorage storage)
        {
            LocalStorage.Map(app, storage, app.Services.GetRequiredService<HttpClient>());
        }
#endif

        if (deployment is not null && app.Services.GetService<MainDatabase>() is { } database)
        {
            app.MapWebApi(deployment, database);
        }

        app.Run();
    }

    public static HttpMessageHandler StorageHandler(Deployment here) =>
#if DEBUG
        here == Deployment.Local ? new LocalStorage() :
#endif
        SignInClient.Handler();
}
