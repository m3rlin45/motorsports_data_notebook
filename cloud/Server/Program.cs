using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Server;

/// <summary>
/// The web server (#449; #434 B2): the service behind the main site. The pipeline's two routes,
/// and where the service was told both its environment and its database, the web app's session
/// (<see cref="WebApi"/>): signing in by the sign-in host, reading the session, signing out. Told
/// neither, as production is until its switch is on (#433, ruling 57), it starts and answers with
/// no database and every <c>/api/…</c> is a 404. In a run at a desk it also serves the main site's
/// pages (<c>LocalPages</c>, a Debug build's only). TEMPORARY (worker probe): in staging with its
/// database alone, one more route (<see cref="WorkerProbe"/>).
/// </summary>
public sealed class WebServer
{
    private WebServer() { }

    /// <summary>The entry point, in a named class so that the tests can host the service in-process.</summary>
    public static void Main(string[] args)
    {
        var builder = ServiceApp.CreateBuilder(args);

        // The sign-in service, as this server calls it; made only where the API is mapped, which
        // is where the environment is known. A test puts another in its place.
        builder.Services.AddSingleton<ISignInService>(services => new SignInClient(services.GetRequiredService<Deployment>()));

        var app = builder.Build();
        app.MapPipelineRoutes("server");

        // Read from the built application, which holds what the environment told the service (and
        // what a test put in its place).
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

            // TEMPORARY (worker probe): staging with its database alone, until it has been read.
            if (deployment == Deployment.Staging)
            {
                app.MapWorkerProbe();
            }
        }

        app.Run();
    }
}
