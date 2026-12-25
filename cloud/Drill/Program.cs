using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Recovery;
using Npgsql;

const string project = "inferno-racing-staging";
try
{
    // Construct both sockets here. No input can select main or a different project.
    var run = Guid.ParseExact(Environment.GetEnvironmentVariable("DRILL_ID")!, "D").ToString("N")[..20];
    var fixture = JsonElement.Parse(Convert.FromBase64String(Environment.GetEnvironmentVariable("FIXTURE")!));
    using var token = new MetadataToken();
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
    var cancel = timeout.Token;
    NpgsqlDataSource Open(string side) => Database.Open(
        new DatabaseSettings($"/cloudsql/{project}:asia-northeast1:drill-{side}-{run}", "inferno", $"migrator@{project}.iam"),
        1, token.GetAsync
    );
    await using var source = Open("source");
    await using var target = Open("target");
    await Evidence.CheckAsync(source, fixture, revoked: true, cancel);
    await Evidence.CheckAsync(target, fixture, revoked: false, cancel);
    var first = await Replay.RestoreAsync(source, target, cancel);
    await Evidence.CheckAsync(target, fixture, revoked: true, cancel);
    var second = await Replay.RestoreAsync(source, target, cancel);
    await Evidence.CheckAsync(target, fixture, revoked: true, cancel);
    await Evidence.CheckAsync(source, fixture, revoked: true, cancel);
    if (first.ReplayedEvents < 1 || second != new Replay.Result(0, 0))
        throw new InvalidOperationException("Unexpected replay counts.");
    if (Environment.GetEnvironmentVariable("ORIGINALS") is { Length: > 0 } encoded)
    {
        var listing = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        var files = await Originals.ReconcileAsync(target, new StringReader(listing), apply: true, cancel);
        var again = await Originals.ReconcileAsync(target, new StringReader(listing), apply: true, cancel);
        if (again is not { Gone: 0, Found: 0, Interrupted: 0 } || again.Kept != files.Kept + files.Found)
            throw new InvalidOperationException("Reconciling the originals twice did not settle.");
        Console.WriteLine($"Originals: {files}.");
    }

    Console.WriteLine($"Verified the revoked passkey and uploader and both retained owners. First replay {first.ReplayedEvents} events. Second replay 0.");
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error switch
    {
        RecoveryRefused refusal => refusal.Message,
        PostgresException database => $"Database refused ({database.SqlState}).",
        _ => $"Drill failed ({error.GetType().Name}).",
    });
    return 1;
}
