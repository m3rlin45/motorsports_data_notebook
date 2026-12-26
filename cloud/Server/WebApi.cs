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
public static partial class WebApi
{
    private const string SignInHostRoute = "/sign-in-host";

    private const string CreateRoute = "/session/create";

    private const string ReadRoute = "/session/read";

    private const string EndRoute = "/session/end";

    public const string SignInHostPath = ApiRoutes.PagesPrefix + SignInHostRoute;

    public const string CreatePath = ApiRoutes.PagesPrefix + CreateRoute;

    public const string ReadPath = ApiRoutes.PagesPrefix + ReadRoute;

    public const string EndPath = ApiRoutes.PagesPrefix + EndRoute;

    public const string CacheControl = "private, no-store";

    internal static void MapWebApi(this WebApplication app, Deployment deployment, MainDatabase database)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("InfernoCloud.Server.Api");
        var signIn = app.Services.GetRequiredService<ISignInService>();
        var teams = new TeamDatabase(database);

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

        // The pages' writes come from the web app's own origin; a linked client's come from none.
        app.UseApiChecks(deployment.WebOrigin, deployment.LinksClients);

        var api = app.MapPagesGroup();
        MapRace(api, teams, logger, app.Services.GetService<EnteredCopy>());
        var uploads = app.Services.GetService<IUploadStorage>();
        if (uploads is not null)
        {
            MapUploads(api, teams, new DeviceDatabase(database), uploads, app.Services.GetService<IImportQueue>(), logger);
        }

        // Where signing in goes: a page cannot know the sign-in host from its own address.
        api.MapPost(
            SignInHostRoute,
            async (HttpContext http, CancellationToken cancel) =>
                await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null
                    ? RefusedFor(logger, "sign-in-host", NotTheRoutes)
                    : Results.Json(new SignInHostAnswer(deployment.SignInOrigin), WebJson.Strict.SignInHostAnswer)
        ).WithMetadata(Permissions.SignInHost);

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
        ).WithMetadata(Permissions.SessionCreate);

        api.MapPost(
            ReadRoute,
            // The cookie answered to the mark, so it is the session of the page that sent
            // it, and the guard admits it to nothing (revoked, expired, the membership
            // ended, the person gone): that session has ended, and its cookie is cleared.
            async (HttpContext http, CancellationToken cancel) =>
                await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is not { } body
                    ? RefusedFor(logger, "read", NotTheRoutes)
                    : await ForTeamAsync(teams, logger, http, "read", () => Task.FromResult<Nothing?>(body), (request, _) => ReadSessionAsync(request, uploads is not null),
                        answer => Task.FromResult(answer is null ? SignedOut(http, logger, "read", NotAdmitted, clear: true) : Results.Json(answer, WebJson.Strict.SessionAnswer)),
                        cancel, ended: NotAdmitted)
        ).WithMetadata(Permissions.SessionRead);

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
                        return Unavailable(logger, "end", unavailable.Why);
                    case var other:
                        throw new InvalidOperationException($"A call to the sign-in service ended as {other.GetType().Name}.");
                }
            }
        ).WithMetadata(Permissions.SessionEnd);
    }

    private static async Task<SessionAnswer?> ReadSessionAsync(TeamRequest request, bool uploads) =>
        await request.ReadOptionalAsync(TeamSql.PersonName, new PersonAt(request.Person)) is { } person
            ? new SessionAnswer(new TeamAnswer(request.Team, request.TeamName), new PersonAnswer(request.Person, person.Name), request.Role,
                uploads && request.May(Permissions.UploadInit), uploads && request.May(Permissions.FilesList))
            : null;

    private const string NotAdmitted = "the guard admits the token to nothing";

    private const string NotTheRoutes = "the body is not the route's JSON";

    private static IResult Refused { get; } = Results.Json(Refusal.Refused, ApiJson.Strict.Refusal, statusCode: StatusCodes.Status400BadRequest);

    private static IResult RefusedFor(ILogger logger, string route, string why)
    {
        logger.LogWarning("A request of the web app's API was refused at {Route}: {Why}.", route, why);
        return Refused;
    }

    // Who asks, by the form the route's check admitted: a linked client by its bearer (#972), or a page by its session.
    // The guard then admits that kind of sign-in alone. For neither, the answer.
    private static (byte[] Hash, bool IsClient, IResult? Stranger) CallerOf(HttpContext http, ILogger logger, string route) =>
        ApiRoutes.ClientHash(http.Request) is { } client ? (client, true, null)
        : Session.Read(http.Request) switch
        {
            Session.Held.Token held => (SHA256.HashData(held.Bytes), false, null),
            var none => ([], false, HoldsNone(http, logger, route, (Session.Held.None)none)),
        };

    // A team's route: who asks, then the body by `read`, then `work` in one transaction of theirs, then `answer` once that
    // has committed. `ended`: why the log says a caller the guard admits to nothing was signed out.
    private static async Task<IResult> ForTeamAsync<TBody, T>(
        TeamDatabase teams, ILogger logger, HttpContext http, string route, Func<Task<TBody?>> read, Func<TeamRequest, TBody, Task<T>> work,
        Func<T, Task<IResult>> answer, CancellationToken cancel, string ended = "session ended"
    )
        where TBody : class
    {
        var (hash, client, stranger) = CallerOf(http, logger, route);
        if (stranger is not null)
        {
            return stranger;
        }

        if (await read() is not { } body)
        {
            return Refused;
        }

        try
        {
            var entry = await teams.InRequestAsync(hash, ApiRoutes.PermissionOf(http), request => work(request, body), cancel, client);
            return entry is Entry<T>.Admitted admitted ? await answer(admitted.Answer) : NotLetIn(http, logger, route, entry, ended);
        }
        catch (DatabaseException failed)
        {
            return Unavailable(logger, failed, client);
        }
    }

    // A member the route's declaration does not admit is refused and stays signed in.
    private static IResult NotLetIn<T>(HttpContext http, ILogger logger, string route, Entry<T> entry, string ended = "session ended") =>
        entry is Entry<T>.Forbidden ? Error(StatusCodes.Status403Forbidden) : SignedOut(http, logger, route, ended, clear: true);

    private static IResult SignedOut(HttpContext http, ILogger logger, string route, string why, bool clear)
    {
        // A client has no cookie to clear.
        if (clear && ApiRoutes.ClientHash(http.Request) is null)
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

    // Also the plain refusal of a change by a linked client that only reads: its link goes on. A browser or an
    // uploader takes a 403 as its access ended, so theirs stays unavailable.
    private static IResult Unavailable(ILogger logger, DatabaseException failed, bool client = false)
    {
        if (client && failed.IsReadOnly)
        {
            logger.LogWarning("A linked client that only reads was refused a change.");
            return Error(StatusCodes.Status403Forbidden);
        }

        logger.LogError(failed, "The database failed a request of the web app's API.");
        return Results.Json(Refusal.Unavailable, ApiJson.Strict.Refusal, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}

internal sealed record SignInHostAnswer(string SignInHost);

internal sealed record CreateRequest(string Code, string Verifier);

internal sealed record CreateAnswer(string Mark);

internal sealed record SessionAnswer(TeamAnswer Team, PersonAnswer Person, string Role,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool UploadsEnabled,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FilesEnabled);

internal sealed record TeamAnswer(Guid Id, string Name);

internal sealed record PersonAnswer(Guid Id, string Name);

[JsonSerializable(typeof(SignInHostAnswer))]
[JsonSerializable(typeof(CreateRequest))]
[JsonSerializable(typeof(CreateAnswer))]
[JsonSerializable(typeof(SessionAnswer))]
internal sealed partial class WebJson : JsonSerializerContext
{
    public static WebJson Strict { get; } = new(StrictJson.Options());
}
