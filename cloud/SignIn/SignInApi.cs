using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.SignIn;

/// <summary>
/// The sign-in service's JSON API (#434 B2): what the sign-in host's static pages call (enrolling
/// by invitation; signing in, picking a team and the web app's one-time code), and what the web
/// app's server calls (the code redeemed for a sign-in's token; a sign-in ended). Mapped only
/// where the service was told both its environment and its database; told neither (production,
/// until its switch is on) the service's routes are the pipeline's two.
/// </summary>
/// <remarks>
/// <para>
/// Every route is a POST, and is checked before anything else by the group it is mapped through,
/// which marks it; nothing is mapped outside the two groups. A page's route
/// (<see cref="WriteChecked"/>): the request's <c>Origin</c> must be exactly the sign-in host's
/// origin, and it must carry <see cref="WriteHeader"/>: <see cref="WriteHeaderValue"/>, which a
/// page of another origin cannot send without the browser asking this service first, and this
/// service answers no such question; the service's own <c>run.app</c> address, the web app's
/// origin, and no <c>Origin</c> at all are refused alike (403). A server's route
/// (<see cref="ServerChecked"/>): the request carries no <c>Origin</c> at all, which a browser's
/// POST always does, so that no page of any origin, ours included, reaches it (403).
/// </para>
/// <para>
/// The check belongs to the route, not to a path: it runs on every request whose route carries a
/// mark, after routing has chosen the route (so whatever the letter case of the path that reached
/// it) and before the route's handler binds or reads anything. A request that reaches no route is
/// the framework's 404 or 405.
/// </para>
/// <para>
/// A request is JSON, at most <see cref="MaxBodyBytes"/>, with exactly the properties its route
/// reads. Anything else, and every refusal, is one answer that says nothing of why (400,
/// <c>{"error":"refused"}</c>); the reason of a sign-in's refusal goes to the service's log,
/// without a token or an address. Every answer is <c>no-store</c> (the pipeline's middleware,
/// <see cref="ServiceApp.MapPipelineRoutes"/>). No route reads a cookie or sets one (#433, ruling
/// 67).
/// </para>
/// </remarks>
public static class SignInApi
{
    /// <summary>The header every write of a page carries.</summary>
    public const string WriteHeader = "X-Inferno";

    /// <summary>Its one value.</summary>
    public const string WriteHeaderValue = "1";

    /// <summary>The largest request body read: an answer to a ceremony with room to spare.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    /// <summary>The prefix of every route of the pages: their group's.</summary>
    public const string Prefix = "/api";

    /// <summary>The prefix of every route of the web app's server: their group's.</summary>
    public const string ServerPrefix = "/server";

    /// <summary>The routes, within their group.</summary>
    private const string OpenRoute = "/invitation/open";

    /// <inheritdoc cref="OpenRoute"/>
    private const string AcceptRoute = "/invitation/accept";

    /// <inheritdoc cref="OpenRoute"/>
    private const string WebAppRoute = "/web-app";

    /// <inheritdoc cref="OpenRoute"/>
    private const string BeginRoute = "/sign-in/begin";

    /// <inheritdoc cref="OpenRoute"/>
    private const string FinishRoute = "/sign-in/finish";

    /// <inheritdoc cref="OpenRoute"/>
    private const string TeamRoute = "/sign-in/team";

    /// <inheritdoc cref="OpenRoute"/>
    private const string CodeRoute = "/sign-in/code";

    /// <inheritdoc cref="OpenRoute"/>
    private const string TokenRoute = "/token";

    /// <inheritdoc cref="OpenRoute"/>
    private const string RevokeRoute = "/revoke";

    /// <summary>The routes' paths.</summary>
    public const string OpenPath = Prefix + OpenRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string AcceptPath = Prefix + AcceptRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string WebAppPath = Prefix + WebAppRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string BeginPath = Prefix + BeginRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string FinishPath = Prefix + FinishRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string TeamPath = Prefix + TeamRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string CodePath = Prefix + CodeRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string TokenPath = ServerPrefix + TokenRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string RevokePath = ServerPrefix + RevokeRoute;

    /// <summary>
    /// The web app's page a sign-in returns to, on <see cref="Deployment.WebOrigin"/>, with the code
    /// and the web app's own state in its fragment: compiled in, never taken from a request.
    /// </summary>
    public const string SignedInPath = "/signed-in";

    /// <summary>How long a pass lasts (#434 B2): one key touch per sitting.</summary>
    public static readonly TimeSpan PassLifetime = TimeSpan.FromMinutes(5);

    /// <summary>How long the web app's one-time code can be redeemed (#434 B2).</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromSeconds(60);

    /// <summary>The longest a sign-in lasts (#434 B2: 90 days at most).</summary>
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(90);

    /// <summary>The mark of a page's route, which the write check holds; the pages' group gives it to every route of it.</summary>
    public sealed class WriteChecked
    {
        private WriteChecked() { }

        internal static WriteChecked Mark { get; } = new();
    }

    /// <summary>The mark of a route of the web app's server, which the server check holds; the server's group gives it to every route of it.</summary>
    public sealed class ServerChecked
    {
        private ServerChecked() { }

        internal static ServerChecked Mark { get; } = new();
    }

    internal static void MapSignInApi(this WebApplication app, Deployment deployment, MainDatabase database)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("InfernoCloud.SignIn.Api");
        var clock = app.Services.GetService<TimeProvider>() ?? TimeProvider.System;
        var passkeys = new Passkeys(deployment, logger);
        var signIn = new SignInDatabase(database);

        // The checks, on the route routing chose: a middleware after routing and before the
        // route's handler, so that nothing of the request is bound or read before them.
        app.Use(
            async (context, next) =>
            {
                var marks = context.GetEndpoint()?.Metadata;
                if (
                    (marks?.GetMetadata<WriteChecked>() is not null && !IsOurWrite(context.Request, deployment))
                    || (marks?.GetMetadata<ServerChecked>() is not null && context.Request.Headers.Origin.Count != 0)
                )
                {
                    await Answer(context, StatusCodes.Status403Forbidden, new Refusal("forbidden"));
                    return;
                }

                await next(context);
            }
        );

        // Every route of the pages is mapped through this group, and every route of the web
        // app's server through the next; no other way.
        var api = app.MapGroup(Prefix).WithMetadata(WriteChecked.Mark);
        var server = app.MapGroup(ServerPrefix).WithMetadata(ServerChecked.Mark);

        // The invitation's page, opened from its link: a registration ceremony bound to it.
        api.MapPost(
            OpenRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await ReadAsync(http.Request, SignInJson.Default.OpenRequest, cancel) is not { } request)
                {
                    return Refused;
                }

                if (InvitationLink.From(request.Team, request.Token) is not { } link)
                {
                    return Refused;
                }

                try
                {
                    var opening = await signIn.OpenInvitationAsync(
                        new InvitationKey(link.Team, link.Hash),
                        clock.GetUtcNow() + Passkeys.CeremonyLifetime,
                        (registrant, lookups) => passkeys.BeginRegistrationAsync(registrant, lookups, http, cancel),
                        cancel
                    );
                    if (opening is not InvitationOpening.Opened opened)
                    {
                        return Refused;
                    }

                    using var options = JsonDocument.Parse(opened.OptionsJson);
                    return Results.Json(
                        new OpenAnswer(
                            opened.Ceremony,
                            options.RootElement.Clone(),
                            opened.Invited.TeamName,
                            opened.Invited.Role,
                            opened.Invited.Address,
                            opened.Invited.PersonName
                        ),
                        SignInJson.Default.OpenAnswer
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The browser's answer: the account, its passkey and its membership, or nothing.
        api.MapPost(
            AcceptRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (
                    await ReadAsync(http.Request, SignInJson.Default.AcceptRequest, cancel) is not { } request
                    || request.Credential.ValueKind != JsonValueKind.Object
                )
                {
                    return Refused;
                }

                if (InvitationLink.From(request.Team, request.Token) is not { } link)
                {
                    return Refused;
                }

                try
                {
                    var credential = request.Credential.GetRawText();
                    var acceptance = await signIn.AcceptInvitationAsync(
                        new InvitationKey(link.Team, link.Hash),
                        request.Ceremony,
                        (state, lookups) => passkeys.VerifyRegistrationAsync(state, credential, lookups, http, cancel),
                        cancel
                    );
                    return acceptance is InvitationAcceptance.Accepted
                        ? Results.Json(new AcceptAnswer(true), SignInJson.Default.AcceptAnswer)
                        : Refused;
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The web app's origin, where signing in starts: a page cannot know it from its own address.
        api.MapPost(
            WebAppRoute,
            async (HttpContext http, CancellationToken cancel) =>
                await ReadAsync(http.Request, SignInJson.Default.Nothing, cancel) is null
                    ? RefusedFor(logger, "web-app", NotTheRoutes)
                    : Results.Json(new WebAppAnswer(deployment.WebOrigin), SignInJson.Default.WebAppAnswer)
        );

        // The sign-in page, opened: an assertion ceremony for a discoverable passkey, for nobody.
        api.MapPost(
            BeginRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await ReadAsync(http.Request, SignInJson.Default.Nothing, cancel) is null)
                {
                    return RefusedFor(logger, "begin", NotTheRoutes);
                }

                try
                {
                    var opened = await signIn.OpenSignInAsync(
                        clock.GetUtcNow() + Passkeys.CeremonyLifetime,
                        lookups => passkeys.BeginSignInAsync(lookups, http, cancel),
                        cancel
                    );
                    using var options = JsonDocument.Parse(opened.OptionsJson);
                    return Results.Json(new BeginAnswer(opened.Ceremony, options.RootElement.Clone()), SignInJson.Default.BeginAnswer);
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The browser's answer: the account's pass and its teams, or nothing.
        api.MapPost(
            FinishRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (
                    await ReadAsync(http.Request, SignInJson.Default.FinishRequest, cancel) is not { } request
                    || request.Credential.ValueKind != JsonValueKind.Object
                )
                {
                    return RefusedFor(logger, "finish", NotTheRoutes);
                }

                try
                {
                    var credential = request.Credential.GetRawText();
                    var pass = Secret.New();
                    var finished = await signIn.FinishSignInAsync(
                        request.Ceremony,
                        (state, lookups) => passkeys.VerifySignInAsync(state, credential, lookups, http, cancel),
                        new PassToMake(pass.Hash, clock.GetUtcNow() + PassLifetime),
                        cancel
                    );
                    return Answered(
                        finished,
                        "finish",
                        logger,
                        signedIn =>
                            Results.Json(
                                new FinishAnswer(pass.Text, [.. signedIn.Teams.Select(team => new TeamAnswer(team.Id, team.Name, team.Role))]),
                                SignInJson.Default.FinishAnswer
                            )
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The team picked: a pass for the account and that team.
        api.MapPost(
            TeamRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await ReadAsync(http.Request, SignInJson.Default.TeamRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "team", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "team", "the pass is not 32 bytes in base64url");
                }

                try
                {
                    var teamPass = Secret.New();
                    var picked = await signIn.PickTeamAsync(pass, request.Team, teamPass.Hash, cancel);
                    return Answered(picked, "team", logger, _ => Results.Json(new PassAnswer(teamPass.Text), SignInJson.Default.PassAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The web app's one-time code, for the team's pass, and the address it goes back to.
        api.MapPost(
            CodeRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await ReadAsync(http.Request, SignInJson.Default.CodeRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "code", NotTheRoutes);
                }

                if (Secret.HashOf(request.Pass) is not { } pass)
                {
                    return RefusedFor(logger, "code", "the pass is not 32 bytes in base64url");
                }

                if (Pkce.Challenge(request.Challenge) is not { } challenge)
                {
                    return RefusedFor(logger, "code", "the challenge is not 32 bytes in base64url");
                }

                try
                {
                    var code = Secret.New();
                    var made = await signIn.MakeCodeAsync(pass, new CodeToMake(code.Hash, challenge, clock.GetUtcNow() + CodeLifetime), cancel);
                    return Answered(
                        made,
                        "code",
                        logger,
                        _ => Results.Json(new CodeAnswer(code.Text, deployment.WebOrigin + SignedInPath), SignInJson.Default.CodeAnswer)
                    );
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The web app's server redeems the code with the PKCE verifier: a sign-in, and its token once.
        server.MapPost(
            TokenRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await ReadAsync(http.Request, SignInJson.Default.TokenRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "token", NotTheRoutes);
                }

                if (Secret.HashOf(request.Code) is not { } code)
                {
                    return RefusedFor(logger, "token", "the code is not 32 bytes in base64url");
                }

                if (Pkce.ChallengeOf(request.Verifier) is not { } verifier)
                {
                    return RefusedFor(logger, "token", "the verifier is not 43 to 128 unreserved characters");
                }

                try
                {
                    var token = Secret.New();
                    var redeemed = await signIn.RedeemCodeAsync(
                        code,
                        verifier,
                        new SessionToMake(token.Hash, clock.GetUtcNow() + SessionLifetime),
                        cancel
                    );
                    return Answered(redeemed, "token", logger, _ => Results.Json(new TokenAnswer(token.Text), SignInJson.Default.TokenAnswer));
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );

        // The web app's server signs out: the sign-in its token names is ended. The answer is the
        // same whether or not the token names one.
        server.MapPost(
            RevokeRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                if (await ReadAsync(http.Request, SignInJson.Default.RevokeRequest, cancel) is not { } request)
                {
                    return RefusedFor(logger, "revoke", NotTheRoutes);
                }

                if (Secret.HashOf(request.Token) is not { } token)
                {
                    return RefusedFor(logger, "revoke", "the token is not 32 bytes in base64url");
                }

                try
                {
                    await signIn.EndSignInAsync(token, cancel);
                    return Results.Json(new Nothing(), SignInJson.Default.Nothing);
                }
                catch (DatabaseException failed)
                {
                    return Unavailable(logger, failed);
                }
            }
        );
    }

    /// <summary>Whether a request is a write of the sign-in host's own pages.</summary>
    private static bool IsOurWrite(HttpRequest request, Deployment deployment) =>
        request.Headers.Origin is [{ } origin] && string.Equals(origin, deployment.SignInOrigin, StringComparison.Ordinal)
        && request.Headers[WriteHeader] is [WriteHeaderValue];

    /// <summary>
    /// The request's JSON, read by hand up to the cap and with exactly the route's properties;
    /// null for anything else, which is refused like everything else.
    /// </summary>
    private static async Task<T?> ReadAsync<T>(HttpRequest request, JsonTypeInfo<T> type, CancellationToken cancel)
        where T : class
    {
        if (!request.HasJsonContentType() || request.ContentLength > MaxBodyBytes)
        {
            return null;
        }

        var buffer = new byte[MaxBodyBytes + 1];
        var length = 0;
        while (length < buffer.Length && await request.Body.ReadAsync(buffer.AsMemory(length), cancel) is > 0 and var read)
        {
            length += read;
        }

        if (length > MaxBodyBytes)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(buffer.AsSpan(0, length), type);
        }
        catch (JsonException)
        {
            // Malformed, a property missing, null or not the route's: the same plain refusal.
            return null;
        }
    }

    /// <summary>The reason logged for a body that is not the route's JSON.</summary>
    private const string NotTheRoutes = "the body is not the route's JSON";

    private static IResult Refused { get; } = Results.Json(new Refusal("refused"), SignInJson.Default.Refusal, statusCode: 400);

    /// <summary>The plain refusal, with its reason in the log.</summary>
    private static IResult RefusedFor(ILogger logger, string step, string why)
    {
        logger.LogWarning("A sign-in step was refused at {Step}: {Why}.", step, why);
        return Refused;
    }

    /// <summary>A step's answer: what it made, or the plain refusal with its reason in the log.</summary>
    private static IResult Answered<T>(SignInStep<T> step, string at, ILogger logger, Func<T, IResult> done) =>
        step switch
        {
            SignInStep<T>.Done finished => done(finished.Made),
            SignInStep<T>.Refused refused => RefusedFor(logger, at, refused.Why),
            _ => throw new InvalidOperationException($"A step of signing in ended as {step.GetType().Name}, which is neither done nor refused."),
        };

    private static IResult Unavailable(ILogger logger, DatabaseException failed)
    {
        logger.LogError(failed, "The database failed a request of the sign-in API.");
        return Results.Json(new Refusal("unavailable"), SignInJson.Default.Refusal, statusCode: 503);
    }

    private static Task Answer(HttpContext context, int status, Refusal refusal)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(refusal, SignInJson.Default.Refusal);
    }
}

/// <summary>What the invitation's page sends from its link: the team and the token, as the fragment holds them.</summary>
internal sealed record OpenRequest(string Team, string Token);

/// <summary>The browser's answer to a ceremony, with the link it was opened from.</summary>
/// <param name="Credential">The credential, as the browser's <c>PublicKeyCredential.toJSON()</c> writes it.</param>
internal sealed record AcceptRequest(string Team, string Token, Guid Ceremony, JsonElement Credential);

/// <summary>A ceremony for the invitation, with what the page shows.</summary>
/// <param name="Options">The options for <c>navigator.credentials.create</c>, in WebAuthn's JSON form.</param>
internal sealed record OpenAnswer(Guid Ceremony, JsonElement Options, string TeamName, string Role, string Address, string PersonName);

/// <summary>The passkey is saved and the account made. Enrolling does not sign in.</summary>
internal sealed record AcceptAnswer(bool Enrolled);

/// <summary>An object with no properties: what a request that names nothing sends, and what a revocation answers.</summary>
internal sealed record Nothing;

/// <summary>The web app's origin.</summary>
internal sealed record WebAppAnswer(string WebApp);

/// <summary>An assertion ceremony, for nobody.</summary>
/// <param name="Options">The options for <c>navigator.credentials.get</c>, in WebAuthn's JSON form.</param>
internal sealed record BeginAnswer(Guid Ceremony, JsonElement Options);

/// <summary>The browser's answer to an assertion ceremony.</summary>
/// <param name="Credential">The credential, as the browser's <c>PublicKeyCredential.toJSON()</c> writes it.</param>
internal sealed record FinishRequest(Guid Ceremony, JsonElement Credential);

/// <summary>The account's pass, and the teams it may pick.</summary>
internal sealed record FinishAnswer(string Pass, TeamAnswer[] Teams);

/// <summary>A team the account may pick: its id, its name and the account's role there.</summary>
internal sealed record TeamAnswer(Guid Id, string Name, string Role);

/// <summary>The account's pass and the team picked.</summary>
internal sealed record TeamRequest(string Pass, Guid Team);

/// <summary>A pass.</summary>
internal sealed record PassAnswer(string Pass);

/// <summary>A team's pass and the web app's PKCE challenge.</summary>
internal sealed record CodeRequest(string Pass, string Challenge);

/// <summary>The one-time code, and the web app's address the page sends it to.</summary>
internal sealed record CodeAnswer(string Code, string ReturnTo);

/// <summary>The code and the PKCE verifier, from the web app's server.</summary>
internal sealed record TokenRequest(string Code, string Verifier);

/// <summary>The sign-in's token, given out this once.</summary>
internal sealed record TokenAnswer(string Token);

/// <summary>A sign-in's token, from the web app's server.</summary>
internal sealed record RevokeRequest(string Token);

/// <summary>A refusal that says nothing of why.</summary>
internal sealed record Refusal(string Error);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false
)]
[JsonSerializable(typeof(OpenRequest))]
[JsonSerializable(typeof(AcceptRequest))]
[JsonSerializable(typeof(OpenAnswer))]
[JsonSerializable(typeof(AcceptAnswer))]
[JsonSerializable(typeof(Nothing))]
[JsonSerializable(typeof(WebAppAnswer))]
[JsonSerializable(typeof(BeginAnswer))]
[JsonSerializable(typeof(FinishRequest))]
[JsonSerializable(typeof(FinishAnswer))]
[JsonSerializable(typeof(TeamRequest))]
[JsonSerializable(typeof(PassAnswer))]
[JsonSerializable(typeof(CodeRequest))]
[JsonSerializable(typeof(CodeAnswer))]
[JsonSerializable(typeof(TokenRequest))]
[JsonSerializable(typeof(TokenAnswer))]
[JsonSerializable(typeof(RevokeRequest))]
[JsonSerializable(typeof(Refusal))]
internal sealed partial class SignInJson : JsonSerializerContext;
