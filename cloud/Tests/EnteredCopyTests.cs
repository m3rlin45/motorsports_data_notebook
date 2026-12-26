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
            var admitted = await api.InRequestAsync(team.Hash, async transaction =>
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

    [Fact]
    public async Task FixedReadsRejectUnknownSelectorsAndCheckAuthorityBeforeEachPage()
    {
        foreach (var relation in new[] { "SELECT * FROM laps", "files", "samples", "samples_raw", "authorized", "other.laps", "files/../../x", "laps LIMIT 1" })
            Assert.False(new TelemetryQuery(relation, ["one"]).Valid());
        foreach (var sessions in new string[]?[] { null, [], new string[65] })
            Assert.False(new TelemetryQuery("samples", sessions, ["speed_ms"]).Valid());
        Assert.False(new TelemetryQuery("samples", ["one"], new string[33]).Valid());
        Assert.False(new TelemetryQuery("laps", null, ["speed_ms"]).Valid());
        Assert.Contains("WHERE lap_type = 'full' ORDER BY session_id, lap_num", new TelemetryQuery("full_laps", null).Plan());
        foreach (var relation in new[] { "setups", "measurements", "conditions" })
        {
            var plan = new TelemetryQuery(relation, null).Plan();
            Assert.Contains("stint_id AS stint_uuid, context FROM visible", plan, StringComparison.Ordinal);
            Assert.EndsWith($"FROM {relation}", plan, StringComparison.Ordinal);
        }
        var query = new TelemetryQuery("schedule", null);
        var team = Guid.NewGuid();
        using var http = new HttpClient(new TwoPages(team));
        var copy = new EnteredCopy(new GoogleApi(http, new Account()), "test");
        using var result = new MemoryStream();
        int checks = 0;
        await Assert.ThrowsAsync<RaceRefused>(() => copy.QueryTelemetryAsync(team, [], query, "approved",
            () => Task.FromResult(++checks == 1), result, TestContext.Current.CancellationToken));
        var lines = System.Text.Encoding.UTF8.GetString(result.ToArray());
        Assert.Contains("permitted", lines);
        Assert.Contains("\"types\":[\"STRING\",\"INTEGER\"]", lines);
        Assert.DoesNotContain("revoked", lines);
        Assert.DoesNotContain("complete", lines);
    }

    [Fact]
    public void FiguresAndCatalogUseOnlyAuthorizedTicks()
    {
        foreach (var relation in new[] { "corner_figures", "lap_figures", "catalog" })
        {
            var plan = new TelemetryQuery(relation, ["active"]).Plan();
            Assert.Contains("WHERE s.tick_ms >= low AND s.tick_ms < high", plan);
            Assert.EndsWith($"SELECT * FROM {relation}", plan);
        }
        Assert.Contains("c.factor, c.bias, c.unit", new TelemetryQuery("catalog", null).Plan());
        Assert.Contains("selected_motion", new TelemetryQuery("lap_figures", ["active"]).Plan());
        Assert.False(new TelemetryQuery("lap_figures", null).Valid());
        Assert.False(new TelemetryQuery("corner_figures", new string[65]).Valid());
    }

    [Fact]
    public async Task SamplesBindChannelsAndPackOnlyTheRequestedWindows()
    {
        var team = Guid.NewGuid();
        var window = new TelemetryWindow("active", Guid.NewGuid(), Guid.NewGuid(), "car", "vehicle", 0, 15, 101, null, null, null, 0, null,
            DateTime.UnixEpoch, DateTime.UnixEpoch.AddSeconds(1), 0, 1000, DateTime.UnixEpoch);
        using var http = new HttpClient(new PackedSamples(window));
        var copy = new EnteredCopy(new GoogleApi(http, new Account()), "test");
        using var result = new MemoryStream();
        Task Read(string[] sessions) => copy.QueryTelemetryAsync(team, [window, window with { session = "hidden" }],
            new("samples", sessions, ["speed_ms"]), "approved", () => Task.FromResult(true), result, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<RaceRefused>(() => Read(["active", "missing"]));
        await Read(["active"]);
        var lines = System.Text.Encoding.UTF8.GetString(result.ToArray()).Trim().Split('\n');
        Assert.Equal("""["active","speed_ms",[15,15,100],[11.5,null,0]]""", lines[1]);
        Assert.Equal("""{"complete":true}""", lines[2]);
    }

    private sealed class PackedSamples(TelemetryWindow window) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancel))!;
            var sql = (string)body["query"]!;
            Assert.Contains("WHERE s.tick_ms >= low AND s.tick_ms < high", sql);
            Assert.Contains("FROM authorized a CROSS JOIN UNNEST(a.channels)", sql);
            Assert.DoesNotContain("JOIN selected_laps", sql);
            Assert.Contains("ORDER BY offset_ms, native_ord", sql);
            Assert.Contains("c.canonical IN UNNEST(JSON_VALUE_ARRAY(@channels))", sql);
            Assert.DoesNotContain("speed_ms", sql);
            var parameters = body["queryParameters"]!.AsArray().ToDictionary(
                p => (string)p!["name"]!, p => (string)p!["parameterValue"]!["value"]!);
            Assert.Equal([window], JsonSerializer.Deserialize<TelemetryWindow[]>(parameters["windows"])!);
            Assert.Equal("""["speed_ms"]""", parameters["channels"]);
            return new(HttpStatusCode.OK) { Content = new StringContent("""
                {"jobComplete":true,"totalBytesProcessed":"100","schema":{"fields":[{"name":"session_id"},{"name":"channel"},{"name":"t_session_ms"},{"name":"readings"}]},
                 "rows":[{"f":[{"v":"active"},{"v":"speed_ms"},{"v":"[15,15,100]"},{"v":"[11.5,null,0]"}]}]}
                """) };
        }
    }

    private sealed class TwoPages(Guid team) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (request.Method == HttpMethod.Post)
            {
                var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancel))!;
                var sql = (string)body["query"]!;
                Assert.Contains($"`team_{team:N}.structure`", sql);
                Assert.Contains("WHERE l.start_ms >= low AND l.end_ms <= high", sql);
                Assert.Contains("WHERE lap_type = 'full' ORDER BY start_ms LIMIT 2001", sql);
                Assert.Equal("1073741824", (string?)body["maximumBytesBilled"]);
                return new(HttpStatusCode.OK) { Content = new StringContent("""
                    {"jobComplete":true,"jobReference":{"jobId":"read"},"totalBytesProcessed":"100","schema":{"fields":[{"name":"session_id","type":"STRING"},{"name":"lap_num","type":"INTEGER"}]},
                     "rows":[{"f":[{"v":"permitted"},{"v":"0"}]}],"pageToken":"next"}
                    """) };
            }
            Assert.EndsWith("/queries/read?location=asia-northeast1&pageToken=next", request.RequestUri!.AbsoluteUri);
            return new(HttpStatusCode.OK) { Content = new StringContent("""
                {"jobComplete":true,"rows":[{"f":[{"v":"revoked"},{"v":"1"}]}]}
                """) };
        }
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
