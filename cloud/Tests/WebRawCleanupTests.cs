using System.Net;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Jobs;
using InfernoCloud.Service;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

public sealed partial class WebApiTests
{
    private sealed class CleanupStorage : IUploadStorage, IRawCleanupStorage
    {
        public Dictionary<(Guid Team, string Hash), RawObject> Objects { get; } = [];
        public Func<Task>? OnCommit { get; set; }
        public Func<Task>? OnList { get; set; }
        public string? FailHash { get; set; }
        public List<RawObject> Deletes { get; } = [];

        public Task<string> StartAsync(Guid teamId, Guid id, long size, CancellationToken cancel) =>
            Task.FromResult($"https://storage.googleapis.com/upload/storage/v1/b/test/o?upload_id=private-{id}");

        public void Plant(Guid teamId, string hash, int ageHours = 72)
        {
            Objects.TryAdd((teamId, hash), new RawObject(teamId, hash, 1, DateTimeOffset.UtcNow.AddHours(-ageHours)));
        }

        public async Task CommitAsync(Guid teamId, Guid id, long size, string sha256, CancellationToken cancel)
        {
            // Verification and promotion can succeed before the catalog accepts the file.
            Plant(teamId, sha256);
            if (OnCommit is { } work)
            {
                await work();
            }
        }

        public Task CancelAsync(string url, CancellationToken cancel) => Task.CompletedTask;

        public async Task<RawObjectPage> ListRawAsync(string? cursor, int limit, CancellationToken cancel)
        {
            var page = Objects.Values
                .OrderBy(item => Key(item), StringComparer.Ordinal)
                .Where(item => cursor is null || string.CompareOrdinal(Key(item), cursor) > 0)
                .Take(limit + 1)
                .ToArray();
            if (OnList is { } work)
            {
                await work();
            }

            return new RawObjectPage(page.Take(limit).ToArray(), 0, page.Length > limit ? Key(page[limit - 1]) : null);
        }

        private static string Key(RawObject item) => $"{item.TeamId:D}/{item.Sha256}";

        public Task<bool> RawExistsAsync(Guid teamId, string sha256, CancellationToken cancel) =>
            Task.FromResult(Objects.ContainsKey((teamId, sha256)));

        public Task<bool> DeleteRawAsync(RawObject item, CancellationToken cancel)
        {
            Deletes.Add(item);
            if (item.Sha256 == FailHash)
            {
                throw new UploadStorageFailed("private provider response");
            }

            if (Objects.TryGetValue((item.TeamId, item.Sha256), out var current) && current.Generation != item.Generation)
            {
                return Task.FromResult(false);
            }

            Objects.Remove((item.TeamId, item.Sha256));
            return Task.FromResult(true);
        }
    }

    [Fact]
    public async Task CleanupRemovesAnUnpublishedCopyButPreservesACommitOrNewReservationThatArrivedAfterListing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var storage = new CleanupStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
        var owner = await EnrolAsync(site);
        var session = await SignInAsync(web, site, owner);
        var lost = new string('a', 64);
        var retry = new string('b', 64);
        var fresh = new string('c', 64);
        var recent = new string('d', 64);
        var missing = new string('e', 64);

        async Task<Guid> Start(string hash)
        {
            var answer = await web.PostAsync(Init, JsonSerializer.Serialize(new { name = "sample.xrk", size = 100L, sha256 = hash, modifiedMs = 0 }),
                cookie: session.Cookie, mark: session.Mark);
            Assert.Equal(HttpStatusCode.OK, answer.Status);
            return answer.Json.GetProperty("id").GetGuid();
        }

        Task<WebAnswer> Finish(Guid id) =>
            web.PostAsync(Commit, JsonSerializer.Serialize(new { id }), cookie: session.Cookie, mark: session.Mark);

        var lostId = await Start(lost);
        storage.OnCommit = async () => Assert.Equal(HttpStatusCode.OK, (await web.EndAsync(session)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Finish(lostId)).Status);
        Assert.True(storage.Objects.ContainsKey((owner.Team, lost)));
        storage.OnCommit = null;

        await Hand("""
            update team.raw_file set created_at = now() - interval '25 hours', expires_at = now() - interval '1 hour'
            where team_id = @team and id = @id
            """, ("team", owner.Team), ("id", lostId));
        session = await SignInAsync(web, site, owner);
        storage.Plant(owner.Team, retry);
        storage.Plant(owner.Team, fresh);
        storage.Plant(owner.Team, recent, 12);
        var missingId = await Start(missing);
        Assert.Equal(HttpStatusCode.OK, (await Finish(missingId)).Status);
        storage.Objects.Remove((owner.Team, missing));

        var freshId = Guid.Empty;
        storage.OnList = async () =>
        {
            // Both operations happen after GCS has selected the candidate page.
            Assert.Equal(HttpStatusCode.OK, (await Finish(await Start(retry))).Status);
            freshId = await Start(fresh);
        };

        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        var runner = new SystemDatabase(jobs);
        using var output = new StringWriter();
        Assert.False(await RawCleanup.RunAsync(runner, storage, output, Cancel)); // missing stored file
        Assert.Equal(lost, Assert.Single(storage.Deletes).Sha256);
        Assert.False(storage.Objects.ContainsKey((owner.Team, lost)));
        Assert.True(storage.Objects.ContainsKey((owner.Team, retry)));
        Assert.True(storage.Objects.ContainsKey((owner.Team, fresh)));
        Assert.True(storage.Objects.ContainsKey((owner.Team, recent)));
        Assert.Contains($"raw missing: team {owner.Team}, file {missingId}.", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await Finish(freshId)).Status);
    }

    [Fact]
    public async Task AFailedOriginalDeletionDoesNotStrandLaterPages()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var storage = new CleanupStorage();
        for (var value = 1; value <= 21; value++)
        {
            storage.Plant(team.Team, value.ToString("x64"));
        }

        storage.FailHash = 1.ToString("x64");
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        var runner = new SystemDatabase(jobs);
        using var output = new StringWriter();
        Assert.False(await RawCleanup.RunAsync(runner, storage, output, Cancel));
        Assert.Equal(20, storage.Deletes.Count);
        Assert.Equal(2, storage.Objects.Count);
        Assert.NotNull(await runner.RawObjectCursorAsync(Cancel));
        Assert.DoesNotContain("private provider response", output.ToString(), StringComparison.Ordinal);

        Assert.True(await RawCleanup.RunAsync(runner, storage, output, Cancel));
        Assert.Equal(21.ToString("x64"), storage.Deletes[^1].Sha256);
        Assert.Null(await runner.RawObjectCursorAsync(Cancel));

        storage.FailHash = null;
        Assert.True(await RawCleanup.RunAsync(runner, storage, output, Cancel));
        Assert.Empty(storage.Objects);
    }
}
