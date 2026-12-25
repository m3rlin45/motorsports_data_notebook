using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

public sealed class SignInService
{
    // The operator's short address: it leads to this environment's operator console and gives no access itself.
    public const string OperatorPath = "/operator";

    private SignInService() { }

    public static int Main(string[] args)
    {
        if (args is [MakeTeamCommand.Name, .. var arguments])
        {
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
            var told = Deployment.FromEnvironment();
            var mail = MailSenders.For(told, MailKeySecret.FromEnvironment(), Console.Out);
            var execution = Environment.GetEnvironmentVariable(OperatorActionCommand.ExecutionVariable) is { Length: > 0 } named ? named : "a run by hand";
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

        if (args is [ProveMailCommand.Name, .. var proof])
        {
            return Command(cancel =>
                ProveMailCommand.RunAsync(proof, Deployment.FromEnvironment(), MailKeySecret.FromEnvironment(), key => new ResendMail(key), Console.Out, cancel)
            );
        }

        var app = ServiceApp.CreateBuilder(args).Build();
        app.MapPipelineRoutes("signin");

        var deployment = app.Services.GetService<Deployment>();
#if DEBUG
        // A run at a desk serves the pages Hosting serves elsewhere (a Debug build only).
        if (deployment == Deployment.Local && app.Configuration[LocalPages.Variable] is { Length: > 0 } pages)
        {
            app.UseLocalPages(pages);
        }
#endif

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
            app.MapGet(OperatorPath, () => Results.Redirect(deployment.MasterOrigin + "/"));
        }

        using (made as IDisposable)
        {
            app.Run();
        }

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
