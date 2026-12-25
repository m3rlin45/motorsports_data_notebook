using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.Server;

public static partial class WebApi
{
    private static void MapRace(RouteGroupBuilder api, TeamDatabase teams, ILogger logger)
    {
        api.MapPost("/race/read", (HttpContext http, CancellationToken cancel) => RaceAsync(http, false, cancel));
        api.MapPost("/race/write", (HttpContext http, CancellationToken cancel) => RaceAsync(http, true, cancel));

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
                    var entry = await teams.InRequestAsync(hash, request => new RaceStore(request).WriteAsync(body), cancel);
                    return entry is Entry<string>.Admitted answer ? RaceResult(answer.Answer) : SignedOut(http, logger, "race", "session ended", clear: true);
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

[JsonSerializable(typeof(RaceSnapshot))]
[JsonSerializable(typeof(RaceWrite))]
[JsonSerializable(typeof(RaceAnswer))]
internal sealed partial class RaceJson : JsonSerializerContext
{
    public static RaceJson Strict { get; } = new(StrictJson.Options());
}
