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
        api.MapPost("/race/push-key", (HttpContext http, CancellationToken cancel) =>
            ForTeamAsync(teams, logger, http, "race", () => StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel), (request, _) => Task.FromResult(request.Person),
                async _ => Results.Json(new RacePushKey(await http.RequestServices.GetRequiredService<RacePush>().PublicKeyAsync(cancel)), RaceJson.Strict.RacePushKey),
                cancel)).WithMetadata(Permissions.RacePushKey);
        api.MapPost("/race/read", (HttpContext http, CancellationToken cancel) => RaceAsync(http, false, cancel)).WithMetadata(Permissions.RaceRead);
        api.MapPost("/race/write", (HttpContext http, CancellationToken cancel) => RaceAsync(http, true, cancel)).WithMetadata(Permissions.RaceWrite);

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
                    var entry = await teams.InRequestAsync(hash, ApiRoutes.PermissionOf(http), request =>
                    {
                        store = new RaceStore(request);
                        return store.WriteAsync(body with { AlertEndpoint = null });
                    }, cancel);
                    if (entry is not Entry<string>.Admitted answer)
                        return NotLetIn(http, logger, "race", entry);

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
                var result = await teams.InRequestAsync(hash, ApiRoutes.PermissionOf(http), request => new RaceStore(request).ReadAsync(), cancel);
                if (result is not Entry<RaceSnapshot?>.Admitted admitted) return NotLetIn(http, logger, "race", result);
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
