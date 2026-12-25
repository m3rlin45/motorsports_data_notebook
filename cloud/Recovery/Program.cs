using InfernoCloud.Recovery;
using Npgsql;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};

if (args is not (["replay"] or ["originals"] or ["originals", "apply"]))
{
    Console.Error.WriteLine("usage: InfernoCloud.Recovery replay | originals [apply] < LISTING");
    return 2;
}

try
{
    if (args[0] == "originals")
    {
        await using var restored = Database("INFERNO_RECOVERY_TARGET_DATABASE");
        var files = await Originals.ReconcileAsync(restored, Console.In, args.Length == 2, stop.Token);
        Console.WriteLine($"{files.Kept} files have their original. {files.Gone} have none and count as purged. {files.Found} originals had no file, and their team's owner has them now.");
        Console.WriteLine($"{files.Interrupted} interrupted uploads closed. {files.Imports} files to import again.");
        if (files.Unknown > 0)
            Console.WriteLine($"{files.Unknown} originals belong to a team without an owner here. Copy them aside: the hourly job removes originals without a file.");
        Console.WriteLine(args.Length == 2 ? "Applied." : "Nothing is changed. Run it with \"apply\" to do this.");
        return 0;
    }

    await using var source = Database("INFERNO_RECOVERY_SOURCE_DATABASE");
    await using var target = Database("INFERNO_RECOVERY_TARGET_DATABASE");
    var result = await Replay.RestoreAsync(source, target, stop.Token);
    Console.WriteLine($"Replayed {result.ReplayedOperations} operations ({result.ReplayedEvents} events).");
    Console.WriteLine("Restored access invalidated. Keep traffic stopped for verification.");
    return 0;
}
catch (RecoveryRefused refused)
{
    Console.Error.WriteLine(refused.Message);
}
catch (PostgresException refused)
{
    Console.Error.WriteLine($"Recovery database refused the operation ({refused.SqlState}).");
}
catch (Exception refused) when (refused is NpgsqlException or ArgumentException or InvalidOperationException or OperationCanceledException or TimeoutException)
{
    Console.Error.WriteLine($"Recovery failed ({refused.GetType().Name}).");
}
Console.Error.WriteLine("Recovery is unverified. Keep the service closed.");
return 1;

static NpgsqlDataSource Database(string variable)
{
    var database = Environment.GetEnvironmentVariable(variable);
    if (string.IsNullOrWhiteSpace(database))
        throw new RecoveryRefused($"Set {variable} to the verified, isolated database connection privately.");
    var settings = new NpgsqlConnectionStringBuilder(database) { Pooling = false, IncludeErrorDetail = false };
    if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrWhiteSpace(settings.Database) || string.IsNullOrWhiteSpace(settings.Username))
        throw new RecoveryRefused($"Set an explicit host, database and login in {variable}.");
    return NpgsqlDataSource.Create(settings.ConnectionString);
}
