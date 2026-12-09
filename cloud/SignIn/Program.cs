using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// The sign-in service (#434 B2): the service behind the sign-in host, apart from the web server,
/// with an account of its own. So far it is the pipeline's two routes and nothing else: it exists
/// so that a run deploys, checks and releases a second service and a second site. Sign-in itself
/// comes with the database.
/// </summary>
public sealed class SignInService
{
    private SignInService() { }

    /// <summary>The entry point, in a named class so that the tests can host the service in-process.</summary>
    public static void Main(string[] args)
    {
        var app = ServiceApp.CreateBuilder(args).Build();
        app.MapPipelineRoutes("signin");
        app.Run();
    }
}
