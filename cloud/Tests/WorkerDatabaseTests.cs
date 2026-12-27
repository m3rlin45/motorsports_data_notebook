using InfernoCloud.Data;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class WorkerDatabaseTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static ParsedRecording Recording(char print, string? comment = null) =>
        new(new string(print, 64), "1234", 1_777_600_984_123, "gps", 60_000, 1_000, new DeclaredDetails("A. Driver", null, "Fuji", null, null, comment), Periods: [new(5000, 25000, 15)]);

    private async Task<Guid> StoreAsync(Guid team, Guid person, char digest, string age = "1 minute")
    {
        var id = Guid.CreateVersion7();
        await HandAsync(
            """
            insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, stored_at)
            values (@team, @id, @digest, 10, 'a.xrk', @person, now() - @age::interval, now() - @age::interval + interval '24 hours', 'stored', now() - @age::interval)
            """, ("team", team), ("id", id), ("digest", new string(digest, 64)), ("person", person), ("age", age));
        return id;
    }

    private async Task HandAsync(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private Task<string> StateAsync(Guid file) =>
        Look<string>("select coalesce(import_state, 'waiting') || coalesce(':' || import_reason, '') from team.raw_file where id = @id", ("id", file));

    [Fact]
    public async Task TwoFilesOfOneRecordingShareItAndARepeatChangesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var other = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var xrk = await StoreAsync(team.Team, team.Person, 'a');
        var xrz = await StoreAsync(team.Team, team.Person, 'b');
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        var worker = new WorkerDatabase(main);

        Assert.Equal(new ImportFile("parsing", new string('a', 64), 10), await worker.StartAsync(team.Team, xrk, Cancel));
        Assert.Equal(new ImportFile(null, null, null), await worker.StartAsync(other.Team, xrk, Cancel));
        var first = Assert.Single((await worker.ParsedAsync(team.Team, xrk, [Recording('1')], Cancel))!);
        Assert.Equal("parsed", (await worker.StartAsync(team.Team, xrk, Cancel)).Status);
        Assert.Equal([first], (await worker.ParsedAsync(team.Team, xrk, [Recording('1')], Cancel))!);

        await worker.StartAsync(team.Team, xrz, Cancel);
        // What was typed is each file's own.
        Assert.Equal([first], (await worker.ParsedAsync(team.Team, xrz, [Recording('1', "typed later")], Cancel))!);
        Assert.Equal("-, typed later", await Look<string>("select string_agg(coalesce(comment, '-'), ', ' order by raw_file_id) from team.recording_source where driver = 'A. Driver' and vehicle is null"));
        Assert.Equal(1L, await Look<long>("select count(*) from team.recording where t0_utc = '2026-05-01 02:03:04.123Z'"));

        Assert.Equal(2L, await Look<long>("select count(*) from team.recording_source where pit_starts=array[5000]::bigint[] and pit_limits=array[25000]::bigint[] and pit_proof=array[15]"));
        Assert.True(await worker.EndAsync(team.Team, xrk, "loaded", null, Cancel));
        Assert.False(await worker.EndAsync(team.Team, xrk, "failed", "late", Cancel));
        Assert.Null(await worker.ParsedAsync(team.Team, xrk, [Recording('2')], Cancel));
        Assert.Equal("loaded", await StateAsync(xrk));
    }

    [Fact]
    public async Task AFileDeletedOrRejectedIsNotImported()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var gone = await StoreAsync(team.Team, team.Person, 'a');
        var bad = await StoreAsync(team.Team, team.Person, 'b');
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        var worker = new WorkerDatabase(main);

        await worker.StartAsync(team.Team, gone, Cancel);
        await HandAsync("update team.raw_file set deleted_at = now() where id = @id", ("id", gone));
        Assert.Null(await worker.ParsedAsync(team.Team, gone, [Recording('1')], Cancel));
        Assert.Null((await worker.StartAsync(team.Team, gone, Cancel)).Status);
        Assert.Equal(0L, await Look<long>("select count(*) from team.recording"));

        await worker.StartAsync(team.Team, bad, Cancel);
        Assert.True(await worker.EndAsync(team.Team, bad, "rejected", "unreadable", Cancel));
        Assert.Equal("rejected", (await worker.StartAsync(team.Team, bad, Cancel)).Status);
        Assert.Equal("rejected:unreadable", await StateAsync(bad));
    }

    [Fact]
    public async Task TheHourlyCheckFailsWhatStoppedAndFindsWhatNeverStarted()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var stopped = await StoreAsync(team.Team, team.Person, 'a', "3 hours");
        var lost = await StoreAsync(team.Team, team.Person, 'b', "2 hours");
        var fresh = await StoreAsync(team.Team, team.Person, 'c');
        var unloaded = await StoreAsync(team.Team, team.Person, 'd', "1 hour");
        var neverLoaded = await StoreAsync(team.Team, team.Person, 'e', "26 hours");
        const string at = "update team.raw_file set import_state = @state, import_at = now() - @age::interval where id = @id";
        await HandAsync(at, ("state", "parsing"), ("age", "2 hours"), ("id", stopped));
        await HandAsync(at, ("state", "parsed"), ("age", "61 minutes"), ("id", unloaded));
        await HandAsync(at, ("state", "parsed"), ("age", "25 hours"), ("id", neverLoaded));

        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        Assert.Equal([(team.Team, lost), (team.Team, unloaded)], await new SystemDatabase(jobs).OverdueImportsAsync(100, Cancel));
        Assert.Equal("failed:stopped", await StateAsync(stopped));
        Assert.Equal("failed:stopped", await StateAsync(neverLoaded));
        Assert.Equal("parsed", await StateAsync(unloaded));
        Assert.Equal("waiting", await StateAsync(fresh));

        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        Assert.Equal("parsing", (await new WorkerDatabase(main).StartAsync(team.Team, stopped, Cancel)).Status);
    }
}
