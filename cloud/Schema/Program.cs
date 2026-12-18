using System.Reflection;
using InfernoCloud.Data;
using InfernoCloud.Schema;

// The two steps a run takes on the database before it deploys (#434 B10), each a Cloud Run job
// of the one image, started with its command:
//   schema/InfernoCloud.Schema.dll guard     as the setup login
//   schema/InfernoCloud.Schema.dll migrate   as the migrator's login
// A step fails by this program ending with a code that is not 0. What it prints is the job's
// log, which stays in the project.

if (args is not [("guard" or "migrate") and var step])
{
    Console.Error.WriteLine("usage: InfernoCloud.Schema guard | migrate");
    return 2;
}

var settings =
    DatabaseSettings.FromEnvironment()
    ?? throw new InvalidOperationException(
        $"No database: {DatabaseSettings.InstanceVariable} is not set. This step runs only where the environment has one."
    );
using var token = new MetadataToken();
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};

// The commit is compiled into every assembly of the image (Directory.Build.props).
var commit = typeof(Guard)
    .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
    .First(attribute => attribute.Key == "Commit")
    .Value;
Console.WriteLine($"{step}: commit {commit}, as {settings.User}.");

// How long the first sign-in takes is one of the things measured on the real instance (#434):
// the token from the metadata server, the proxy, and the database's check of the token.
static async Task SignIn(Npgsql.NpgsqlDataSource database, CancellationToken cancel)
{
    var clock = System.Diagnostics.Stopwatch.StartNew();
    await using var connection = await database.OpenConnectionAsync(cancel);
    Console.WriteLine($"Signed in to the database in {clock.ElapsedMilliseconds} ms.");
}

try
{
    static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{name} is not set.");

    // Both steps are told every login: the guard holds them to the roles script, and the
    // migration's catalog test reads the same script at the end of every deploy.
    var logins = new Logins(
        Setup: Required("DATABASE_LOGIN_SETUP"),
        Migrator: Required("DATABASE_LOGIN_MIGRATOR"),
        Server: Required("DATABASE_LOGIN_SERVER"),
        SignIn: Required("DATABASE_LOGIN_SIGNIN"),
        Jobs: Required("DATABASE_LOGIN_JOBS"),
        Master: Required("DATABASE_LOGIN_MASTER")
    );
    var admin = Required("DATABASE_ADMIN_ROLE");

    if (step == "guard")
    {
        await using var database = Database.Open(settings, ConnectionBudget.Step, token.GetAsync, errorDetail: true);
        await SignIn(database, stop.Token);
        return await Guard.RunAsync(database, logins, admin, Console.WriteLine, stop.Token) ? 0 : 1;
    }

    await using (
        var database = Database.Open(settings, ConnectionBudget.Step, token.GetAsync, TimeSpan.Zero, errorDetail: true)
    )
    {
        await SignIn(database, stop.Token);
        await Migrator.RunAsync(database, MigrationFile.Shipped(), logins, admin, Console.WriteLine, stop.Token);
    }

    return 0;
}
catch (Exception failure) when (failure is GuardException or MigrationException)
{
    // The step's own account of why it stopped. Anything else ends the program with its trace.
    Console.WriteLine($"{step} failed: {failure.Message}");
    return 1;
}
catch (Npgsql.PostgresException refused)
{
    // What the database said outside a rule or a file: a sign-in it refused (a second run at the
    // same moment finds the login's one connection taken), or a lock it waited too long for.
    Console.WriteLine($"{step} failed: the database refused ({refused.SqlState} {refused.MessageText}). Nothing is changed.");
    return 1;
}
