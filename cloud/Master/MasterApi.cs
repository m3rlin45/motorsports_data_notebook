using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Master;

/// <summary>
/// The master tool's JSON API. A verified IAP caller that may operate the tool
/// (<see cref="IapCaller.MayOperate"/>) opens a ten-minute operator session.
/// Each subsequent request must present both a verified assertion for the same subject and the
/// session cookie. The database keeps only the cookie token's SHA-256. All routes require the
/// master origin and write header through <see cref="ApiRoutes"/>.
/// </summary>
public static partial class MasterApi
{
    public const string SessionCookie = "__Host-operator";

    public static readonly TimeSpan SessionLifetime = MasterDatabase.SessionLifetime;

    public const string SignInRoute = "/sign-in";
    public const string SignOutRoute = "/sign-out";
    public const string HomeRoute = "/home";
    public const string ActionsRoute = "/actions";
    public const string MakeTeamRoute = "/actions/make-team";
    public const string SupportAddRoute = "/actions/support-person/add";
    public const string SupportRemoveRoute = "/actions/support-person/remove";
    public const string BreakGlassOpenRoute = "/actions/break-glass/open";
    public const string BreakGlassEndRoute = "/actions/break-glass/end";
    public const string ActionApproveRoute = "/actions/approve";
    public const string ActionRunRoute = "/actions/run";
    public const string HeldLinkRoute = "/held-link";

    public static IReadOnlyList<string> Routes { get; } =
        [
            SignInRoute,
            SignOutRoute,
            HomeRoute,
            ActionsRoute,
            MakeTeamRoute,
            SupportAddRoute,
            SupportRemoveRoute,
            BreakGlassOpenRoute,
            BreakGlassEndRoute,
            ActionApproveRoute,
            ActionRunRoute,
        ];

    /// <summary>Mapped on staging alone.</summary>
    public static IReadOnlyList<string> StagingRoutes { get; } = [HeldLinkRoute];

    internal static void MapMasterApi(this WebApplication app, Deployment deployment, MainDatabase database)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("InfernoCloud.Master.Api");
        var master = new MasterDatabase(database);
        var job = app.Services.GetService<IOperatorActionJob>();

        app.UseApiChecks(deployment.MasterOrigin);
        var api = app.MapPagesGroup();
        api.AddEndpointFilter((context, next) =>
            IapAssertion.CallerOf(context.HttpContext) is { } caller && caller.MayOperate(deployment)
                ? next(context)
                : ValueTask.FromResult<object?>(Results.StatusCode(StatusCodes.Status403Forbidden))
        );

        api.MapPost(
            SignInRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await StrictJson.ReadAsync(http.Request, ApiJson.Strict.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "sign-in", "not the route's request");
                }

                var caller = CallerOf(http);
                var session = Secret.New();
                return await Answer(
                    logger,
                    "sign-in",
                    () => master.SignInAsync(caller.Subject, session.Hash, SessionOf(http), cancel),
                    account =>
                    {
                        logger.LogInformation("Operator {Account} signed in as IAP subject {Subject}.", account, caller.Subject);
                        http.Response.Cookies.Append(SessionCookie, session.Text, CookieOptions(SessionLifetime));
                        return Results.Json(new SignedInAnswer(true), MasterJson.Strict.SignedInAnswer);
                    }
                );
            }
        );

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
                        await master.SignOutAsync(CallerOf(http).Subject, session, cancel);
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

                var caller = CallerOf(http);
                return await Answer(
                    logger,
                    "home",
                    () => master.HomeAsync(caller.Subject, session, cancel),
                    home =>
                        Results.Json(
                            new HomeAnswer(caller.Email, [.. home.Teams.Select(team => new TeamAnswer(team.Id, team.Name, team.Status, team.IsTest))]),
                            MasterJson.Strict.HomeAnswer
                        )
                );
            }
        );

        MapActions(api, deployment, logger, master, job);
        if (deployment == Deployment.Staging)
        {
            MapHeldLink(api, logger, master);
        }
    }

    private static IapCaller CallerOf(HttpContext http) =>
        IapAssertion.CallerOf(http) ?? throw new InvalidOperationException("The operator API needs a verified IAP caller.");

    private static CookieOptions CookieOptions(TimeSpan lasts) =>
        new()
        {
            Path = "/",
            Secure = true,
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            MaxAge = lasts,
        };

    private static byte[]? SessionOf(HttpContext http) =>
        http.Request.Cookies.TryGetValue(SessionCookie, out var token) && token is not null ? Secret.HashOf(token) : null;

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

internal sealed record SignedInAnswer(bool SignedIn);

internal sealed record SignedOutAnswer(bool SignedOut);

internal sealed record TeamAnswer(Guid Id, string Name, string Status, bool IsTest);

internal sealed record HomeAnswer(string Name, IReadOnlyList<TeamAnswer> Teams);

[JsonSerializable(typeof(SignedInAnswer))]
[JsonSerializable(typeof(SignedOutAnswer))]
[JsonSerializable(typeof(HomeAnswer))]
internal sealed partial class MasterJson : JsonSerializerContext
{
    public static MasterJson Strict { get; } = new(StrictJson.Options());
}
