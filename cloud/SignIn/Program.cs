using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// The sign-in service (#434 B2): the service behind the sign-in host, apart from the web server,
/// with an account of its own. So far it is the pipeline's two routes and nothing else: it exists
/// so that a run deploys, checks and releases a second service and a second site. Sign-in itself
/// comes with the database.
/// <para>
/// The same program holds the operator's commands (#434 B9, B10), each started by its name as the
/// first argument and ended when it is done: <c>make-team</c> (<see cref="MakeTeamCommand"/>).
/// Started with no command, it is the service.
/// </para>
/// </summary>
public sealed class SignInService
{
    private SignInService() { }

    /// <summary>The entry point, in a named class so that the tests can host the service in-process.</summary>
    public static int Main(string[] args)
    {
        if (args is [MakeTeamCommand.Name, .. var arguments])
        {
            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += (_, pressed) =>
            {
                pressed.Cancel = true;
                stop.Cancel();
            };
            return MakeTeamCommand
                .RunAsync(
                    arguments,
                    Deployment.FromEnvironment(),
                    () => MainDatabase.FromEnvironment(ConnectionBudget.Command),
                    Console.Out,
                    TimeProvider.System,
                    stop.Token
                )
                .GetAwaiter()
                .GetResult();
        }

        var app = ServiceApp.CreateBuilder(args).Build();
        app.MapPipelineRoutes("signin");
        app.Run();
        return 0;
    }
}
