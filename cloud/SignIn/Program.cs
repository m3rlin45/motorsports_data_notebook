using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

public sealed class SignInService
{
    private SignInService() { }

    public static int Main(string[] args)
    {
        if (args is ["security-ledger", .. var ledgerArguments])
        {
            return Command(async cancel =>
            {
                var backfill = ledgerArguments is ["backfill"];
                if (ledgerArguments.Length != 0 && !backfill)
                {
                    return 2;
                }
                await using var database = CommandDatabase();
                if (database is null || !database.SecurityLedgerConfigured)
                {
                    Console.Error.WriteLine("Security ledger drain has no configured database and writer.");
                    return 1;
                }
                if (backfill && !database.IndependentSecurityLedgerConfigured)
                {
                    Console.Error.WriteLine("Security ledger backfill requires an independent bucket.");
                    return 1;
                }
                if (!await database.DrainSecurityLedgerAsync(cancel, backfill))
                {
                    Console.Error.WriteLine("Security ledger drain incomplete; committed records remain pending.");
                    return 1;
                }
                Console.WriteLine("Security ledger drain completed.");
                return 0;
            });
        }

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
            if (StorageSecurityLedger.FromEnvironment() is { } ledger)
            {
                database.ConfigureSecurityLedger(ledger);
                if (!ledger.HasIndependentBucket)
                {
                    app.Use(async (http, next) =>
                    {
                        http.Response.Headers["X-Inferno-Recovery-Protection"] = "unconfigured";
                        await next(http);
                    });
                }
            }
            app.MapSignInApi(deployment, database, mail);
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
        var database = MainDatabase.FromEnvironment(ConnectionBudget.Command);
        if (database is not null && StorageSecurityLedger.FromEnvironment() is { } ledger)
        {
            database.ConfigureSecurityLedger(ledger);
        }
        return database;
    }
}
