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
    public async Task RejectsForeignSqlAndChecksAuthorityAgainBeforeEachPage()
    {
        foreach (var sql in new[] { "SELECT * FROM laps; DROP TABLE laps", "EXPORT DATA", "SELECT * FROM other.laps",
            "SELECT * FROM samples", "SELECT session_id FROM laps WHERE car = 'X' OR true", "SELECT session_id FROM laps -- comment" })
            Assert.Null(new TelemetryQuery(sql, null, null).Plan());
        foreach (var table in new[] { "setups", "measurements", "conditions" })
        {
            var plan = new TelemetryQuery($"SELECT * FROM {table}", null, null).Plan();
            Assert.Contains("stint_id AS stint_uuid, context FROM visible", plan, StringComparison.Ordinal);
            Assert.EndsWith($"FROM {table}", plan, StringComparison.Ordinal);
        }
        Assert.Null(new TelemetryQuery("SELECT * FROM engineering_context", null, null).Plan());
        var query = new TelemetryQuery("SELECT session_id, lap_num FROM laps WHERE car = 'Car  A' AND layout_id = 'Road' ORDER BY session_id, lap_num", null, null);
        Assert.Equal(["Car  A", "Road"], query.Terms);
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
    public void ComputesOnlyFromAuthorizedTicksAndCompleteLaps()
    {
        var selected = new[] { "allowed" };
        var request = new TelemetryQuery("""
            SELECT session_id, lap_num, MAX(value) AS peak, COUNT(*) FROM samples
            JOIN laps USING (session_id, lap_num)
            WHERE channel='speed_ms' AND t_session_ms >= 13 GROUP BY session_id, lap_num ORDER BY peak DESC LIMIT 40
            """, selected, null);
        var plan = Assert.IsType<string>(request.Plan());
        Assert.Equal(["speed_ms", "13"], request.Terms);
        Assert.Contains("WHERE s.tick_ms >= low AND s.tick_ms < high", plan);
        Assert.Contains("JOIN laps USING (session_id,lap_num)", plan);
        Assert.Contains("GROUP BY session_id, lap_num ORDER BY peak DESC LIMIT 40", plan);
        Assert.Contains("CAST(JSON_VALUE(@terms, '$[1]') AS FLOAT64)", plan);
        Assert.Contains("ROW_NUMBER() OVER (PARTITION BY v.session_id, v.recording_id, s.channel ORDER BY s.ord)", plan);
        foreach (var rejected in new[] { "SELECT channel FROM samples_raw", "SELECT channel FROM samples_raw LIMIT 10001",
            "SELECT COUNT(*) FROM sample_file LIMIT 1", "SELECT * FROM samples JOIN laps USING (session_id) LIMIT 10",
            "SELECT session_id, AVG(value) FROM samples LIMIT 1", "SELECT fingerprint FROM samples_raw LIMIT 5",
            "SELECT session_id FROM laps JOIN stints USING (session_id,stint_uuid) JOIN laps USING (session_id,lap_num)",
            "SELECT * FROM samples_raw WHERE tick_ms >= 0 LIMIT 3; EXPORT DATA" })
            Assert.Null(new TelemetryQuery(rejected, selected, null).Plan());
        const string raw = "SELECT channel, ord, f, i, invalid FROM samples_raw ORDER BY ord LIMIT 10";
        Assert.Null(new TelemetryQuery(raw, null, null).Plan());
        Assert.Null(new TelemetryQuery(raw, new string[65], null).Plan());
        Assert.Contains("FROM samples_raw ORDER BY ord LIMIT 10", new TelemetryQuery(raw, selected, null).Plan());
        const string pressure = "SELECT corner, AVG(press_rise_bar_per_min) FROM corner_figures GROUP BY corner LIMIT 4";
        Assert.Null(new TelemetryQuery(pressure, null, null).Plan());
        Assert.Contains("FROM samples", new TelemetryQuery(pressure, selected, null).Plan());
        Assert.Contains("selected_motion", new TelemetryQuery("SELECT heat_proxy_fl FROM lap_figures LIMIT 5", selected, null).Plan());
        Assert.Contains("lap_ms", new TelemetryQuery("SELECT * FROM lap_figures LIMIT 50", selected, null).Plan());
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
                Assert.Contains("WHERE car = JSON_VALUE(@terms, '$[0]')", sql);
                Assert.DoesNotContain("Car  A", sql);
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
