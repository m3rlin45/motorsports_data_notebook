using InfernoCloud.Service;

namespace InfernoCloud.Server;

/// <summary>
/// The web server (#449): the service behind the main site. The pipeline's two routes and nothing
/// else: no sign-in, no data, no storage. It starts and answers with no database, which is how
/// production runs it until production's switch is on (#433, ruling 57).
/// </summary>
public sealed class WebServer
{
    private WebServer() { }

    /// <summary>The entry point, in a named class so that the tests can host the service in-process.</summary>
    public static void Main(string[] args)
    {
        var app = ServiceApp.CreateBuilder(args).Build();
        app.MapPipelineRoutes("server");
        app.Run();
    }
}
