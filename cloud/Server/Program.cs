using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Server;

public sealed class WebServer
{
    private WebServer() { }

    public static void Main(string[] args)
    {
        var builder = ServiceApp.CreateBuilder(args);

        builder.Services.AddSingleton<ISignInService>(services => new SignInClient(services.GetRequiredService<Deployment>()));

        var app = builder.Build();
        app.MapPipelineRoutes("server");

        var deployment = app.Services.GetService<Deployment>();
#if DEBUG
        // A run at a desk serves the pages Hosting serves elsewhere (a Debug build only).
        if (deployment == Deployment.Local && app.Configuration[LocalPages.Variable] is { Length: > 0 } pages)
        {
            app.UseLocalPages(pages);
        }
#endif

        if (deployment is not null && app.Services.GetService<MainDatabase>() is { } database)
        {
            app.MapWebApi(deployment, database);
        }

        app.Run();
    }
}
