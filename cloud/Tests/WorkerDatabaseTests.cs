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

    [Fact]
    public async Task ReplayHasOneWinnerAndFinishesOnlyAfterTheLastLoad()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var other = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        var db = new WorkerDatabase(main);
        var runner = new SystemDatabase(jobs);
        var files = new List<Guid>();
        var records = new List<Guid>();
        foreach (var name in "abc")
        {
            var id = await StoreAsync(team.Team, team.Person, name);
            await db.StartAsync(team.Team, id, Cancel);
            records.Add(Assert.Single((await db.ParsedAsync(team.Team, id, [Recording(name)], Cancel))!));
            Assert.True(await db.EndAsync(team.Team, id, "loaded", null, Cancel));
            files.Add(id);
        }
        var batch = Guid.CreateVersion7();
        Assert.Equal(0, await db.ReplayAsync(other.Team, batch, [.. records], Cancel));
        Assert.Equal(3, await db.ReplayAsync(team.Team, batch, [.. records], Cancel));
        Assert.Equal(0, await db.ReplayAsync(team.Team, batch, [.. records], Cancel));
        var a = await StoreAsync(team.Team, team.Person, 'd', "1 hour");
        var b = await StoreAsync(team.Team, team.Person, 'e', "1 hour");
        var c = await StoreAsync(other.Team, other.Person, 'a', "1 hour");
        await HandAsync("update team.recording set replay_at = clock_timestamp()-interval '42 minutes' where replay_batch = @batch", ("batch", batch));
        var turn = await runner.OverdueImportsAsync(3, Cancel);
        Assert.Contains((team.Team, a), turn);
        Assert.Contains((other.Team, c), turn);
        Assert.Contains((team.Team, files[0]), turn);
        var rest = await runner.OverdueImportsAsync(20, Cancel);
        Assert.Contains((team.Team, b), rest);
        Assert.Equal(3, rest.Count);
        Assert.Empty(await runner.OverdueImportsAsync(100, Cancel));

        // A task that never arrived is eligible again after its dispatch expires.
        await HandAsync("update team.raw_file set dispatched_at = now()-interval '16 minutes' where id = @id", ("id", files[0]));
        Assert.Equal([(team.Team, files[0])], await runner.OverdueImportsAsync(200, Cancel));

        for (int i = 0; i < files.Count; i++)
        {
            var file = files[i];
            var first = Guid.CreateVersion7();
            var retry = Guid.CreateVersion7();
            await db.StartAsync(team.Team, file, Cancel, first);
            await db.StartAsync(team.Team, file, Cancel, retry);
            Assert.Null(await db.ParsedAsync(team.Team, file, [Recording('x')], Cancel, first));
            Assert.Equal([records[i]], (await db.ParsedAsync(team.Team, file, [Recording("abc"[i])], Cancel, retry))!);
            Assert.False(await db.EndAsync(team.Team, file, "loaded", null, Cancel, first));
            Assert.True(await db.EndAsync(team.Team, file, "loaded", null, Cancel, retry));
            Assert.False(await db.EndAsync(team.Team, file, "failed", "late", Cancel, retry));
            using var progress = System.Text.Json.JsonDocument.Parse(await runner.ImportProgressAsync(Cancel));
            var parent = progress.RootElement[0];
            Assert.Equal(i + 1, parent.GetProperty("loaded").GetInt32());
            Assert.True(parent.GetProperty("elapsed_seconds").GetInt32() >= 2520);
            Assert.Equal(i == 2, parent.GetProperty("complete").GetBoolean());
        }
        Assert.Equal(0, await db.ReplayAsync(team.Team, batch, [.. records], Cancel));
        var again = Guid.CreateVersion7();
        Assert.Equal(2, await db.ReplayAsync(team.Team, again, [records[0], records[1]], Cancel));
        await db.StartAsync(team.Team, files[0], Cancel);
        await db.ParsedAsync(team.Team, files[0], [Recording('a')], Cancel);
        Assert.True(await db.EndAsync(team.Team, files[0], "loaded", null, Cancel));
        Assert.Equal(1, await db.ReplayAsync(team.Team, Guid.CreateVersion7(), [records[0]], Cancel));
        Assert.Equal(2L, await Look<long>("select count(*) from team.recording where replay_batch = @batch and replay_done is null", ("batch", again)));
        Assert.True(await Look<bool>("select bool_and(stored_at<=parsed_at and parsed_at<=loaded_at) from team.raw_file where import_state = 'loaded'"));
    }
}
