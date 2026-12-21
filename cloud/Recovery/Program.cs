using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using InfernoCloud.Recovery;
using Npgsql;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    stop.Cancel();
};
try
{
    if (args is ["inventory", "--isolated", var bucket, var point, var pointAt, var fencedAt, var directory, var manifestPath])
    {
        var token = Environment.GetEnvironmentVariable("INFERNO_RECOVERY_VAULT_TOKEN")
            ?? throw new RecoveryRefused("Set the independent vault administrator's short-lived access token privately.");
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var manifest = await VaultInventory.DownloadAsync(client, bucket, point,
            DateTimeOffset.Parse(pointAt, CultureInfo.InvariantCulture), DateTimeOffset.Parse(fencedAt, CultureInfo.InvariantCulture), directory, stop.Token);
        VaultInventory.Write(manifestPath, manifest);
        Console.WriteLine($"Independently downloaded {manifest.Objects.Length} generation-pinned security objects. Keep the source fenced.");
        return 0;
    }
    if (args is not [("cutover" or "seal" or "replay" or "replay-loss") and var step, "--isolated", var backup, var objects, var manifestFile, var sealPath])
    {
        Console.Error.WriteLine("usage: InfernoCloud.Recovery inventory --isolated BUCKET POINT_ID POINT_AT FENCED_AT SECURITY_DIR MANIFEST");
        Console.Error.WriteLine("       InfernoCloud.Recovery cutover|seal|replay|replay-loss --isolated POINT_ID SECURITY_DIR MANIFEST SEAL_FILE");
        return 2;
    }
    var exportingSource = step is "cutover" or "seal";
    var variable = exportingSource ? "INFERNO_RECOVERY_SOURCE_DATABASE" : "INFERNO_RECOVERY_TARGET_DATABASE";
    var database = Environment.GetEnvironmentVariable(variable)
        ?? throw new RecoveryRefused($"Set {variable} to the verified isolated database connection using IAM authentication.");
    var settings = new NpgsqlConnectionStringBuilder(database) { Pooling = false, IncludeErrorDetail = false };
    await using var source = NpgsqlDataSource.Create(settings.ConnectionString);
    var exported = VaultInventory.Read(manifestFile);
    var evidence = LedgerEvidence.ReadObjects(objects, exported);
    if (exportingSource)
    {
        var seal = await Replay.SealAsync(source, backup, exported, evidence, step == "cutover", stop.Token);
        LedgerEvidence.WriteSeal(sealPath, seal);
        Console.WriteLine($"Coverage inventory sealed with {seal.Operations.Length} committed operations and {seal.Aborted.Length} reconciled attempts. Keep the source fenced.");
    }
    else
    {
        var seal = LedgerEvidence.ReadSeal(sealPath);
        var result = await Replay.RestoreAsync(source, backup, seal, exported, evidence, step == "replay-loss", stop.Token);
        Console.WriteLine($"Replay committed {result.ReplayedOperations} operations ({result.ReplayedEvents} events); quarantined {result.QuarantinedOperations} unresolved attempts; {result.SnapshotProvenOperations} unconfirmed operations present in the snapshot.");
        Console.WriteLine("Restored transient access invalidated. Keep traffic stopped for verification.");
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
catch (Exception refused) when (refused is IOException or JsonException or NpgsqlException or ArgumentException or FormatException
    or OperationCanceledException or HttpRequestException or InvalidOperationException or KeyNotFoundException)
{
    Console.Error.WriteLine($"Recovery failed ({refused.GetType().Name}).");
}
Console.Error.WriteLine("Coverage or replay is unverified. Keep the service closed.");
return 1;
