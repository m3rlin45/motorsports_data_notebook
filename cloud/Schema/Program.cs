using System.Reflection;
using InfernoCloud.Data;
using InfernoCloud.Schema;

// The two steps a run takes on the database before it deploys (#434 B10), each a Cloud Run job
// of the one image, started with its command:
//   schema/InfernoCloud.Schema.dll guard     as the setup login
//   schema/InfernoCloud.Schema.dll migrate   as the migrator's login
// A step fails by this program ending with a code that is not 0. What it prints is the job's
// log, which stays in the project.

// TEMPORARY, for one measurement of #434's slice 2 and removed by the next commit: `plant`
// changes a role as a hand would, so that the next run's guard is seen to put it back and stop.
if (args is not [("guard" or "migrate" or "plant") and var step])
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
    if (step == "plant")
    {
        var admin = Environment.GetEnvironmentVariable("DATABASE_ADMIN_ROLE")!;
        await using var database = Database.Open(settings, ConnectionBudget.Step, token.GetAsync, errorDetail: true);
        await using var connection = await database.OpenConnectionAsync(stop.Token);

        // A question the first run left open: can the setup login be given a connection limit of
        // its own, as its admin role or as itself? Asked inside a transaction that is undone.
        foreach (var (how, become) in new[] { ("as its admin role", $"set local role \"{admin}\""), ("as itself", "select 1") })
        {
            await using var asked = await connection.BeginTransactionAsync(stop.Token);
            try
            {
                await using var ask = connection.CreateBatch();
                ask.BatchCommands.Add(new(become));
                ask.BatchCommands.Add(new($"alter role \"{settings.User}\" connection limit 2"));
                await ask.ExecuteNonQueryAsync(stop.Token);
                Console.WriteLine($"Asked: the setup login can be given a connection limit {how} (undone).");
            }
            catch (Npgsql.PostgresException refused)
            {
                Console.WriteLine($"Asked: the setup login cannot be given a connection limit {how}: {refused.SqlState} {refused.MessageText}");
            }

            await asked.RollbackAsync(stop.Token);
        }

        await using var plant = connection.CreateBatch();
        plant.BatchCommands.Add(new($"set role \"{admin}\""));
        plant.BatchCommands.Add(new("alter role migrator createdb"));
        await plant.ExecuteNonQueryAsync(stop.Token);
        Console.WriteLine("Planted: the role migrator may now make a database, which the roles script forbids.");
        return 0;
    }

    if (step == "guard")
    {
        static string Required(string name) =>
            Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
                ? value
                : throw new InvalidOperationException($"{name} is not set.");

        var logins = new Logins(
            Setup: settings.User,
            Migrator: Required("DATABASE_LOGIN_MIGRATOR"),
            Server: Required("DATABASE_LOGIN_SERVER"),
            SignIn: Required("DATABASE_LOGIN_SIGNIN")
        );
        await using var database = Database.Open(settings, ConnectionBudget.Step, token.GetAsync, errorDetail: true);
        await SignIn(database, stop.Token);
        return await Guard.RunAsync(database, logins, Required("DATABASE_ADMIN_ROLE"), Console.WriteLine, stop.Token)
            ? 0
            : 1;
    }

    await using (
        var database = Database.Open(settings, ConnectionBudget.Step, token.GetAsync, TimeSpan.Zero, errorDetail: true)
    )
    {
        await SignIn(database, stop.Token);
        await Migrator.RunAsync(database, MigrationFile.Shipped(), Console.WriteLine, stop.Token);
    }

    return 0;
}
catch (Exception failure) when (failure is GuardException or MigrationException)
{
    // The step's own account of why it stopped. Anything else ends the program with its trace.
    Console.WriteLine($"{step} failed: {failure.Message}");
    return 1;
}
