using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using InfernoCloud.Data;
using InfernoCloud.Service;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.SignIn;

/// <summary>
/// The sign-in host's JSON API (#434 B2), which its static pages call. So far: enrolling by
/// invitation. Mapped only where the service was told both its environment and its database;
/// told neither (production, until its switch is on) the service's routes are the pipeline's two.
/// </summary>
/// <remarks>
/// <para>
/// Every route is a write and every write is checked before anything else (#434 B2): the request's
/// <c>Origin</c> must be exactly the sign-in host's origin, and it must carry
/// <see cref="WriteHeader"/>: <see cref="WriteHeaderValue"/>, which a page of another origin cannot
/// send without the browser asking this service first, and this service answers no such question.
/// The service's own <c>run.app</c> address, the web app's origin, and no <c>Origin</c> at all are
/// refused alike (403).
/// </para>
/// <para>
/// The check belongs to the route, not to a path: every route of the API is mapped through one
/// group, which marks it (<see cref="WriteChecked"/>), and the check runs on every request whose
/// route carries the mark, after routing has chosen the route (so whatever the letter case of the
/// path that reached it) and before the route's handler binds or reads anything. A request that
/// reaches no route is the framework's 404 or 405.
/// </para>
/// <para>
/// A request is JSON, at most <see cref="MaxBodyBytes"/>, with exactly the properties its route
/// reads. Anything else, and every refusal of an invitation, is one answer that says nothing of
/// why (400, <c>{"error":"refused"}</c>). Every answer is <c>no-store</c> (the pipeline's
/// middleware, <see cref="ServiceApp.MapPipelineRoutes"/>). No route reads a cookie or sets one
/// (#433, ruling 67).
/// </para>
/// </remarks>
public static class SignInApi
{
    /// <summary>The header every write carries.</summary>
    public const string WriteHeader = "X-Inferno";

    /// <summary>Its one value.</summary>
    public const string WriteHeaderValue = "1";

    /// <summary>The largest request body read: an answer to a ceremony with room to spare.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    /// <summary>The prefix of every route of the API: its group's.</summary>
    public const string Prefix = "/api";

    /// <summary>The routes, within the group.</summary>
    private const string OpenRoute = "/invitation/open";

    /// <inheritdoc cref="OpenRoute"/>
    private const string AcceptRoute = "/invitation/accept";

    /// <summary>The routes' paths.</summary>
    public const string OpenPath = Prefix + OpenRoute;

    /// <inheritdoc cref="OpenPath"/>
    public const string AcceptPath = Prefix + AcceptRoute;

    /// <summary>The mark of a route the write check holds; the API's group gives it to every route of it.</summary>
    public sealed class WriteChecked
    {
        private WriteChecked() { }

        internal static WriteChecked Mark { get; } = new();
    }

    internal static void MapSignInApi(this WebApplication app, Deployment deployment, MainDatabase database)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("InfernoCloud.SignIn.Api");
        var clock = app.Services.GetService<TimeProvider>() ?? TimeProvider.System;
        var passkeys = new Passkeys(deployment, logger);
        var signIn = new SignInDatabase(database);

        // The write check, on the route routing chose: a middleware after routing and before the
        // route's handler, so that nothing of the request is bound or read before it.
        app.Use(
            async (context, next) =>
            {
                if (context.GetEndpoint()?.Metadata.GetMetadata<WriteChecked>() is not null && !IsOurWrite(context.Request, deployment))
                {
                    await Answer(context, StatusCodes.Status403Forbidden, new Refusal("forbidden"));
                    return;
                }

                await next(context);
            }
        );

        // Every route of the API is mapped through this group, and no other way.
        var api = app.MapGroup(Prefix).WithMetadata(WriteChecked.Mark);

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

    private static IResult Refused { get; } = Results.Json(new Refusal("refused"), SignInJson.Default.Refusal, statusCode: 400);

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
[JsonSerializable(typeof(Refusal))]
internal sealed partial class SignInJson : JsonSerializerContext;
