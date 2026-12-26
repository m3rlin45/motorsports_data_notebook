using System.Text.Json;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Server;

public static partial class WebApi
{
    private static void MapTelemetry(RouteGroupBuilder api, TeamDatabase teams, ILogger logger, Deployment deployment)
    {
        api.MapPost("/telemetry", async (HttpContext http, CancellationToken cancel) =>
        {
            if (deployment != Deployment.Staging) return Error(404);
            var hold = Session.Read(http.Request);
            if (hold is Session.Held.None none) return HoldsNone(http, logger, "telemetry", none);
            var hash = SHA256.HashData(((Session.Held.Token)hold).Bytes);
            var query = await StrictJson.ReadAsync(http.Request, TelemetryJson.Strict.TelemetryQuery, cancel, 65536);
            if (query?.Valid() != true) return Refused;
            if (http.RequestServices.GetService<EnteredCopy>() is not { } copy) return Error(503);
            async Task<(Guid Team, TelemetryWindow[] Windows)?> Read(TeamRequest request) =>
                await new RaceStore(request).WindowsAsync() is { } list ? (request.Team, list) : null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(55));
            var token = timeout.Token;
            try
            {
                var entry = await teams.InRequestAsync(hash, Read, token);
                if (entry is not Entry<(Guid, TelemetryWindow[])?>.Admitted admitted)
                    return SignedOut(http, logger, "telemetry", "session ended", clear: true);
                if (admitted.Answer is not { } scope) return Error(403);
                var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { version = 3, scope.Item1, scope.Item2 })));
                async Task<bool> Current() =>
                    await teams.InRequestAsync(hash, Read, token) is Entry<(Guid, TelemetryWindow[])?>.Admitted { Answer: { } now }
                    && now.Item1 == scope.Item1 && now.Item2.SequenceEqual(scope.Item2);
                http.Response.ContentType = "application/x-ndjson";
                http.Response.Headers.ContentEncoding = "gzip";
                await using var gzip = new GZipStream(http.Response.Body, CompressionLevel.Fastest, leaveOpen: true);
                await copy.QueryTelemetryAsync(scope.Item1, scope.Item2, query, revision, Current, gzip, token);
                return Results.Empty;
            }
            catch (Exception failed) when (failed is RaceRefused or AttemptFailed or DatabaseException or HttpRequestException or OperationCanceledException)
            {
                if (http.Response.HasStarted)
                {
                    http.Abort();
                    return Results.Empty;
                }
                http.Response.Headers.Remove("Content-Encoding");
                return Error(failed is RaceRefused ? 403 : 503);
            }
        }).HasNoCommandYet(969, Accepts.Session);
    }
}

[JsonSerializable(typeof(TelemetryQuery))]
internal sealed partial class TelemetryJson : JsonSerializerContext
{
    public static TelemetryJson Strict { get; } = new(StrictJson.Options());
}
