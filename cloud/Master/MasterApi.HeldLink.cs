using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Master;

public static partial class MasterApi
{
    // The newest link held for a test address in place of being mailed (#977), on staging alone. Neither the link nor
    // the address is logged.
    private static void MapHeldLink(RouteGroupBuilder api, ILogger logger, MasterDatabase master) =>
        api.MapPost(
            HeldLinkRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, MasterJson.Strict.HeldLinkRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "held-link", "not the route's request");
                }

                if (!HeldMail.Kinds.Contains(request.Kind) || MailAddresses.AsKept(request.Email) is not { } address || !TestAddresses.Has(address))
                {
                    return RefusedFor(logger, "held-link", "the kind is not one held, or the address is not a test address");
                }

                if (SessionOf(http) is not { } session)
                {
                    return SignedOut;
                }

                return await Answer(
                    logger,
                    "held-link",
                    () => master.HeldLinkAsync(CallerOf(http).Subject, session, address, request.Kind, cancel),
                    link => Results.Json(new HeldLinkAnswer(link), MasterJson.Strict.HeldLinkAnswer)
                );
            }
        );
}

internal sealed record HeldLinkRequest(string Email, string Kind);

internal sealed record HeldLinkAnswer(string Link);

[JsonSerializable(typeof(HeldLinkRequest))]
[JsonSerializable(typeof(HeldLinkAnswer))]
internal sealed partial class MasterJson { }
