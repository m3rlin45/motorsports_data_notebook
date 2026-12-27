using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class EnteredCopyTests(TestCluster cluster)
{
    [Fact]
    public async Task ACommittedRenameAdvancesItsStampAndDeletionHidesOnlyThatTeam()
    {
        var cancel = TestContext.Current.CancellationToken;
        await World.DeployAsync(cluster, cancel);
        var team = await World.MakeTeamAsync(cluster, "outside", cancel);
        var other = await World.MakeTeamAsync(cluster, "inside", cancel);
        await using var db = cluster.Service(TestCluster.Logins.Server);
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        var repair = new SystemDatabase(jobs);
        var api = new TeamDatabase(db);
        var id = Guid.NewGuid();
        async Task<JsonArray> Save(string kind, object data, long? rowVersion = null)
        {
            var request = new RaceWrite(team.Team, team.Person, team.Membership, Guid.NewGuid(), kind, id,
                JsonSerializer.SerializeToElement(data), rowVersion);
            var admitted = await api.InRequestAsync(team.Hash, Permissions.RaceWrite, async transaction =>
            {
                var store = new RaceStore(transaction);
                Assert.Equal("stored", await store.WriteAsync(request));
                return store.Entered;
            }, cancel);
            return JsonNode.Parse(Assert.IsType<Entry<string>.Admitted>(admitted).Answer)!.AsArray();
        }

        var first = Assert.Single(await Save("car", new { name = "New" }))!;
        var renamed = Assert.Single(await Save("car", new { name = "Changed" }, 1))!;
        Assert.Equal(first["row_key"]!.GetValue<string>(), renamed["row_key"]!.GetValue<string>());
        Assert.Equal("2", renamed["data_version"]!.GetValue<string>());
        Assert.Equal("Changed", JsonNode.Parse((string)renamed["payload"]!)!["name"]!.GetValue<string>());
        var deleted = Assert.Single(await Save("delete", new { type = "car" }, 2))!;
        Assert.Null(deleted["payload"]);
        Assert.True((bool)deleted["deleted"]!);
        Assert.DoesNotContain(id.ToString(), deleted.ToJsonString());
        Assert.Equal("[]", await repair.EnteredRowsAsync(other.Team, cancel));
        var restored = Assert.Single(await Save("restore", new { type = "car" }, 3))!;
        Assert.Equal("4", (string)restored["data_version"]!);
        Assert.False((bool)restored["deleted"]!);
        Assert.Equal(restored["row_key"]!.GetValue<string>(), Assert.Single(JsonNode.Parse(await repair.EnteredRowsAsync(team.Team, cancel))!.AsArray())!["row_key"]!.GetValue<string>());
        Assert.Contains(team.Team, await repair.EnteredTeamsAsync(cancel));
    }

    [Fact]
    public async Task MissingAndPartialRowsAreRepairedByKeyNotTheLargestVersion()
    {
        var team = Guid.NewGuid();
        var send = new Handler();
        using var http = new HttpClient(send);
        var copy = new EnteredCopy(new GoogleApi(http, new Account()), "test");
        const string source = """
            [{"kind":"car","row_key":"one","data_version":"7","deleted":false,"payload":"{}"},
             {"kind":"car","row_key":"two","data_version":"6","deleted":true,"payload":null}]
            """;
        var report = await copy.RepairAsync(team, source, TestContext.Current.CancellationToken);
        Assert.Equal((2, 1), report);
        var upload = Assert.Single(send.Packets);
        Assert.Contains($"/datasets/team_{team:N}/tables/entered_rows/insertAll", upload.Uri);
        Assert.Contains("two:6", upload.Body);
        Assert.DoesNotContain("one:7", upload.Body);
        Assert.Contains("ORDER BY data_version DESC", send.Views);
        Assert.Contains("NOT deleted", send.Views);
        Assert.DoesNotContain("person.name", send.Views);
        Assert.DoesNotContain("team.note", send.Views);
        Assert.Contains("approved_stint_window", send.Views);
        Assert.Contains("PARTITION BY period_id, recording_id ORDER BY revision DESC", send.Views);
        Assert.Contains("l.serial=f.device_serial", send.Views);
        Assert.Contains("b.stint_id=r.id AND b.car_id=c.id AND b.logger_id=l.id", send.Views);
        Assert.Contains("a.clock_revision=COALESCE(k.revision, 0)", send.Views);
        Assert.Contains("first_ms < limit_ms", send.Views);
        Assert.DoesNotContain("sample_file", send.Views);
        send.Refuse = true;
        await Assert.ThrowsAsync<AttemptFailed>(() => copy.AppendAsync(team, source, TestContext.Current.CancellationToken));
    }

    private sealed class Account : IGoogleIdentity
    {
        public Task<string> AccessTokenAsync(CancellationToken cancel) => Task.FromResult("access");
        public Task<string> IdentityTokenAsync(string audience, CancellationToken cancel) => throw new InvalidOperationException();
        public Task<string> EmailAsync(CancellationToken cancel) => throw new InvalidOperationException();
    }

    private sealed class Handler : HttpMessageHandler
    {
        public bool Refuse { get; set; }
        public List<(string Uri, string Body)> Packets { get; } = [];
        public string Views { get; private set; } = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var path = request.RequestUri!.AbsolutePath;
            string answer = "{}";
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancel);
            if (path.EndsWith("/entered_schema_2", StringComparison.Ordinal)) return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (path.EndsWith("/insertAll", StringComparison.Ordinal))
            {
                Packets.Add((path, body));
                if (Refuse) answer = """{"insertErrors":[{"index":1}]}""";
            }
            if (path.EndsWith("/queries", StringComparison.Ordinal))
            {
                var query = (string)JsonNode.Parse(body)!["query"]!;
                if (query.StartsWith("CREATE", StringComparison.Ordinal)) Views = query;
                answer = query.StartsWith("SELECT", StringComparison.Ordinal)
                    ? """{"jobComplete":true,"rows":[{"f":[{"v":"car"},{"v":"one"},{"v":"7"},{"v":"false"}]}]}"""
                    : """{"jobComplete":true}""";
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) };
        }
    }
}
