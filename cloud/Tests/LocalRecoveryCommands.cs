using System.Diagnostics;
using System.Net;
using InfernoCloud.Recovery;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The rehearsal downloads the objects using the production inventory client, then runs the
/// same offline executable an operator uses. Its scratch directory and HTTP reader belong to
/// the test. The source and target must be isolated by the caller before running the commands.
/// </summary>
internal sealed class LocalRecoveryCommands(TestCluster cluster, HttpClient reader, string bucket) : IDisposable
{
    private const string CutoverPoint = "local-rehearsal-cutover";
    private const string BackupPoint = "local-rehearsal-backup";
    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("local-recovery");

    private string CutoverSeal => Path.Combine(scratch.FullName, "cutover-seal.json");

    public async Task CutoverAsync(CancellationToken cancel)
    {
        var paths = PathsFor(CutoverPoint);
        var fencedAt = DateTimeOffset.UtcNow;
        var inventory = await VaultInventory.DownloadAsync(reader, bucket, CutoverPoint, fencedAt, fencedAt, paths.Objects, cancel);
        VaultInventory.Write(paths.Manifest, inventory);
        await RunAsync("cutover", TestCluster.Database, CutoverPoint, paths, cancel);
    }

    public async Task InventoryAsync(DateTimeOffset backupAt, CancellationToken cancel)
    {
        var paths = PathsFor(BackupPoint);
        var inventory = await VaultInventory.DownloadAsync(reader, bucket, BackupPoint, backupAt, DateTimeOffset.UtcNow, paths.Objects, cancel);
        VaultInventory.Write(paths.Manifest, inventory);
    }

    public Task<string> ReplayLossAsync(string restoredDatabase, CancellationToken cancel)
    {
        if (restoredDatabase == TestCluster.Database)
            throw new ArgumentException("The rehearsal must replay on the separate restored database.", nameof(restoredDatabase));
        return RunAsync("replay-loss", restoredDatabase, BackupPoint, PathsFor(BackupPoint), cancel);
    }

    private (string Objects, string Manifest) PathsFor(string point) =>
        (Path.Combine(scratch.FullName, point + "-objects"), Path.Combine(scratch.FullName, point + "-manifest.json"));

    private async Task<string> RunAsync(
        string step,
        string database,
        string point,
        (string Objects, string Manifest) paths,
        CancellationToken cancel
    )
    {
        var (host, port) = cluster.Server;
        // run-suite.sh starts each shard on its own private PostgreSQL socket.
        var localSocket = Path.IsPathFullyQualified(host) && host == Environment.GetEnvironmentVariable("INFERNO_TEST_POSTGRES_DATA");
        if (!localSocket && !string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) &&
            (!IPAddress.TryParse(host, out var address) || !IPAddress.IsLoopback(address)))
            throw new InvalidOperationException("The local recovery executable requires a loopback PostgreSQL server or the test shard socket.");

        var recovery = typeof(Replay).Assembly.Location;
        if (!File.Exists(recovery) || !File.Exists(Path.ChangeExtension(recovery, ".runtimeconfig.json")))
            throw new InvalidOperationException("The compiled recovery executable is missing. Build the cloud solution before the rehearsal.");

        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = port,
            Database = database,
            Username = TestCluster.Logins.Migrator,
            Pooling = false,
            SslMode = SslMode.Disable,
            IncludeErrorDetail = false,
        };
        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            WorkingDirectory = scratch.FullName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { recovery, step, "--isolated", point, paths.Objects, paths.Manifest, CutoverSeal })
            start.ArgumentList.Add(argument);

        // Pass only the host's runtime discovery settings and our credential-free fixture
        // connection. The operator's production environment has no place in this child.
        start.Environment.Clear();
        foreach (var name in new[] { "PATH", "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64", "DOTNET_ROOT_X86", "SystemRoot" })
            if (Environment.GetEnvironmentVariable(name) is { } value)
                start.Environment[name] = value;
        start.Environment[step == "cutover" ? "INFERNO_RECOVERY_SOURCE_DATABASE" : "INFERNO_RECOVERY_TARGET_DATABASE"] = connection.ConnectionString;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(1));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the recovery executable.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (process.HasExited)
            {
                // The executable exited before we could terminate it.
            }
            await process.WaitForExitAsync();
            await Task.WhenAll(output, errors);
            cancel.ThrowIfCancellationRequested();
            throw new TimeoutException($"Local recovery {step} timed out.");
        }
        await Task.WhenAll(output, errors);

        // The executable reports a sanitized refusal on error, but an unexpected failure
        // may have produced a runtime stack trace. Do not include the child's stderr in CI.
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Local recovery {step} refused or failed (exit {process.ExitCode}).");
        return await output;
    }

    public void Dispose()
    {
        reader.Dispose();
        scratch.Delete(recursive: true);
    }
}
