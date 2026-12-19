using System.Text.Json;
using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Master;

/// <summary>
/// The master tool's JSON API (#434 B9; slice 8, piece B2): an operator's enrolment, sign-in and
/// sign-out, the home page, and a further key added under a touch of one the operator has. Every
/// route is a POST of the pages' group (<see cref="ApiRoutes"/>): the request's <c>Origin</c> must be
/// exactly the master tool's own (<see cref="Deployment.MasterOrigin"/>) and carry the write header,
/// and every answer is <c>no-store</c>.
/// </summary>
/// <remarks>
/// <para>
/// A session is a token in a cookie, <see cref="SessionCookie"/>: <c>__Host-</c> (set by this host
/// alone, on every path, never for another host: no sibling on <c>run.app</c> can plant one),
/// <c>Secure</c>, <c>HttpOnly</c> (no script reads it) and <c>SameSite=Strict</c> (no other site's
/// page sends it). The database keeps its SHA-256 only, and ends it ten minutes after it was made,
/// however it is used (0011). The page never holds the token.
/// </para>
/// <para>
/// Every refusal is the one answer, 400 <c>{"error":"refused"}</c>, its reason in the service's log;
/// a route that needs a session and is sent none answers 401 <c>{"error":"signed-out"}</c>.
/// </para>
/// </remarks>
public static partial class MasterApi
{
    /// <summary>The session's cookie.</summary>
    public const string SessionCookie = "__Host-operator";

    /// <summary>How long a session lasts, as the database holds it (0011): the cookie says the same.</summary>
    public static readonly TimeSpan SessionLifetime = MasterDatabase.SessionLifetime;

    public const string EnrolBeginRoute = "/enrol/begin";
    public const string EnrolFinishRoute = "/enrol/finish";
    public const string SignInBeginRoute = "/sign-in/begin";
    public const string SignInFinishRoute = "/sign-in/finish";
    public const string SignOutRoute = "/sign-out";
    public const string HomeRoute = "/home";
    public const string KeyBeginRoute = "/keys/add/begin";
    public const string KeyApproveRoute = "/keys/add/approve";
    public const string KeyFinishRoute = "/keys/add/finish";
    public const string ActionsRoute = "/actions";
    public const string MakeTeamRoute = "/actions/make-team";
    public const string SupportAddRoute = "/actions/support-person/add";
    public const string SupportRemoveRoute = "/actions/support-person/remove";
    public const string BreakGlassOpenRoute = "/actions/break-glass/open";
    public const string BreakGlassEndRoute = "/actions/break-glass/end";
    public const string ActionApproveRoute = "/actions/approve";
    public const string ActionRunRoute = "/actions/run";

    /// <summary>Every route of the API, under <see cref="ApiRoutes.PagesPrefix"/>.</summary>
    public static IReadOnlyList<string> Routes { get; } =
        [
            EnrolBeginRoute,
            EnrolFinishRoute,
            SignInBeginRoute,
            SignInFinishRoute,
            SignOutRoute,
            HomeRoute,
            KeyBeginRoute,
            KeyApproveRoute,
            KeyFinishRoute,
            ActionsRoute,
            MakeTeamRoute,
            SupportAddRoute,
            SupportRemoveRoute,
            BreakGlassOpenRoute,
            BreakGlassEndRoute,
            ActionApproveRoute,
            ActionRunRoute,
        ];

    /// <summary>Adds the API. Call it after <c>MapPipelineRoutes</c>.</summary>
    /// <param name="app">The service's application.</param>
    /// <param name="deployment">The environment it was told it runs in.</param>
    /// <param name="database">Its database.</param>
    internal static void MapMasterApi(this WebApplication app, Deployment deployment, MainDatabase database)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("InfernoCloud.Master.Api");
        var keys = new OperatorKeys(deployment, logger);
        var master = new MasterDatabase(database);
        var job = app.Services.GetService<IOperatorActionJob>();

        app.UseApiChecks(deployment.MasterOrigin);
        var api = app.MapPagesGroup();

        // The enrolment's page, opened from the link the master-enrol script printed.
        api.MapPost(
            EnrolBeginRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, MasterJson.Strict.EnrolRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "enrol/begin", "not the route's request");
                }

                if (Secret.HashOf(request.Token) is not { } token)
                {
                    return RefusedFor(logger, "enrol/begin", "the token is not 32 bytes in base64url");
                }

                return await Answer(
                    logger,
                    "enrol/begin",
                    () => master.OpenEnrolmentAsync(token, (registrant, lookups) => keys.BeginRegistrationAsync(registrant, lookups, http, cancel), cancel),
                    Opened
                );
            }
        );

        // The key's answer: the key saved, the enrolment used, and a session.
        api.MapPost(
            EnrolFinishRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await AnswerOf(http, cancel) is not { } request)
                {
                    return RefusedFor(logger, "enrol/finish", "not the route's request");
                }

                var session = Secret.New();
                var credential = request.Credential.GetRawText();
                return await Answer(
                    logger,
                    "enrol/finish",
                    () =>
                        master.FinishEnrolmentAsync(
                            request.Ceremony,
                            (state, lookups) => keys.VerifyRegistrationAsync(state, credential, lookups, http, cancel),
                            session.Hash,
                            cancel
                        ),
                    account => SignedIn(logger, "enrol/finish", account, http, session)
                );
            }
        );

        // The sign-in page: an assertion for a discoverable key, for nobody.
        api.MapPost(
            SignInBeginRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "sign-in/begin", "not the route's request");
                }

                try
                {
                    return Opened(await master.OpenSignInAsync(lookups => keys.BeginSignInAsync(lookups, http, cancel), cancel));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The key's answer: a session.
        api.MapPost(
            SignInFinishRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await AnswerOf(http, cancel) is not { } request)
                {
                    return RefusedFor(logger, "sign-in/finish", "not the route's request");
                }

                var session = Secret.New();
                var credential = request.Credential.GetRawText();
                return await Answer(
                    logger,
                    "sign-in/finish",
                    () =>
                        master.FinishSignInAsync(
                            request.Ceremony,
                            (state, lookups) => keys.VerifyAssertionAsync(state, credential, lookups, http, cancel),
                            session.Hash,
                            cancel
                        ),
                    account => SignedIn(logger, "sign-in/finish", account, http, session)
                );
            }
        );

        // The session ended, and its cookie taken away, whether or not it was live.
        api.MapPost(
            SignOutRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "sign-out", "not the route's request");
                }

                try
                {
                    if (SessionOf(http) is { } session)
                    {
                        await master.SignOutAsync(session, cancel);
                    }

                    http.Response.Cookies.Delete(SessionCookie, CookieOptions(TimeSpan.Zero));
                    return Results.Json(new SignedOutAnswer(true), MasterJson.Strict.SignedOutAnswer);
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The home page: the operator, their keys and, once they have two, the registry.
        api.MapPost(
            HomeRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "home", "not the route's request");
                }

                if (SessionOf(http) is not { } session)
                {
                    return SignedOut;
                }

                return await Answer(
                    logger,
                    "home",
                    () => master.HomeAsync(session, cancel),
                    home =>
                        Results.Json(
                            new HomeAnswer(
                                home.Name,
                                [.. home.Keys.Select(key => new KeyAnswer(key.Place, Utc(key.CreatedAt), key.LastUsedAt is { } used ? Utc(used) : null))],
                                home.Keys.Count < MasterDatabase.KeysBeforeAnything,
                                home.Teams is { } teams ? [.. teams.Select(team => new TeamAnswer(team.Id, team.Name, team.Status))] : null
                            ),
                            MasterJson.Strict.HomeAnswer
                        )
                );
            }
        );

        // A further key, first approved by a touch of a key the operator has.
        api.MapPost(
            KeyBeginRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "keys/add/begin", "not the route's request");
                }

                if (SessionOf(http) is not { } session)
                {
                    return SignedOut;
                }

                return await Answer(
                    logger,
                    "keys/add/begin",
                    () => master.OpenKeyApprovalAsync(session, (account, lookups) => keys.BeginApprovalAsync(account, lookups, http, cancel), cancel),
                    Opened
                );
            }
        );

        // The approval's answer: the new key's registration.
        api.MapPost(
            KeyApproveRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await AnswerOf(http, cancel) is not { } request)
                {
                    return RefusedFor(logger, "keys/add/approve", "not the route's request");
                }

                if (SessionOf(http) is not { } session)
                {
                    return SignedOut;
                }

                var credential = request.Credential.GetRawText();
                return await Answer(
                    logger,
                    "keys/add/approve",
                    () =>
                        master.ApproveKeyAsync(
                            session,
                            request.Ceremony,
                            (state, lookups) => keys.VerifyAssertionAsync(state, credential, lookups, http, cancel),
                            (registrant, lookups) => keys.BeginRegistrationAsync(registrant, lookups, http, cancel),
                            cancel
                        ),
                    Opened
                );
            }
        );

        // The new key's answer: the key saved in the first free place.
        api.MapPost(
            KeyFinishRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await AnswerOf(http, cancel) is not { } request)
                {
                    return RefusedFor(logger, "keys/add/finish", "not the route's request");
                }

                if (SessionOf(http) is not { } session)
                {
                    return SignedOut;
                }

                var credential = request.Credential.GetRawText();
                return await Answer(
                    logger,
                    "keys/add/finish",
                    () =>
                        master.AddKeyAsync(
                            session,
                            request.Ceremony,
                            (state, lookups) => keys.VerifyRegistrationAsync(state, credential, lookups, http, cancel),
                            cancel
                        ),
                    place => Results.Json(new KeyAddedAnswer(place), MasterJson.Strict.KeyAddedAnswer)
                );
            }
        );

        MapActions(api, logger, keys, master, job);
    }

    /// <summary>The cookie's settings: this host alone, every path, sent by no other site's page and read by no script.</summary>
    private static CookieOptions CookieOptions(TimeSpan lasts) =>
        new()
        {
            Path = "/",
            Secure = true,
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            MaxAge = lasts,
        };

    /// <summary>A session started: its cookie set, and nothing of it in the answer's body.</summary>
    private static IResult SignedIn(HttpContext http, Secret session)
    {
        http.Response.Cookies.Append(SessionCookie, session.Text, CookieOptions(SessionLifetime));
        return Results.Json(new SignedInAnswer(true), MasterJson.Strict.SignedInAnswer);
    }

    /// <summary>The SHA-256 of the request's session token; null where it sends none, or one that is not a token.</summary>
    private static byte[]? SessionOf(HttpContext http) =>
        http.Request.Cookies.TryGetValue(SessionCookie, out var token) && token is not null ? Secret.HashOf(token) : null;

    /// <summary>A ceremony's answer: its id and the credential, as the browser's <c>toJSON()</c> writes it.</summary>
    private static async Task<AnswerRequest?> AnswerOf(HttpContext http, CancellationToken cancel) =>
        await StrictJson.ReadAsync(http.Request, MasterJson.Strict.AnswerRequest, cancel) is { Credential.ValueKind: JsonValueKind.Object } request
            ? request
            : null;

    private static IResult Opened(CeremonyOpened opened)
    {
        using var options = JsonDocument.Parse(opened.OptionsJson);
        return Results.Json(new OpenedAnswer(opened.Ceremony, options.RootElement.Clone()), MasterJson.Strict.OpenedAnswer);
    }

    /// <summary>A step's answer: what it made, or the plain refusal with its reason in the log.</summary>
    private static async Task<IResult> Answer<T>(ILogger logger, string at, Func<Task<MasterStep<T>>> step, Func<T, IResult> done)
    {
        try
        {
            return await step() switch
            {
                MasterStep<T>.Done finished => done(finished.Made),
                MasterStep<T>.Refused refused => RefusedFor(logger, at, refused.Why),
                MasterStep<T>.SignedOut => SignedOut,
                var other => throw new InvalidOperationException($"A step of the master tool ended as {other.GetType().Name}."),
            };
        }
        catch (DatabaseException failed)
        {
            return Unavailable(logger, failed);
        }
    }

    /// <summary>
    /// A session begun, and in the log the account and the Google identity IAP let through for it,
    /// by IAP's subject (<c>sub</c>), never the address; at a desk there is no IAP.
    /// </summary>
    private static IResult SignedIn(ILogger logger, string step, Guid account, HttpContext http, Secret session)
    {
        logger.LogInformation(
            "An operator signed in at {Step}: account {Account}, IAP's {Subject}.",
            step,
            account,
            IapAssertion.CallerOf(http)?.Subject ?? "none (no IAP at a desk)"
        );
        return SignedIn(http, session);
    }

    private static DateTimeOffset Utc(DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Utc));

    private static IResult Refused { get; } = Results.Json(Refusal.Refused, ApiJson.Strict.Refusal, statusCode: 400);

    private static IResult SignedOut { get; } = Results.Json(Refusal.SignedOut, ApiJson.Strict.Refusal, statusCode: 401);

    private static IResult RefusedFor(ILogger logger, string step, string why)
    {
        logger.LogWarning("A step of the master tool was refused at {Step}: {Why}.", step, why);
        return Refused;
    }

    private static IResult Unavailable(ILogger logger, DatabaseException failed)
    {
        logger.LogError(failed, "The database failed a request of the master tool's API.");
        return Results.Json(Refusal.Unavailable, ApiJson.Strict.Refusal, statusCode: 503);
    }
}

/// <summary>What the enrolment's page sends from its link: the token, as the fragment holds it.</summary>
internal sealed record EnrolRequest(string Token);

/// <summary>The browser's answer to a ceremony.</summary>
/// <param name="Credential">The credential, as the browser's <c>PublicKeyCredential.toJSON()</c> writes it.</param>
internal sealed record AnswerRequest(Guid Ceremony, JsonElement Credential);

/// <summary>A ceremony opened: its id and the options for <c>navigator.credentials</c>.</summary>
internal sealed record OpenedAnswer(Guid Ceremony, JsonElement Options);

internal sealed record SignedInAnswer(bool SignedIn);

internal sealed record SignedOutAnswer(bool SignedOut);

/// <summary>A key as the page shows it.</summary>
internal sealed record KeyAnswer(int Place, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt);

/// <summary>A team of the registry.</summary>
internal sealed record TeamAnswer(Guid Id, string Name, string Status);

/// <summary>The home page: <paramref name="Teams"/> is null until the operator has enough keys (<paramref name="SecondKeyNeeded"/> is then true).</summary>
internal sealed record HomeAnswer(string Name, IReadOnlyList<KeyAnswer> Keys, bool SecondKeyNeeded, IReadOnlyList<TeamAnswer>? Teams);

internal sealed record KeyAddedAnswer(int Place);

/// <summary>The master tool's own records, read and written strictly (<see cref="StrictJson.Options"/>).</summary>
[JsonSerializable(typeof(EnrolRequest))]
[JsonSerializable(typeof(AnswerRequest))]
[JsonSerializable(typeof(OpenedAnswer))]
[JsonSerializable(typeof(SignedInAnswer))]
[JsonSerializable(typeof(SignedOutAnswer))]
[JsonSerializable(typeof(HomeAnswer))]
[JsonSerializable(typeof(KeyAddedAnswer))]
internal sealed partial class MasterJson : JsonSerializerContext
{
    /// <summary>The context, with the strict options.</summary>
    public static MasterJson Strict { get; } = new(StrictJson.Options());
}
