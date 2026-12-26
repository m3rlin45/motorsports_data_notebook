using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Server;

public static partial class WebApi
{
    private static void MapRace(RouteGroupBuilder api, TeamDatabase teams, ILogger logger, EnteredCopy? copy)
    {
        // Waits for a ruling on a fifth browser-only reason, browser notifications (#969): give it none of the four until then.
        api.MapPost("/race/push-key", async (HttpContext http, CancellationToken cancel) =>
        {
            var hold = Session.Read(http.Request);
            if (hold is Session.Held.None none) return HoldsNone(http, logger, "race", none);
            var session = (Session.Held.Token)hold;
            if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) == null) return Refused;
            try
            {
                var entry = await teams.InRequestAsync(SHA256.HashData(session.Bytes), request => Task.FromResult(request.Person), cancel);
                if (entry is not Entry<Guid>.Admitted) return SignedOut(http, logger, "race", "session ended", clear: true);
                var key = await http.RequestServices.GetRequiredService<RacePush>().PublicKeyAsync(cancel);
                return Results.Json(new RacePushKey(key), RaceJson.Strict.RacePushKey);
            }
            catch (DatabaseException failed) { return Unavailable(logger, failed); }
        }).HasNoCommandYet(969, Accepts.Session);
        api.MapPost("/race/read", (HttpContext http, CancellationToken cancel) => RaceAsync(http, false, cancel)).HasNoCommandYet(1167, Accepts.Session);
        api.MapPost("/race/write", (HttpContext http, CancellationToken cancel) => RaceAsync(http, true, cancel)).HasNoCommandYet(1167, Accepts.Session);

        async Task<IResult> RaceAsync(HttpContext http, bool writing, CancellationToken cancel)
        {
            var session = Session.Read(http.Request);
            if (session is Session.Held.None none) return HoldsNone(http, logger, "race", none);
            var hash = SHA256.HashData(((Session.Held.Token)session).Bytes);
            try
            {
                if (writing)
                {
                    var body = await StrictJson.ReadAsync(http.Request, RaceJson.Strict.RaceWrite, cancel, 512 * 1024);
                    if (body == null) return Refused;
                    RaceStore? store = null;
                    var entry = await teams.InRequestAsync(hash, request =>
                    {
                        store = new RaceStore(request);
                        return store.WriteAsync(body with { AlertEndpoint = null });
                    }, cancel);
                    if (entry is not Entry<string>.Admitted answer)
                        return SignedOut(http, logger, "race", "session ended", clear: true);

                    // InRequestAsync has now committed. BigQuery is a second,
                    // recoverable system. A failure cannot undo an accepted save.
                    if (copy != null && store is { Entered: not "[]" })
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                        timeout.CancelAfter(TimeSpan.FromSeconds(2));
                        try
                        {
                            await copy.AppendAsync(body.TeamId, store.Entered, timeout.Token);
                        }
                        catch (Exception failed)
                        {
                            logger.LogWarning("Entered facts awaiting hourly repair ({Failure}).", failed.GetType().Name);
                        }
                    }
                    if (answer.Answer == "conflict" && body.AlertEndpoint != null && http.RequestServices.GetService<RacePush>() is RacePush push)
                        await push.TryAlertAsync(answer.Answer, body.AlertEndpoint, cancel);
                    return RaceResult(answer.Answer);
                }
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) == null) return Refused;
                var result = await teams.InRequestAsync(hash, request => new RaceStore(request).ReadAsync(), cancel);
                if (result is not Entry<RaceSnapshot?>.Admitted admitted) return SignedOut(http, logger, "race", "session ended", clear: true);
                return admitted.Answer is { } state ? Results.Json(state, RaceJson.Strict.RaceSnapshot) : Error(403);
            }
            catch (RaceRefused refused) { return RaceResult(refused.Status); }
            catch (Exception invalid) when (invalid is JsonException or ArgumentException or OverflowException or FormatException)
            {
                return RaceResult("invalid");
            }
            catch (DatabaseException failed) { return Unavailable(logger, failed); }
        }
    }

    private static IResult RaceResult(string status) => Results.Json(new RaceAnswer(status), RaceJson.Strict.RaceAnswer);
}

internal sealed record RaceAnswer(string Status);

internal sealed record RacePushKey(string? PublicKey);

[JsonSerializable(typeof(RacePushKey))]
[JsonSerializable(typeof(RaceSnapshot))]
[JsonSerializable(typeof(RaceWrite))]
[JsonSerializable(typeof(RaceAnswer))]
internal sealed partial class RaceJson : JsonSerializerContext
{
    public static RaceJson Strict { get; } = new(StrictJson.Options());
}
