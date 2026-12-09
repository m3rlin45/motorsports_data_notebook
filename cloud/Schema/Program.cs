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
    await using var database = Database.Open(settings, ConnectionBudget.Step, token.GetAsync);
    var result = await Guard.RunAsync(database, logins, Required("DATABASE_ADMIN_ROLE"), stop.Token);
    foreach (var line in result.Lines)
    {
        Console.WriteLine(line);
    }

    return result.Passed ? 0 : 1;
}

await using (var database = Database.Open(settings, ConnectionBudget.Step, token.GetAsync, TimeSpan.Zero))
{
    foreach (var line in await Migrator.RunAsync(database, MigrationFile.Shipped(), stop.Token))
    {
        Console.WriteLine(line);
    }
}

return 0;
