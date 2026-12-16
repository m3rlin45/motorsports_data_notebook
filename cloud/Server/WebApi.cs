using System.Security.Cryptography;
using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace InfernoCloud.Server;

/// <summary>
/// The web server's JSON API (#434 B2; #433, ruling 83): the web app's session. Mapped only where
/// the service was told both its environment and its database; told neither (production, until
/// its switch is on) the service's routes are the pipeline's two and every <c>/api/…</c> is a 404.
/// </summary>
/// <remarks>
/// <para>
/// Every route is a POST mapped through the pages' group of <see cref="ApiRoutes"/>, checked by
/// its mark before its body is read: exactly one <c>Origin</c>, the web app's origin of the
/// compiled table, and <see cref="ApiRoutes.WriteHeader"/> (403 otherwise). A request is strict
/// JSON (<see cref="StrictJson"/>) with exactly the route's properties (400 otherwise). Every
/// answer of a route, the check's included, is <see cref="CacheControl"/>; no answer carries an
/// <c>Access-Control-*</c> header.
/// </para>
/// <para>
/// The session (<see cref="Session"/>): <c>create</c> sets the cookie and never reads one; a
/// request that does not hold a session is signed out (401), and its answer clears the cookie
/// only where <see cref="HoldsNone"/> says; a session the guard admits to nothing is signed out
/// with the cookie cleared, and a sign-out's answer clears it; no other answer sets a cookie.
/// Nothing is revoked on a 401. A signed-in request is one transaction entered by the guard with
/// the hash of the token (<see cref="TeamDatabase"/>); the team is what the guard resolved, never
/// a value of the request.
/// </para>
/// <para>
/// A reason goes to the service's log without a token, a code, a verifier, a mark or a cookie.
/// </para>
/// </remarks>
public static class WebApi
{
    /// <summary>The routes, within the pages' group.</summary>
    private const string SignInHostRoute = "/sign-in-host";

    /// <inheritdoc cref="SignInHostRoute"/>
    private const string CreateRoute = "/session/create";

    /// <inheritdoc cref="SignInHostRoute"/>
    private const string ReadRoute = "/session/read";

    /// <inheritdoc cref="SignInHostRoute"/>
    private const string EndRoute = "/session/end";

    /// <summary>The routes' paths.</summary>
    public const string SignInHostPath = ApiRoutes.PagesPrefix + SignInHostRoute;

    /// <inheritdoc cref="SignInHostPath"/>
    public const string CreatePath = ApiRoutes.PagesPrefix + CreateRoute;

    /// <inheritdoc cref="SignInHostPath"/>
    public const string ReadPath = ApiRoutes.PagesPrefix + ReadRoute;

    /// <inheritdoc cref="SignInHostPath"/>
    public const string EndPath = ApiRoutes.PagesPrefix + EndRoute;

    /// <summary>Every answer of a route: kept by no cache, Hosting's edge included.</summary>
    public const string CacheControl = "private, no-store";

    internal static void MapWebApi(this WebApplication app, Deployment deployment, MainDatabase database)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("InfernoCloud.Server.Api");
        var signIn = app.Services.GetRequiredService<ISignInService>();
        var teams = new TeamDatabase(database);

        // Every answer of a route, the check's 403 included, on the route routing chose.
        app.Use(
            async (context, next) =>
            {
                if (context.GetEndpoint()?.Metadata.GetMetadata<ApiRoutes.PageChecked>() is not null)
                {
                    context.Response.Headers.CacheControl = CacheControl;
                }

                await next(context);
            }
        );

        // The pages' writes come from the web app's own origin.
        app.UseApiChecks(deployment.WebOrigin);

        // Every route is mapped through this group; no other way.
        var api = app.MapPagesGroup();

        // Where signing in goes: a page cannot know the sign-in host from its own address.
        api.MapPost(
            SignInHostRoute,
            async (HttpContext http, CancellationToken cancel) =>
                await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null
                    ? RefusedFor(logger, "sign-in-host", NotTheRoutes)
                    : Results.Json(new SignInHostAnswer(deployment.SignInOrigin), WebJson.Strict.SignInHostAnswer)
        );

        // The code and the verifier the sign-in page sent back, redeemed for the sign-in's token,
        // which the cookie keeps; the page keeps the mark. No cookie the request holds is read.
        api.MapPost(
            CreateRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, WebJson.Strict.CreateRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "create", NotTheRoutes);
                }

                if (Secret.ThirtyTwoBytes(request.Code) is null)
                {
                    return RefusedFor(logger, "create", "the code is not 32 bytes in base64url");
                }

                if (Pkce.ChallengeOf(request.Verifier) is null)
                {
                    return RefusedFor(logger, "create", "the verifier is not 43 to 128 unreserved characters");
                }

                switch (await signIn.RedeemAsync(request.Code, request.Verifier, cancel))
                {
                    case SignInCall<string>.Done { Answer: var token }:
                        http.Response.Headers.Append(HeaderNames.SetCookie, Session.Cookie(token));
                        return Results.Json(new CreateAnswer(Session.MarkOf(Secret.ThirtyTwoBytes(token)!)), WebJson.Strict.CreateAnswer);
                    case SignInCall<string>.Refused:
                        return RefusedFor(logger, "create", "the sign-in service refused the code or the verifier");
                    case SignInCall<string>.Unavailable unavailable:
                        return Unavailable(logger, "create", unavailable.Why);
                    case var other:
                        throw new InvalidOperationException($"A call to the sign-in service ended as {other.GetType().Name}.");
                }
            }
        );

        // The session: the team the guard resolved, the person and the role.
        api.MapPost(
            ReadRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "read", NotTheRoutes);
                }

                var session = Session.Read(http.Request);
                if (session is Session.Held.None none)
                {
                    return HoldsNone(http, logger, "read", none);
                }

                var held = (Session.Held.Token)session;

                try
                {
                    var entry = await teams.InRequestAsync(SHA256.HashData(held.Bytes), ReadSessionAsync, cancel);
                    // The cookie answered to the mark, so it is the session of the page that sent
                    // it, and the guard admits it to nothing (revoked, expired, the membership
                    // ended, the person gone): that session has ended, and its cookie is cleared.
                    return entry is Entry<SessionAnswer?>.Admitted { Answer: { } answer }
                        ? Results.Json(answer, WebJson.Strict.SessionAnswer)
                        : SignedOut(http, logger, "read", "the guard admits the token to nothing", clear: true);
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // Signing out: the sign-in ended at the sign-in service, then the cookie cleared. The
        // server writes nothing itself; the guard is not asked.
        api.MapPost(
            EndRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "end", NotTheRoutes);
                }

                var session = Session.Read(http.Request);
                if (session is Session.Held.None none)
                {
                    return HoldsNone(http, logger, "end", none);
                }

                var held = (Session.Held.Token)session;

                switch (await signIn.EndAsync(held.Text, cancel))
                {
                    case SignInCall<Nothing>.Done:
                        http.Response.Headers.Append(HeaderNames.SetCookie, Session.Cleared);
                        return Results.Json(Nothing.Value, ApiJson.Strict.Nothing);
                    case SignInCall<Nothing>.Unavailable unavailable:
                        // Nothing is cleared, so that the person can try again.
                        return Unavailable(logger, "end", unavailable.Why);
                    case var other:
                        throw new InvalidOperationException($"A call to the sign-in service ended as {other.GetType().Name}.");
                }
            }
        );
    }

    /// <summary>
    /// The session, inside the request the guard entered: the team and its name as the guard
    /// answered them, and the person's name. Null when the person is gone, which is a sign-in
    /// that ended after the guard admitted it.
    /// </summary>
    private static async Task<SessionAnswer?> ReadSessionAsync(TeamRequest request) =>
        await request.ReadOptionalAsync(TeamSql.PersonName, new PersonAt(request.Person)) is { } person
            ? new SessionAnswer(new TeamAnswer(request.Team, request.TeamName), new PersonAnswer(request.Person, person.Name), request.Role)
            : null;

    /// <summary>The reason logged for a body that is not the route's JSON.</summary>
    private const string NotTheRoutes = "the body is not the route's JSON";

    private static IResult Refused { get; } = Results.Json(Refusal.Refused, ApiJson.Strict.Refusal, statusCode: StatusCodes.Status400BadRequest);

    /// <summary>The plain refusal, with its reason in the log.</summary>
    private static IResult RefusedFor(ILogger logger, string route, string why)
    {
        logger.LogWarning("A request of the web app's API was refused at {Route}: {Why}.", route, why);
        return Refused;
    }

    /// <summary>
    /// Signed out (401): nothing revoked, the reason in the log, and the cookie cleared where
    /// <paramref name="clear"/>.
    /// </summary>
    private static IResult SignedOut(HttpContext http, ILogger logger, string route, string why, bool clear)
    {
        if (clear)
        {
            logger.LogInformation("A request of the web app's API was signed out at {Route}: {Why}.", route, why);
            http.Response.Headers.Append(HeaderNames.SetCookie, Session.Cleared);
        }
        else
        {
            logger.LogInformation("A request of the web app's API was signed out at {Route}, its cookie kept: {Why}.", route, why);
        }

        return Results.Json(Refusal.SignedOut, ApiJson.Strict.Refusal, statusCode: StatusCodes.Status401Unauthorized);
    }

    /// <summary>
    /// A request that holds no session (<see cref="Session.Held.None"/>): signed out, with the
    /// cookie cleared where it arrived with another beside it, and left as it is otherwise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A clearing lands on whatever <c>__session</c> of ours the browser holds when the answer
    /// arrives, not on the one the request carried, and every tab of the site shares it. A tab left
    /// open while another signed out and in as a second team sends its old mark with the new
    /// session's cookie, and a clearing would sign the new session out. So the cookie is kept where
    /// it was sent with a mark that is not its own, with no mark or with two: the page is not this
    /// session's, and the session may be live. With no cookie there is nothing to clear, and the
    /// answer could land after another tab's <c>create</c> has set one. A cookie that is not a token
    /// was not written by this server, and ours is not beside it.
    /// </para>
    /// <para>
    /// Two cookies are cleared. One at least was written by another host under the domain (#433,
    /// ruling 83); it is refused and never followed, and while it lives no tab's request is served
    /// and every page drops its mark at this 401. Ours, if it is one of them, would then be a live
    /// token that the person can neither use nor end, since signing out is refused too; cleared, it
    /// leaves the browser. No tab can cause this by an old mark: the browser holds one cookie of
    /// ours. The clearing names no <c>Domain</c> and does not remove the planted cookie.
    /// </para>
    /// </remarks>
    private static IResult HoldsNone(HttpContext http, ILogger logger, string route, Session.Held.None none) =>
        SignedOut(http, logger, route, none.Why, clear: none.Several);

    private static IResult Unavailable(ILogger logger, string route, string why)
    {
        logger.LogError("The sign-in service failed a request of the web app's API at {Route}: {Why}.", route, why);
        return Results.Json(Refusal.Unavailable, ApiJson.Strict.Refusal, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    private static IResult Unavailable(ILogger logger, DatabaseException failed)
    {
        logger.LogError(failed, "The database failed a request of the web app's API.");
        return Results.Json(Refusal.Unavailable, ApiJson.Strict.Refusal, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}

/// <summary>The sign-in host's origin, where signing in goes.</summary>
internal sealed record SignInHostAnswer(string SignInHost);

/// <summary>The code the sign-in page sent back, and the PKCE verifier the web app's page kept.</summary>
internal sealed record CreateRequest(string Code, string Verifier);

/// <summary>The session's mark, which the page keeps and sends with every request.</summary>
internal sealed record CreateAnswer(string Mark);

/// <summary>The session: the team, the person and the person's role there.</summary>
internal sealed record SessionAnswer(TeamAnswer Team, PersonAnswer Person, string Role);

/// <summary>A team, by its id and its name.</summary>
internal sealed record TeamAnswer(Guid Id, string Name);

/// <summary>A person of the team, by the id of the team's record of them and their name.</summary>
internal sealed record PersonAnswer(Guid Id, string Name);

/// <summary>The web server's own records, read and written strictly (<see cref="StrictJson.Options"/>).</summary>
[JsonSerializable(typeof(SignInHostAnswer))]
[JsonSerializable(typeof(CreateRequest))]
[JsonSerializable(typeof(CreateAnswer))]
[JsonSerializable(typeof(SessionAnswer))]
internal sealed partial class WebJson : JsonSerializerContext
{
    /// <summary>The context, with the strict options.</summary>
    public static WebJson Strict { get; } = new(StrictJson.Options());
}
