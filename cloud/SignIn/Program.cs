using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// The sign-in service (#434 B2): the service behind the sign-in host, apart from the web server,
/// with an account of its own. The pipeline's two routes, and where the service was told both its
/// environment and its database, the sign-in host's JSON API (<see cref="SignInApi"/>): enrolling
/// by invitation, signing in, and the web app's code and token. In a run at a desk it also serves
/// the host's pages (<c>LocalPages</c>, a Debug build's only).
/// <para>
/// The same program holds the operator's commands (#434 B9, B10), each started by its name as the
/// first argument and ended when it is done: <c>make-team</c> (<see cref="MakeTeamCommand"/>), and
/// until mail is proved on staging, <c>prove-mail</c> (<see cref="ProveMailCommand"/>, TEMPORARY).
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
            var told = Deployment.FromEnvironment();
            // No sender is made while make-team does not mail (MakeTeamCommand.Mails, TEMPORARY).
            var mail = MakeTeamCommand.Mails ? MailSenders.For(told, MailKeySecret.FromEnvironment(), Console.Out) : null;
            using (mail as IDisposable)
            {
                return Command(cancel =>
                    MakeTeamCommand.RunAsync(arguments, told, CommandDatabase, MakeTeamCommand.Mails, mail, Console.Out, TimeProvider.System, cancel)
                );
            }
        }

        // TEMPORARY, with the command (#434, slice 5).
        if (args is [ProveMailCommand.Name, .. var proof])
        {
            return Command(cancel =>
                ProveMailCommand.RunAsync(proof, Deployment.FromEnvironment(), MailKeySecret.FromEnvironment(), key => new ResendMail(key), Console.Out, cancel)
            );
        }

        var app = ServiceApp.CreateBuilder(args).Build();
        app.MapPipelineRoutes("signin");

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
            app.MapSignInApi(deployment, database);
        }

        app.Run();
        return 0;
    }

    /// <summary>An operator's command, run to its end; Ctrl+C cancels it.</summary>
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

    /// <summary>
    /// The database an operator's command opens: Cloud Run's settings; in a Debug build told the
    /// local environment, the one a run at a desk names.
    /// </summary>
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
