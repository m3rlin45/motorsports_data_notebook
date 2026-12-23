using System.Reflection;
using InfernoCloud.Data;
using InfernoCloud.Schema;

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

var commit = typeof(Guard)
    .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
    .First(attribute => attribute.Key == "Commit")
    .Value;
Console.WriteLine($"{step}: commit {commit}, as {settings.User}.");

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

    var logins = new Logins(
        Setup: Required("DATABASE_LOGIN_SETUP"),
        Migrator: Required("DATABASE_LOGIN_MIGRATOR"),
        Server: Required("DATABASE_LOGIN_SERVER"),
        SignIn: Required("DATABASE_LOGIN_SIGNIN"),
        Jobs: Required("DATABASE_LOGIN_JOBS"),
        Master: Required("DATABASE_LOGIN_MASTER"),
        Worker: Required("DATABASE_LOGIN_WORKER")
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
    Console.WriteLine($"{step} failed: {failure.Message}");
    return 1;
}
catch (Npgsql.PostgresException refused)
{
    Console.WriteLine($"{step} failed: the database refused ({refused.SqlState} {refused.MessageText}). Nothing is changed.");
    return 1;
}
