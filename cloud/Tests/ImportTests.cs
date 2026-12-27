using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.Worker;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class ImportTests(TestCluster cluster)
{
    private const string ParserAddress = "https://parser.example";
    private static readonly byte[] Samples = "PAR1 made up PAR1"u8.ToArray();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static byte[] Reply(Action<JsonNode>? change = null)
    {
        var document = JsonNode.Parse($$"""
            {"status":"parsed","format":"aim","decoder":"libxrk 1","recordings":[{"ord":0,"fingerprint":"{{new string('f', 64)}}","device_serial":"77",
             "clock":{"source":"gps","t0_utc_ms":1777600984123},"duration_ms":1000,"count":5,
             "declared":{"driver":"A. Driver","vehicle":" 86 ","venue":"","series":"","session":"","comment":""}
             }]}
            """)!;
        document["recordings"]![0]!["declared"]!["comment"] = "wet\0";
        change?.Invoke(document);
        return Encoding.UTF8.GetBytes(document.ToJsonString());
    }

    /// <summary>Google and the parser, as far as an import asks them.</summary>
    private sealed class Outside : HttpMessageHandler, IGoogleIdentity
    {
        public Queue<(HttpStatusCode Status, byte[] Body)> Parser { get; } = [];
        public int TableFailures { get; set; }
        public bool HasDataset { get; set; } = true;
        public string? StructureVersion { get; set; }
        public string? Published { get; set; }
        public JsonArray Grants { get; set; } = [JsonNode.Parse("""{"role":"READER","groupByEmail":"group.example","condition":{"expression":"true"}}""")];
        public int Patches { get; private set; }
        public bool FailPublication { get; set; }
        public string? Link { get; private set; }
        public string? Queued { get; private set; }
        public bool QueueFails { get; set; }
        public string? Put { get; private set; }
        public string? Laps { get; private set; }
        public bool SkipSamples { get; set; }
        public byte[]? Index { get; set; }
        public List<string> Signed { get; } = [];
        public Dictionary<string, byte[]> Stored { get; } = [];
        public List<string> Removed { get; } = [];
        public bool RemovalFails { get; set; }
        public Func<Task>? WhileStoring { get; set; }
        public List<string> Tables { get; } = [];

        public Task<string> AccessTokenAsync(CancellationToken cancel) => Task.FromResult("access");

        public Task<string> IdentityTokenAsync(string audience, CancellationToken cancel) => Task.FromResult("identity for " + audience);

        public Task<string> EmailAsync(CancellationToken cancel) => Task.FromResult("worker@example.iam.gserviceaccount.com");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var address = request.RequestUri!.AbsoluteUri;
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancel);
            JsonNode Json() => JsonNode.Parse(body)!;
            static HttpResponseMessage Answer(string json, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(json) };
            Assert.Equal(address.StartsWith(ParserAddress, StringComparison.Ordinal) ? "Bearer identity for " + ParserAddress : "Bearer access", request.Headers.Authorization?.ToString());
            if (address.StartsWith(ParserAddress, StringComparison.Ordinal))
            {
                Link = (string?)Json()["url"];
                Put = (string?)Json()["put"];
                Laps = (string?)Json()["laps"];
                var (status, reply) = Parser.Dequeue();
                if (status == HttpStatusCode.OK && (string?)JsonNode.Parse(reply)!["status"] == "parsed")
                {
                    static string Target(string url) => Uri.UnescapeDataString(new Uri(url).AbsolutePath["/example-samples/".Length..]);
                    string fingerprint = (string)JsonNode.Parse(reply)!["recordings"]![0]!["fingerprint"]!;
                    Assert.True(Stored.TryAdd(Target(Laps!), Index ?? await LogLaps.FileAsync(fingerprint)));
                    if (!SkipSamples) Assert.True(Stored.TryAdd(Target(Put!), Samples));
                    if (WhileStoring is { } meanwhile)
                    {
                        await meanwhile();
                    }
                }

                return new HttpResponseMessage(status) { Content = new ByteArrayContent(reply) };
            }

            if (address == "https://cloudtasks.googleapis.com/v2/projects/example/locations/asia-northeast1/queues/imports/tasks")
            {
                Queued = Encoding.UTF8.GetString(Convert.FromBase64String((string)Json()["task"]!["httpRequest"]!["body"]!));
                return QueueFails ? Answer("{}", HttpStatusCode.TooManyRequests) : Answer("{}");
            }

            if (address.EndsWith(":signBlob", StringComparison.Ordinal))
            {
                Signed.Add(Encoding.UTF8.GetString(Convert.FromBase64String((string)Json()["payload"]!)));
                return Answer("""{"signedBlob":"q80="}""");
            }

            if (address.StartsWith("https://storage.googleapis.com/upload/storage/v1/b/example-samples/o?uploadType=media&ifGenerationMatch=0&name=", StringComparison.Ordinal))
            {
                var name = Uri.UnescapeDataString(address.Split("&name=")[1]);
                Assert.EndsWith("/recording_id=none/none.parquet", name, StringComparison.Ordinal);
                return Answer("{}", Stored.TryAdd(name, body) ? HttpStatusCode.OK : HttpStatusCode.PreconditionFailed);
            }

            const string objects = "https://storage.googleapis.com/storage/v1/b/example-samples/o";
            if (address.StartsWith(objects + "/", StringComparison.Ordinal) && request.Method == HttpMethod.Get)
            {
                var name = Uri.UnescapeDataString(address.Split('?')[0][(objects.Length + 1)..]);
                if (!Stored.TryGetValue(name, out var bytes)) return Answer("{}", HttpStatusCode.NotFound);
                if (address.EndsWith("?alt=media", StringComparison.Ordinal))
                {
                    Assert.EndsWith("/laps.parquet", name, StringComparison.Ordinal);
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                }
                return Answer($$"""{"size":"{{bytes.Length}}"}""");
            }

            if (address.StartsWith(objects + "/", StringComparison.Ordinal) && request.Method == HttpMethod.Post)
            {
                var parts = address[(objects.Length + 1)..].Split("/copyTo/b/example-samples/o/");
                var source = Uri.UnescapeDataString(parts[0]);
                Assert.EndsWith("?ifGenerationMatch=0", parts[1], StringComparison.Ordinal);
                var target = Uri.UnescapeDataString(parts[1].Split('?')[0]);
                if (FailPublication)
                {
                    return Answer("{}", HttpStatusCode.ServiceUnavailable);
                }

                return Answer("{}", Stored.TryAdd(target, Stored[source]) ? HttpStatusCode.OK : HttpStatusCode.PreconditionFailed);
            }

            if (request.Method == HttpMethod.Delete && address.StartsWith(objects + "/", StringComparison.Ordinal))
            {
                var name = Uri.UnescapeDataString(address[(objects.Length + 1)..]);
                Removed.Add(name);
                return RemovalFails ? Answer("{}", HttpStatusCode.ServiceUnavailable) : new HttpResponseMessage(Stored.Remove(name) ? HttpStatusCode.NoContent : HttpStatusCode.NotFound);
            }

            if (address.StartsWith(objects + "?prefix=", StringComparison.Ordinal))
            {
                // One name a page.
                var prefix = Uri.UnescapeDataString(address.Split("?prefix=")[1].Split('&')[0]);
                var names = Stored.Keys.Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
                var at = int.TryParse(address.Split("&pageToken=")[1], out var page) ? page : 0;
                var list = new JsonObject();
                if (at < names.Length)
                {
                    list["items"] = new JsonArray(new JsonObject { ["name"] = names[at] });
                    if (at + 1 < names.Length)
                    {
                        list["nextPageToken"] = $"{at + 1}";
                    }
                }

                return Answer(list.ToJsonString());
            }

            if (address.EndsWith("/tables/structure", StringComparison.Ordinal))
            {
                return HasDataset ? Answer(new JsonObject { ["description"] = StructureVersion }.ToJsonString()) : Answer("{}", HttpStatusCode.NotFound);
            }

            if (address.EndsWith("/tables/laps", StringComparison.Ordinal))
            {
                return Published is null ? Answer("{}", HttpStatusCode.NotFound)
                    : Answer(new JsonObject { ["description"] = Published }.ToJsonString());
            }

            if (address.EndsWith("?accessPolicyVersion=3", StringComparison.Ordinal))
            {
                if (request.Method == HttpMethod.Get)
                {
                    return Answer(new JsonObject { ["access"] = Grants.DeepClone(), ["etag"] = $"etag{Patches}" }.ToJsonString());
                }

                Assert.Equal(HttpMethod.Patch, request.Method);
                Assert.Equal($"etag{Patches}", request.Headers.GetValues("If-Match").Single());
                if (++Patches == 1)
                {
                    Grants.Add(new JsonObject { ["specialGroup"] = "projectOwners", ["role"] = "OWNER" });
                    return Answer("{}", HttpStatusCode.PreconditionFailed);
                }

                Grants = Json()["access"]!.AsArray();
                return Answer("{}");
            }

            if (address.EndsWith("/datasets", StringComparison.Ordinal))
            {
                return Answer("{}", HttpStatusCode.Conflict); // another load made it first
            }

            if (address.EndsWith("/jobs", StringComparison.Ordinal))
            {
                var query = Json()["configuration"]!["query"]!;
                if (((string)query["query"]!).Contains("CREATE OR REPLACE EXTERNAL TABLE", StringComparison.Ordinal))
                {
                    // BigQuery makes no table over a place with no file.
                    Assert.All(Regex.Matches((string)query["query"]!, "uris = \\['gs://example-samples/([^*]+)"), of => Assert.Contains(Stored.Keys, name => name.StartsWith(of.Groups[1].Value, StringComparison.Ordinal)));
                    if (TableFailures-- > 0)
                    {
                        return Answer("""{"status":{"state":"DONE","errorResult":{"reason":"rateLimitExceeded"}}}""");
                    }

                    var ddl = (string)query["query"]!;
                    StructureVersion = ddl.Split("description='")[1].Split('\'')[0];

                    HasDataset = true;
                    Tables.Add(ddl);
                }
                else
                {
                    Assert.Contains("ALTER VIEW", (string?)query["query"], StringComparison.Ordinal);
                    Published = ((string)query["query"]!).Split("description='")[1].Split('\'')[0];
                    Tables.Add((string)query["query"]!);
                }

                return Answer("""{"status":{"state":"DONE"}}""");
            }

            return Answer("{}");
        }
    }

    private static Import Of(MainDatabase main, Outside outside, string? connection = null)
    {
        var http = new HttpClient(outside);
        var api = new GoogleApi(http, outside);
        return new Import(new WorkerDatabase(main), new RawLinks(api, outside, "example-raw", "example-samples", new ManualClock(new DateTimeOffset(2026, 5, 1, 2, 3, 4, TimeSpan.Zero))),
            new InfernoCloud.Worker.Parser(http, outside, ParserAddress), new Warehouse(api, "example", "asia-northeast1", "example-samples", connection) { Pause = TimeSpan.FromMilliseconds(1) });
    }

    private async Task<(Guid Team, Guid File)> StoreAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        return (team.Team, await StoreAsync(team.Team, team.Person, 'a'));
    }

    private async Task<Guid> StoreAsync(Guid team, Guid person, char digest)
    {
        var file = Guid.CreateVersion7();
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            """
            insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, stored_at)
            values (@team, @id, repeat(@digest, 64), 10, 'a.xrk', @person, now(), now() + interval '24 hours', 'stored', now())
            """, Cancel, ("team", team), ("id", file), ("digest", digest.ToString()), ("person", person));
        return file;
    }

    private async Task<string> StateAsync(Guid file)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>("select coalesce(import_state, 'waiting') || coalesce(':' || import_reason, '') from team.raw_file where id = @id", Cancel, ("id", file));
    }

    [Fact]
    public async Task OnlyAConfiguredConnectionPublishesScopedViewsAndRepairsThem()
    {
        var (team, file) = await StoreAsync();
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        using var outside = new Outside { HasDataset = false };
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        var import = Of(main, outside, "example.asia-northeast1.telemetry");
        Assert.Equal("loaded", await import.RunAsync(team, file, Cancel));

        var sql = outside.Tables[^1];
        var source = Warehouse.DatasetOf(team);
        var dataset = TelemetryQuery.Dataset(team);
        Assert.Equal(2, Regex.Matches(outside.Tables[0], "WITH CONNECTION `example.asia-northeast1.telemetry` WITH PARTITION COLUMNS").Count);
        Assert.Contains($"{source}.structure", outside.Tables[0], StringComparison.Ordinal);
        Assert.Contains(TelemetryQuery.Views(team), sql, StringComparison.Ordinal);
        Assert.DoesNotContain($"TABLE IF NOT EXISTS {dataset}.", sql, StringComparison.Ordinal);
        Assert.Equal(2, outside.Patches);
        Assert.Equal("true", (string?)outside.Grants[0]!["condition"]!["expression"]);
        Assert.Equal("projectOwners", (string?)outside.Grants[1]!["specialGroup"]);
        var grant = outside.Grants[2]!["dataset"]!;
        Assert.Equal(dataset, (string?)grant["dataset"]!["datasetId"]);
        Assert.Equal("VIEWS", (string?)grant["targetTypes"]!.AsArray().Single());

        var count = outside.Tables.Count;
        await import.CheckAsync(team, Cancel);
        Assert.Equal(count, outside.Tables.Count);
        outside.Published = "older";
        await import.CheckAsync(team, Cancel);
        Assert.Equal(count + 1, outside.Tables.Count);
        Assert.Equal(2, outside.Patches);
    }

    [Fact]
    public async Task AFileIsParsedRecordedAndLoadedOnce()
    {
        var (team, file) = await StoreAsync();
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        using var outside = new Outside { HasDataset = false, TableFailures = 2 }; // others are making them too
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        var import = Of(main, outside);

        Assert.Equal("loaded", await import.RunAsync(team, file, Cancel));

        Assert.Equal("loaded", await StateAsync(file));
        var ddl = Assert.Single(outside.Tables);
        Assert.Equal(2, Regex.Matches(ddl, "CREATE OR REPLACE EXTERNAL TABLE").Count);
        Assert.Contains("/parsed/laps/*", ddl, StringComparison.Ordinal);
        Assert.DoesNotContain("r.laps", ddl, StringComparison.Ordinal);
        Assert.Contains("PARSE_JSON(facts", ddl, StringComparison.Ordinal);
        Assert.Contains(".structure AS", ddl, StringComparison.Ordinal);
        Assert.DoesNotContain("{", ddl, StringComparison.Ordinal);
        Assert.StartsWith(
            $"https://storage.googleapis.com/example-raw/t/{team:D}/raw/{new string('a', 64)}?X-Goog-Algorithm=GOOG4-RSA-SHA256"
                + "&X-Goog-Credential=worker%40example.iam.gserviceaccount.com%2F20260501%2Fauto%2Fstorage%2Fgoog4_request"
                + "&X-Goog-Date=20260501T020304Z&X-Goog-Expires=600&X-Goog-SignedHeaders=host&X-Goog-Signature=abcd", outside.Link);
        // The form of Google's own conformance tests (storage/v1/v4_signatures.json, "Simple GET").
        var link = new Uri(outside.Link!);
        var canonical = $"GET\n{link.AbsolutePath}\n{link.Query[1..link.Query.IndexOf("&X-Goog-Signature", StringComparison.Ordinal)]}\nhost:storage.googleapis.com\n\nhost\nUNSIGNED-PAYLOAD";
        Assert.Equal($"GOOG4-RSA-SHA256\n20260501T020304Z\n20260501/auto/storage/goog4_request\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}", outside.Signed[0]);
        var put = new Uri(outside.Put!);
        Assert.Contains("X-Goog-SignedHeaders=host%3Bx-goog-if-generation-match", put.Query, StringComparison.Ordinal);
        canonical = $"PUT\n{put.AbsolutePath}\n{put.Query[1..put.Query.IndexOf("&X-Goog-Signature", StringComparison.Ordinal)]}\nhost:storage.googleapis.com\nx-goog-if-generation-match:0\n\nhost;x-goog-if-generation-match\nUNSIGNED-PAYLOAD";
        Assert.Equal($"GOOG4-RSA-SHA256\n20260501T020304Z\n20260501/auto/storage/goog4_request\n{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}", outside.Signed[1]);
        await using var look = cluster.AsSuperuser();
        Assert.Equal("A. Driver|86|-|wet", await look.ScalarAsync<string>(
            """
            select concat_ws('|', s.driver, s.vehicle, coalesce(s.venue, '-'), s.comment)
            from team.recording_source s where s.raw_file_id = @id
            """, Cancel, ("id", file)));
        var recording = await look.ScalarAsync<Guid>("select recording_id from team.recording_source where raw_file_id = @id", Cancel, ("id", file));
        var final = $"t/{team:D}/parsed/logger/recording_id={recording:D}/samples.parquet";
        Assert.Equal($"/example-samples/{final}", Uri.UnescapeDataString(put.AbsolutePath));
        var laps = $"t/{team:D}/parsed/laps/recording_id={recording:D}/laps.parquet";
        Assert.Equal($"/example-samples/{laps}", Uri.UnescapeDataString(new Uri(outside.Laps!).AbsolutePath));
        Assert.Equal([laps, final], outside.Stored.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(3, outside.Signed.Count);
        Assert.Contains("X-Goog-SignedHeaders=host%3Bx-goog-if-generation-match", outside.Laps, StringComparison.Ordinal);
        Assert.Empty(outside.Removed);
        Assert.Equal("already loaded", await import.RunAsync(team, file, Cancel));
        Assert.Equal("gone", await import.RunAsync(Guid.NewGuid(), file, Cancel));
    }

    [Fact]
    public async Task NativeLoggerSessionsCanSuggestAPeriodButDoNotProveACrossing()
    {
        var (team, file) = await StoreAsync();
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        using var outside = new Outside
        {
            Index = await LogLaps.FileAsync(new string('f', 64),
                new LoggerLap(0, 0, 0, "out", 0, 200), new LoggerLap(1, 0, 1, "full", 200, 400),
                new LoggerLap(2, 1, 0, "full", 400, 800), new LoggerLap(3, 1, 1, "in", 800, 1000)),
        };
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply(doc => doc["recordings"]![0]!["periods"] =
            JsonNode.Parse("""[{"start_ms":0,"limit_ms":1000,"proof":15}]"""))));
        Assert.Equal("loaded", await Of(main, outside).RunAsync(team, file, Cancel));
        await using var look = cluster.AsSuperuser();
        Assert.True(await look.ScalarAsync<bool>(
            """
            select pit_starts=array[0,400]::bigint[] and pit_limits=array[400,1000]::bigint[] and pit_proof=array[0,0]
            from team.recording_source where raw_file_id=@id
            """, Cancel, ("id", file)));
    }

    [Fact]
    public async Task AnIncompleteUploadOrAnUnrelatedLapIndexCannotLoad()
    {
        var (team, file) = await StoreAsync();
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        using var outside = new Outside { SkipSamples = true };
        var import = Of(main, outside);
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        await Assert.ThrowsAsync<AttemptFailed>(() => import.RunAsync(team, file, Cancel));
        Assert.EndsWith("/laps.parquet", Assert.Single(Shown(outside)), StringComparison.Ordinal);
        Assert.Equal("parsing", await StateAsync(file));
        Assert.Equal((0, 0), await import.CheckAsync(team, Cancel)); // the current ticket is protected

        outside.SkipSamples = false;
        outside.Index = await LogLaps.FileAsync(new string('a', 64));
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        await Assert.ThrowsAsync<AttemptFailed>(() => import.RunAsync(team, file, Cancel));
        Assert.Equal("none", await RecordingsAsync());
        Assert.Equal((1, 0), await import.CheckAsync(team, Cancel));

        outside.Index = null;
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        Assert.Equal("loaded", await import.RunAsync(team, file, Cancel));
        Assert.Equal((1, 0), await import.CheckAsync(team, Cancel));
        Assert.Equal(2, Shown(outside).Length);
    }

    [Fact]
    public async Task AFailedAttemptIsLeftForAnotherAndARejectedFileIsNot()
    {
        var (team, file) = await StoreAsync();
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        using var outside = new Outside();
        var import = Of(main, outside);

        outside.Parser.Enqueue((HttpStatusCode.InternalServerError, []));
        await Assert.ThrowsAsync<AttemptFailed>(() => import.RunAsync(team, file, Cancel));
        Assert.Equal("parsing", await StateAsync(file));

        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        Assert.Equal("loaded", await import.RunAsync(team, file, Cancel));

        await using var look = cluster.AsSuperuser();
        var person = await look.ScalarAsync<Guid>("select person_id from team.raw_file where id = @id", Cancel, ("id", file));
        var bad = await StoreAsync(team, person, 'b');
        outside.Parser.Enqueue((HttpStatusCode.OK, Encoding.UTF8.GetBytes("""{"status":"rejected","reason":"unreadable","recordings":[]}""" + "\n")));
        Assert.Equal("rejected", await import.RunAsync(team, bad, Cancel));
        Assert.Equal("rejected:unreadable", await StateAsync(bad));
    }

    private async Task HandAsync(string text, Guid file)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(text, Cancel, ("id", file));
    }

    private Task DeleteAsync(Guid file) => HandAsync("update team.raw_file set deleted_at = now() where id = @id", file);

    private Task RestoreAsync(Guid file) => HandAsync("update team.raw_file set deleted_at = null where id = @id", file);

    private Task PurgeAsync(Guid file) => HandAsync("delete from team.raw_file where id = @id", file);

    private async Task<string> RecordingsAsync()
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>("select coalesce(string_agg(case when removed_at is null then 'stored' else 'removed' end, ','), 'none') from team.recording", Cancel);
    }

    private static string[] Shown(Outside outside) => [.. outside.Stored.Keys.Where(name => name.Contains("/parsed/", StringComparison.Ordinal) && !name.EndsWith("/recording_id=none/none.parquet", StringComparison.Ordinal))];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARecordingGoesWithItsLastFileAndComesBackWithTheFirst(bool xrkFirst)
    {
        var (team, xrk) = await StoreAsync();
        await using var look = cluster.AsSuperuser();
        var xrz = await StoreAsync(team, await look.ScalarAsync<Guid>("select person_id from team.raw_file where id = @id", Cancel, ("id", xrk)), 'b');
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        using var outside = new Outside();
        var import = Of(main, outside);
        var (first, last) = xrkFirst ? (xrk, xrz) : (xrz, xrk);
        foreach (var file in (Guid[])[xrk, xrz])
        {
            outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
            Assert.Equal("loaded", await import.RunAsync(team, file, Cancel));
        }

        await DeleteAsync(first);
        Assert.Equal("gone", await import.RunAsync(team, first, Cancel));
        Assert.Equal((2, "stored"), (Shown(outside).Length, await RecordingsAsync()));

        // A removal that stopped is done again.
        await DeleteAsync(last);
        outside.RemovalFails = true;
        await Assert.ThrowsAsync<AttemptFailed>(() => import.RunAsync(team, last, Cancel));
        Assert.EndsWith("/laps.parquet", outside.Removed.Last(), StringComparison.Ordinal);
        Assert.Equal("stored", await RecordingsAsync());
        outside.RemovalFails = false;
        Assert.Equal("gone", await import.RunAsync(team, last, Cancel));
        Assert.Empty(Shown(outside));
        Assert.Equal("removed", await RecordingsAsync());

        // Restored, it is made again from the original, once.
        var recording = await look.ScalarAsync<Guid>("select id from team.recording", Cancel);
        await RestoreAsync(first);
        await RestoreAsync(last);
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        Assert.Equal(2, (await new SystemDatabase(jobs).OverdueImportsAsync(100, Cancel)).Count);
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        Assert.Equal("loaded", await import.RunAsync(team, first, Cancel));
        Assert.Equal("already loaded", await import.RunAsync(team, last, Cancel));
        Assert.Equal((2, "stored"), (Shown(outside).Length, await RecordingsAsync()));
        Assert.Equal(recording, await look.ScalarAsync<Guid>("select id from team.recording", Cancel));

        await PurgeAsync(first);
        Assert.Equal("gone", await import.RunAsync(team, first, Cancel));
        Assert.Equal((2, "stored"), (Shown(outside).Length, await RecordingsAsync()));
        await DeleteAsync(last);
        Assert.Equal("gone", await import.RunAsync(team, last, Cancel));
        Assert.Equal("removed", await RecordingsAsync());
        await PurgeAsync(last);
        Assert.Equal([team], await new SystemDatabase(jobs).TeamsToCheckAsync(-1, Cancel));
        Assert.Equal("gone", await import.RunAsync(team, last, Cancel));
        Assert.Empty(Shown(outside));
        Assert.Equal("none", await RecordingsAsync());
        Assert.Empty(await new SystemDatabase(jobs).TeamsToCheckAsync(-1, Cancel));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFileDeletedWhileItIsStoredLeavesNothing(bool purged)
    {
        var (team, file) = await StoreAsync();
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        using var outside = new Outside { WhileStoring = () => purged ? PurgeAsync(file) : DeleteAsync(file) };
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        Assert.Equal("gone", await Of(main, outside).RunAsync(team, file, Cancel));
        Assert.Empty(Shown(outside));
        Assert.Equal("none", await RecordingsAsync());
    }

    [Fact]
    public async Task CleanupKeepsAnUploadInFlightAndReapsItAfterASupersedingAttempt()
    {
        var (team, file) = await StoreAsync();
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        using var outside = new Outside();
        var import = Of(main, outside);
        outside.WhileStoring = async () =>
        {
            Assert.Equal((0, 0), await import.CheckAsync(team, Cancel));
            Assert.Equal(2, Shown(outside).Length);
            throw new AttemptFailed("lost parser reply");
        };
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        await Assert.ThrowsAsync<AttemptFailed>(() => import.RunAsync(team, file, Cancel));
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        Assert.Contains(team, await new SystemDatabase(jobs).TeamsToCheckAsync(team.ToByteArray()[15] % 24, Cancel));

        outside.WhileStoring = null;
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        Assert.Equal("loaded", await import.RunAsync(team, file, Cancel));
        Assert.Equal((1, 0), await import.CheckAsync(team, Cancel));
        Assert.Equal(2, Shown(outside).Length);
    }

    [Theory]
    [InlineData("logger")]
    [InlineData("laps")]
    public async Task TheCheckRemovesWhatIsLeftOverAndHasWhatIsMissingImportedAgain(string folder)
    {
        var (team, file) = await StoreAsync();
        var other = await World.MakeTeamAsync(cluster, "beta", Cancel);
        var theirs = await StoreAsync(other.Team, other.Person, 'a');
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        using var outside = new Outside();
        var import = Of(main, outside);
        foreach (var (of, stored) in new[] { (team, file), (other.Team, theirs) })
        {
            outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
            Assert.Equal("loaded", await import.RunAsync(of, stored, Cancel));
        }

        Assert.Equal((0, 0), await import.CheckAsync(team, Cancel));

        var (whole, stray) = (Shown(outside).Length, Guid.NewGuid());
        outside.Stored[$"t/{team:D}/parsed/logger/recording_id={stray:D}/samples.parquet"] = [];
        outside.Stored[$"t/{other.Team:D}/parsed/logger/recording_id={stray:D}/samples.parquet"] = [];
        Assert.Equal((1, 0), await import.CheckAsync(team, Cancel));
        Assert.Equal(whole + 1, Shown(outside).Length); // the other team's is not this check's

        var present = Assert.Single(Shown(outside), name => name.StartsWith($"t/{team:D}/parsed/{folder}/", StringComparison.Ordinal));
        outside.Stored.Remove(present);
        Assert.Equal((0, 1), await import.CheckAsync(team, Cancel));
        Assert.Equal((0, 0), await import.CheckAsync(team, Cancel));
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        Assert.Equal([(team, file)], await new SystemDatabase(jobs).OverdueImportsAsync(100, Cancel));
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        Assert.Equal("loaded", await import.RunAsync(team, file, Cancel));
        Assert.Equal(2, Shown(outside).Count(name => name.StartsWith($"t/{team:D}/", StringComparison.Ordinal)));
        Assert.Contains(present, outside.Stored.Keys);

        // Each team is compared in one hour of the day.
        var checks = new List<Guid>();
        for (var hour = 0; hour < 24; hour++)
        {
            checks.AddRange(await new SystemDatabase(jobs).TeamsToCheckAsync(hour, Cancel));
        }

        Assert.Equal(new[] { team, other.Team }.Order(), checks.Order());
    }

    [Fact]
    public async Task AMissingRecordingIsRestoredByItsFingerprintAfterAnInterruptedUpload()
    {
        var (team, file) = await StoreAsync();
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        await using var jobs = cluster.Service(TestCluster.Logins.Jobs, pool: ConnectionBudget.Job);
        using var outside = new Outside();
        var import = Of(main, outside);
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        Assert.Equal("loaded", await import.RunAsync(team, file, Cancel));

        var recording = Assert.Single(Shown(outside), name => name.EndsWith("/samples.parquet", StringComparison.Ordinal));
        var existing = Assert.Single(Shown(outside), name => name.EndsWith("/laps.parquet", StringComparison.Ordinal));
        outside.Stored.Remove(recording);
        Assert.Equal((0, 1), await import.CheckAsync(team, Cancel));
        Assert.Equal([(team, file)], await new SystemDatabase(jobs).OverdueImportsAsync(200, Cancel));

        outside.Parser.Enqueue((HttpStatusCode.OK, Encoding.UTF8.GetBytes("""{"status":"rejected","reason":"unreadable","recordings":[]}""" + "\n")));
        await Assert.ThrowsAsync<DatabaseException>(() => import.RunAsync(team, file, Cancel));
        Assert.Equal("parsing", await StateAsync(file));
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply(d => d["recordings"]![0]!["fingerprint"] = new string('a', 64))));
        await Assert.ThrowsAsync<DatabaseException>(() => import.RunAsync(team, file, Cancel));
        Assert.Equal("parsing", await StateAsync(file));
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        outside.FailPublication = true;
        await Assert.ThrowsAsync<AttemptFailed>(() => import.RunAsync(team, file, Cancel));
        Assert.Equal("parsed", await StateAsync(file));
        Assert.DoesNotContain(recording, outside.Stored.Keys);
        Assert.Contains(existing, outside.Stored.Keys);

        outside.FailPublication = false;
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        Assert.Equal("loaded", await import.RunAsync(team, file, Cancel));
        Assert.Equal("already loaded", await import.RunAsync(team, file, Cancel));
        Assert.Equal(Samples, outside.Stored[recording]);
        await import.CheckAsync(team, Cancel);
        Assert.Contains(recording, Shown(outside));
        Assert.Equal(2, Shown(outside).Length);
        Assert.Empty(await new SystemDatabase(jobs).OverdueImportsAsync(200, Cancel));
    }

    [Fact]
    public async Task TheQueueIsAnsweredWithWhetherToTryAgain()
    {
        var (team, file) = await StoreAsync();
        await using var main = cluster.Service(TestCluster.Logins.Worker, pool: ConnectionBudget.WorkerPool);
        using var outside = new Outside();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        WorkerService.Map(app, Of(main, outside));
        await app.StartAsync(Cancel);
        using var queue = app.GetTestClient();
        async Task<HttpStatusCode> Deliver(string body)
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var answer = await queue.PostAsync("/import", content, Cancel);
            return answer.StatusCode;
        }

        using var http = new HttpClient(outside);
        var imports = new ImportQueue(new GoogleApi(http, outside), "projects/example/locations/asia-northeast1/queues/imports");
        await imports.AddAsync(team, file, Cancel);
        var task = outside.Queued!;
        outside.QueueFails = true;
        await Assert.ThrowsAsync<AttemptFailed>(() => imports.AddAsync(team, file, Cancel));
        outside.Parser.Enqueue((HttpStatusCode.InternalServerError, []));
        outside.Parser.Enqueue((HttpStatusCode.OK, Reply()));
        Assert.Equal(HttpStatusCode.BadRequest, await Deliver("{}"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await Deliver(task));
        Assert.Equal(HttpStatusCode.NoContent, await Deliver(task));
        Assert.Equal(HttpStatusCode.NoContent, await Deliver(task));
        Assert.Equal("loaded", await StateAsync(file));
    }

    [Fact]
    public async Task WithNothingConfiguredTheServiceAnswersOnlyThePipeline()
    {
        await using var factory = new WebApplicationFactory<WorkerService>();
        using var client = factory.CreateClient();
        Assert.Equal("""{"status":"ok","service":"worker"}""", await client.GetStringAsync("/health", Cancel));
        using var refused = await client.PostAsync("/import", null, Cancel);
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    [Fact]
    public void AReplyNotOfItsFormIsAFailedAttempt()
    {
        Assert.IsType<ParserReply.Parsed>(InfernoCloud.Worker.Parser.Read(Reply()));
        var listed = Assert.IsType<ParserReply.Parsed>(InfernoCloud.Worker.Parser.Read(Reply(doc =>
            doc["recordings"]![0]!["channel_catalogue"] = new JsonArray(new JsonObject { ["name"] = "LF", ["units"] = "bar" }))));
        Assert.Equal("LF", Assert.Single(listed.Row.ChannelNames!));
        Assert.Equal("bar", Assert.Single(listed.Row.ChannelUnits!));
        Assert.Null(Assert.IsType<ParserReply.Parsed>(InfernoCloud.Worker.Parser.Read(Reply(of => of["recordings"]![0]!["clock"] = new JsonObject { ["source"] = "logger_local", ["t0_utc_ms"] = null }))).Row.T0UtcMs);
        byte[][] wrong =
        [
            [],
            "no document"u8.ToArray(),
            "{}\n"u8.ToArray(),
            "[]\n"u8.ToArray(),
            Reply(of => of["status"] = "odd"),
            Reply(of => of["recordings"] = new JsonArray()),
            Reply(of => of["recordings"]![0]!["fingerprint"] = "F"),
            Reply(of => of["recordings"]![0]!["count"] = 0),
            Reply(of => of["recordings"]![0]!["count"] = "5"),
            Reply(of => of["recordings"]![0]!["clock"]!["t0_utc_ms"] = 1),
            Reply(of => of["recordings"]![0]!["clock"]!["source"] = "guess"),
            [.. Reply(), 0],
            Reply(of => of["recordings"]![0]!.AsObject().Remove("declared")),
            Reply(of => (of["status"], of["reason"]) = ("rejected", "<b>")),
        ];
        Assert.All(wrong, reply => Assert.Throws<AttemptFailed>(() => InfernoCloud.Worker.Parser.Read(reply)));
    }
}
