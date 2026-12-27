using System.Net;
using System.Text;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Tests;

public sealed class LapScheduleTests
{
    private static readonly string Fingerprint = new('a', 64);
    private static readonly Guid Team = Guid.NewGuid();
    private static readonly Guid Stint = Guid.NewGuid();
    private static readonly Guid File = Guid.NewGuid();
    private static readonly Guid Next = Guid.NewGuid();
    private static readonly TelemetryQuery Query = new("schedule", ["visible"]);
    private static TelemetryWindow Window(Guid recording, long first, long stop, long shift = 0) =>
        new("visible", recording, Stint, "car", "vehicle", shift, first, stop, null, null, null, 0, null,
            default, default, 0, 0, default)
        { RecordingFingerprint = Fingerprint };

    [Fact]
    public async Task OnlyApprovedFragmentsContributeToNumberingAcrossLoggerFiles()
    {
        var files = new Files();
        files.Laps[File] = await LogLaps.FileAsync(Fingerprint,
            new(0, 0, 0, "out", 0, 90),
            new(1, 0, 1, "full", 90, 190),
            new(2, 0, 2, "full", 190, 289), // crosses the hidden gap
            new(3, 0, 1, "full", 290, 391),
            new(4, 0, 2, "in", 391, 410)); // short first-file tail
        files.Laps[Next] = await LogLaps.FileAsync(Fingerprint,
            new(0, 0, 0, "out", 0, 15), // short second-file head
            new(1, 0, 1, "full", 15, 110),
            new(2, 1, 1, "full", 110, 209),
            new(3, 1, 2, "full", 209, 310));
        using var http = new HttpClient(files);
        var copy = new EnteredCopy(new GoogleApi(http, new Account()), "test", "samples");
        var selected = new[] {
            Window(File, 0, 190), Window(File, 290, 410), Window(Next, 0, 209, 510),
            Window(Guid.NewGuid(), 0, 90) with { session = "other" }
        };
        using var output = new MemoryStream();
        await copy.QueryTelemetryAsync(Team, selected, Query, "scope", () => Task.FromResult(true), output, TestContext.Current.CancellationToken);
        Assert.Equal(2, files.Reads);
        var lines = Encoding.UTF8.GetString(output.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        using var head = JsonDocument.Parse(lines[0]);
        Assert.Equal("scope", head.RootElement.GetProperty("revision").GetString());
        Assert.Equal(0, head.RootElement.GetProperty("bytesProcessed").GetInt32());
        Assert.Equal(
            [
                $"[\"{Stint}\",\"1\",\"90\",\"190\"]",
                $"[\"{Stint}\",\"2\",\"290\",\"391\"]",
                $"[\"{Stint}\",\"3\",\"525\",\"620\"]",
                $"[\"{Stint}\",\"4\",\"620\",\"719\"]",
                """{"complete":true}"""
            ], lines[1..]);
    }

    [Fact]
    public async Task MissingOrRevokedLapsCannotReleaseAnyRows()
    {
        var files = new Files();
        using var http = new HttpClient(files);
        var copy = new EnteredCopy(new GoogleApi(http, new Account()), "test", "samples");
        using var output = new MemoryStream();
        Task Read(TelemetryQuery request) => copy.QueryTelemetryAsync(Team, [Window(File, 0, 100)], request,
            "scope", () => Task.FromResult(false), output, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<RaceRefused>(() => Read(new("schedule", ["forbidden"])));
        Assert.Equal(0, files.Reads);
        await Assert.ThrowsAsync<AttemptFailed>(() => Read(Query));
        files.Laps[File] = await LogLaps.FileAsync(Fingerprint, new LoggerLap(0, 0, 0, "full", 10, 100));
        await Assert.ThrowsAsync<RaceRefused>(() => Read(Query));
        Assert.Equal(0, output.Length);
    }

    private sealed class Files : HttpMessageHandler
    {
        public readonly Dictionary<Guid, byte[]> Laps = [];
        public int Reads;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Interlocked.Increment(ref Reads);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("Bearer access", request.Headers.Authorization?.ToString());
            var name = Laps.Keys.SingleOrDefault(k => request.RequestUri!.AbsoluteUri ==
                $"https://storage.googleapis.com/storage/v1/b/samples/o/{Uri.EscapeDataString(RecordingFiles.Laps(Team, k))}?alt=media");
            return Task.FromResult(Laps.TryGetValue(name, out var data)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class Account : IGoogleIdentity
    {
        public Task<string> AccessTokenAsync(CancellationToken cancel) => Task.FromResult("access");
        public Task<string> IdentityTokenAsync(string audience, CancellationToken cancel) => throw new InvalidOperationException();
        public Task<string> EmailAsync(CancellationToken cancel) => throw new InvalidOperationException();
    }
}
