using System.Text.Json;
using InfernoCloud.Recovery;
using Npgsql;

if (args is not [("seal" or "replay") and var step, "--isolated", var backup, var objects, var sealPath])
{
    Console.Error.WriteLine("usage: InfernoCloud.Recovery seal|replay --isolated BACKUP_ID SECURITY_OBJECT_DIRECTORY SEAL_FILE");
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};
try
{
    var variable = step == "seal" ? "INFERNO_RECOVERY_SOURCE_DATABASE" : "INFERNO_RECOVERY_TARGET_DATABASE";
    var database = Environment.GetEnvironmentVariable(variable)
        ?? throw new RecoveryRefused($"Set {variable} to the verified isolated database connection using IAM authentication.");
    var settings = new NpgsqlConnectionStringBuilder(database) { Pooling = false, IncludeErrorDetail = false };
    await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
    var entries = LedgerEvidence.ReadObjects(objects);
    if (step == "seal")
    {
        var seal = await Replay.SealAsync(source, backup, entries, stop.Token);
        LedgerEvidence.WriteSeal(sealPath, seal);
        Console.WriteLine($"Coverage inventory sealed with {entries.Count} distinct events. Keep the source fenced.");
    }
    else
    {
        var seal = LedgerEvidence.ReadSeal(sealPath);
        var count = await Replay.RestoreAsync(source, backup, seal, entries, stop.Token);
        Console.WriteLine($"Replay committed {count} missing events and invalidated restored transient access. Keep traffic stopped for verification.");
    }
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
catch (Exception refused) when (refused is IOException or JsonException or NpgsqlException or ArgumentException or OperationCanceledException)
{
    Console.Error.WriteLine($"Recovery failed ({refused.GetType().Name}).");
}
Console.Error.WriteLine("Coverage or replay is unverified. Keep the service closed.");
return 1;
