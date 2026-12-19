using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

/// <summary>
/// The sign-in service (#434 B2): the service behind the sign-in host, apart from the web server,
/// with an account of its own. The pipeline's two routes, and where the service was told both its
/// environment and its database, the sign-in host's JSON API (<see cref="SignInApi"/>): enrolling
/// by invitation, signing in, the web app's code and token, and recovery by email, whose links it
/// mails (<see cref="MailSenders.For"/>; the deploy step tells a revision its mail key with the
/// database's settings, so an environment has both or neither). Told its environment and its
/// database but no mail key, it does not start. In a run at a desk it also serves the host's pages
/// (<c>LocalPages</c>, a Debug build's only), and prints the mail it would send.
/// <para>
/// The same program holds the operator's commands (#434 B9, B10), each started by its name as the
/// first argument and ended when it is done: <c>make-team</c> (<see cref="MakeTeamCommand"/>),
/// <c>support-person</c> (<see cref="SupportPersonCommand"/>), <c>break-glass</c> (<see cref="BreakGlassCommand"/>), <c>delete-team</c> (<see cref="DeleteTeamCommand"/>), <c>operator-action</c> (<see cref="OperatorActionCommand"/>), which the master tool starts, and <c>prove-mail</c> (<see cref="ProveMailCommand"/>, TEMPORARY). Started with no command, it is
/// the service; started with a word it holds no command for, it refuses (<see cref="NoSuchCommand"/>).
/// </para>
/// </summary>
public sealed class SignInService
{
    private SignInService() { }

    /// <summary>
    /// What the program ends with when its first argument is a word that names none of its
    /// commands: refused at once, never served as the service, so that a job whose command the
    /// program does not hold fails rather than waits (EX_USAGE).
    /// </summary>
    public const int NoSuchCommand = 64;

    /// <summary>The entry point, in a named class so that the tests can host the service in-process.</summary>
    public static int Main(string[] args)
    {
        if (args is [MakeTeamCommand.Name, .. var arguments])
        {
            // The environment's sender, made from what the job was told, as prove-mail's is.
            var told = Deployment.FromEnvironment();
            var mail = MailSenders.For(told, MailKeySecret.FromEnvironment(), Console.Out);
            using (mail as IDisposable)
            {
                return Command(cancel =>
                    MakeTeamCommand.RunAsync(arguments, told, CommandDatabase, mail, Console.Out, TimeProvider.System, InvitationLink.NewToken, cancel)
                );
            }
        }

        if (args is [OperatorActionCommand.Name, .. var none])
        {
            // As make-team: the environment's sender, made from what the job was told.
            var told = Deployment.FromEnvironment();
            var mail = MailSenders.For(told, MailKeySecret.FromEnvironment(), Console.Out);
            var execution = Environment.GetEnvironmentVariable(OperatorActionCommand.ExecutionVariable) is { Length: > 0 } named ? named : "a run by hand";
            // The operator's log, which a support person's removal that ends a break-glass writes to.
            using var log = StorageOperatorLog.FromEnvironment();
            using (mail as IDisposable)
            {
                return Command(cancel =>
                    OperatorActionCommand.RunAsync(none, execution, told, CommandDatabase, mail, log, Console.Out, TimeProvider.System, InvitationLink.NewToken, cancel)
                );
            }
        }

        if (args is [SupportPersonCommand.Name, .. var listed])
        {
            // The operator's log, which a removal that ends a break-glass writes to.
            using var log = StorageOperatorLog.FromEnvironment();
            return Command(cancel =>
                SupportPersonCommand.RunAsync(
                    listed,
                    CommandDatabase,
                    log,
                    Environment.GetEnvironmentVariable(BreakGlassCommand.ExecutionVariable),
                    Console.Out,
                    TimeProvider.System,
                    cancel
                )
            );
        }

        if (args is [BreakGlassCommand.Name, .. var breaking])
        {
            // The environment's sender and the operator's log, made from what the job was told.
            var told = Deployment.FromEnvironment();
            var mail = MailSenders.For(told, MailKeySecret.FromEnvironment(), Console.Out);
            using var log = StorageOperatorLog.FromEnvironment();
            using (mail as IDisposable)
            {
                return Command(cancel =>
                    BreakGlassCommand.RunAsync(
                        breaking,
                        told,
                        CommandDatabase,
                        mail,
                        log,
                        Environment.GetEnvironmentVariable(BreakGlassCommand.ExecutionVariable),
                        Console.Out,
                        TimeProvider.System,
                        cancel
                    )
                );
            }
        }

        if (args is [DeleteTeamCommand.Name, .. var deleting])
        {
            // The operator's log, made from what the job was told; nobody is mailed.
            using var log = StorageOperatorLog.FromEnvironment();
            return Command(cancel =>
                DeleteTeamCommand.RunAsync(
                    deleting,
                    CommandDatabase,
                    log,
                    Environment.GetEnvironmentVariable(BreakGlassCommand.ExecutionVariable),
                    Console.Out,
                    Guid.CreateVersion7,
                    cancel
                )
            );
        }

        // TEMPORARY, with the command (#434, slice 5).
        if (args is [ProveMailCommand.Name, .. var proof])
        {
            return Command(cancel =>
                ProveMailCommand.RunAsync(proof, Deployment.FromEnvironment(), MailKeySecret.FromEnvironment(), key => new ResendMail(key), Console.Out, cancel)
            );
        }

        // The service is started with no argument, or with options alone (a test's host); a word
        // first is a command's name, and none above is it.
        if (args is [var word, ..] && !word.StartsWith('-'))
        {
            Console.Error.WriteLine($"signin: no command named \"{word}\": the program holds make-team, support-person, operator-action, break-glass, delete-team and prove-mail. Nothing is run.");
            return NoSuchCommand;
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

        // The sender is the service's own, made from what the revision was told, unless a test put
        // one in its place.
        IMailSender? made = null;
        if (deployment is not null && app.Services.GetService<MainDatabase>() is { } database)
        {
            var mail =
                app.Services.GetService<IMailSender>()
                ?? (made = MailSenders.For(deployment, MailKeySecret.FromEnvironment(), Console.Out))
                ?? throw new InvalidOperationException(
                    $"The sign-in service was told its environment and its database but no mail key ({MailKeySecret.Variable}), "
                        + "so it could not mail a recovery's link: it does not start."
                );
            app.MapSignInApi(deployment, database, mail);
        }

        using (made as IDisposable)
        {
            app.Run();
        }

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
