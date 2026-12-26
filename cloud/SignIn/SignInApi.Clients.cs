using System.Text.Json.Serialization;
using InfernoCloud.Data;
using InfernoCloud.Service;

namespace InfernoCloud.SignIn;

public static partial class SignInApi
{
    private const string LinkClientRoute = "/cli/link";
    private const string EndClientRoute = "/cli/end";

    public const string LinkClientPath = ApiRoutes.PagesPrefix + LinkClientRoute;
    public const string EndClientPath = ApiRoutes.PagesPrefix + EndClientRoute;

    // Long enough to paste the text into the client; the table takes 15 minutes at most.
    public static readonly TimeSpan ClientCodeLifetime = TimeSpan.FromMinutes(5);

    private static void MapClients(RouteGroupBuilder api, PassRoutes withPass, SignInDatabase signIn, Deployment deployment, TimeProvider clock, ILogger logger)
    {
        api.MapPost(
            LinkClientRoute,
            async (HttpContext http, CancellationToken cancel) =>
            {
                const string route = "cli link";
                if (!deployment.LinksClients)
                {
                    return RefusedFor(logger, route, "this environment links no clients yet");
                }

                if (await StrictJson.ReadAsync(http.Request, SignInJson.Strict.LinkClientRequest, cancel) is not { } request ||
                    request is not ({ Kind: "cli" } or { Kind: "uploader", ReadOnly: false }) ||
                    Secret.HashOf(request.Pass) is not { } pass ||
                    Pkce.Challenge(request.Challenge) is not { } challenge ||
                    PasskeyNames.Kept(request.Name) is not { } name)
                {
                    return RefusedFor(logger, route, NotTheRoutes);
                }

                var (code, view) = (Secret.New(), Secret.New());
                var made = new CodeToMake(code.Hash, challenge, clock.GetUtcNow() + ClientCodeLifetime);
                return Answered(
                    await signIn.MakeClientCodeAsync(ApiRoutes.PermissionOf(http), pass, made, view.Hash, request.Kind, name, request.ReadOnly, cancel),
                    route, logger, _ => Results.Json(new LinkClientAnswer($"{code.Text}.{view.Text}"), SignInJson.Strict.LinkClientAnswer));
            }
        ).WithMetadata(Permissions.CliLink);

        withPass.Map(
            Permissions.CliEnd, EndClientRoute, "cli end", SignInJson.Strict.EndClientRequest,
            async (call, request, pass, cancel) =>
                request.Id == Guid.Empty
                    ? call.Refused(NotTheRoutes)
                    : call.Answered(await signIn.EndClientAsync(call.Asks, pass, request.Id, cancel), _ => Results.Json(new ClientEndedAnswer(true), SignInJson.Strict.ClientEndedAnswer)),
            badPass: NotTheRoutes
        );
    }
}

internal sealed record LinkClientRequest(string Pass, string Challenge, string Name, bool ReadOnly, string Kind = "cli");
internal sealed record LinkClientAnswer(string Paste);
internal sealed record EndClientRequest(string Pass, Guid Id) : IWithPass;
internal sealed record ClientEndedAnswer(bool Done);

// The web server sends the first two alone (TokenRequest); a linked program of either kind adds `"cli":true`.
internal sealed record RedeemRequest(string Code, string Verifier, [property: JsonPropertyName("cli")] bool Client = false);

[JsonSerializable(typeof(LinkClientRequest))]
[JsonSerializable(typeof(LinkClientAnswer))]
[JsonSerializable(typeof(EndClientRequest))]
[JsonSerializable(typeof(ClientEndedAnswer))]
[JsonSerializable(typeof(RedeemRequest))]
internal sealed partial class SignInJson;
