using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace InfernoCloud.Service;

/// <summary>The credential forms a customer route accepts; none where nobody is signed in yet.</summary>
[Flags]
public enum Accepts
{
    None = 0,

    /// <summary>A page's session: the web app's cookie with its mark, or the sign-in host's view of that sign-in.</summary>
    Session = 1,

    /// <summary>A pass a passkey made in the page, in the request's body.</summary>
    Pass = 2,

    /// <summary>The Windows uploader's own credential (<see cref="ApiRoutes.DeviceUpload"/>).</summary>
    Uploader = 4,

    /// <summary>A linked client's token (#972), on every route with a command and no other.</summary>
    Client = 8,
}

/// <summary>Why a route is for the browser alone. The set is closed: a fifth reason is a ruling (#433).</summary>
public enum BrowserOnly
{
    /// <summary>A passkey ceremony, or the browser's sign-in hand-off.</summary>
    SignIn,

    /// <summary>It starts or uses a mailed link.</summary>
    MailedLink,

    /// <summary>The person's own account: its security, views, events and reads.</summary>
    OwnAccount,

    /// <summary>A permanent deletion that takes no key touch.</summary>
    PermanentDeletion,
}

/// <summary>
/// A customer route's mark (#970): what it accepts, and whether it has a command. It alone says where a linked client's
/// form and the uploader's are taken; anything else is checked by the marks of <see cref="ApiRoutes"/> and by the route.
/// </summary>
/// <param name="Accepts">The credential forms.</param>
/// <param name="Why">The reason of a route for the browser alone.</param>
/// <param name="Issue">The issue that will give the route a command, where it has none yet.</param>
public sealed record CustomerRoute(Accepts Accepts, BrowserOnly? Why = null, int? Issue = null);

/// <summary>
/// How a service's JSON routes are mapped and checked (#434 B2; #433, ruling 83), one way for
/// every service: the sign-in service's pages and the web app's server calling it, and the web
/// app's own pages calling the web server.
/// </summary>
/// <remarks>
/// <para>
/// Every route is a POST mapped through a group that marks it, and nothing is mapped outside the
/// groups. A page's route (<see cref="PageChecked"/>, under <see cref="PagesPrefix"/>): the
/// request's <c>Origin</c> must be exactly the service's own page origin, and it must carry
/// <see cref="WriteHeader"/>: <see cref="WriteHeaderValue"/>, which a page of another origin cannot
/// send without the browser asking the service first, and no service answers that question. A
/// server's route (<see cref="ServerChecked"/>, under <see cref="ServerPrefix"/>): the request
/// carries no <c>Origin</c> at all, which a browser's POST always does, so that no page of any
/// origin, ours included, reaches it. Either is refused with 403, <c>{"error":"forbidden"}</c>.
/// </para>
/// <para>
/// Endpoints whose mark takes <see cref="Accepts.Uploader"/> also accept the uploader's bearer-only
/// request without an origin, session or cookie, and those with a command a linked client's, which
/// is the same without <see cref="DeviceUpload.IdHeader"/>. No other page route accepts either form.
/// The check belongs to the route, not to a path: it runs on every request whose route carries a
/// mark, after routing has chosen the route (so whatever the letter case of the path that reached
/// it) and before the route's handler binds or reads anything. A request that reaches no route is
/// the framework's 404 or 405.
/// </para>
/// </remarks>
public static class ApiRoutes
{
    public const string WriteHeader = "X-Inferno";

    public const string WriteHeaderValue = "1";

    public const string PagesPrefix = "/api";

    public const string ServerPrefix = "/server";

    public const string TokenRoute = "/token";

    public const string RevokeRoute = "/revoke";

    public const string TokenPath = ServerPrefix + TokenRoute;

    public const string RevokePath = ServerPrefix + RevokeRoute;

    public sealed class PageChecked
    {
        private PageChecked() { }

        internal static PageChecked Mark { get; } = new();
    }

    // Only the upload endpoints may accept a non-browser device credential. Never allow a
    // bearer request to fall back to a browser session, or a browser to reach the device path.
    public static class DeviceUpload
    {
        public const string IdHeader = "X-Inferno-Device";
    }

    // The hash of the request's bearer; null where it has none, or one that is no token of ours.
    public static byte[]? BearerHash(HttpRequest request) =>
        request.Headers.Authorization is [{ } bearer] && bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? Secret.HashOf(bearer[7..])
            : null;

    // The hash of a linked client's token, or null for a page's request: any on a route whose mark admits no client,
    // where a page's bearer is passed over. One that is no token is empty, which no row's hash is, so it never reads as a page's.
    public static byte[]? ClientHash(HttpRequest request) =>
        Takes(request.HttpContext.GetEndpoint()?.Metadata, Accepts.Client) && request.Headers.ContainsKey("Authorization") ? BearerHash(request) ?? [] : null;

    private static bool Takes(EndpointMetadataCollection? marks, Accepts form) => marks?.GetMetadata<CustomerRoute>()?.Accepts.HasFlag(form) == true;

    public sealed class ServerChecked
    {
        private ServerChecked() { }

        internal static ServerChecked Mark { get; } = new();
    }

    public static RouteGroupBuilder MapPagesGroup(this WebApplication app) => app.MapGroup(PagesPrefix).WithMetadata(PageChecked.Mark);

    public static RouteGroupBuilder MapServerGroup(this WebApplication app) => app.MapGroup(ServerPrefix).WithMetadata(ServerChecked.Mark);

    public static void HasCommand(this RouteHandlerBuilder route, Accepts accepts) => route.WithMetadata(new CustomerRoute(accepts | Accepts.Client));

    public static void IsBrowserOnly(this RouteHandlerBuilder route, BrowserOnly why, Accepts accepts) => route.WithMetadata(new CustomerRoute(accepts, Why: why));

    public static void HasNoCommandYet(this RouteHandlerBuilder route, int issue, Accepts accepts) => route.WithMetadata(new CustomerRoute(accepts, Issue: issue));

    // Called by the uploader alone, so there is no command to give it (#969).
    public static void IsTheUploaders(this RouteHandlerBuilder route) => route.WithMetadata(new CustomerRoute(Accepts.Uploader));

    public static void UseApiChecks(this WebApplication app, string pageOrigin, bool linksClients = false) =>
        app.Use(
            async (context, next) =>
            {
                var marks = context.GetEndpoint()?.Metadata;
                if (
                    (marks?.GetMetadata<PageChecked>() is not null && !Admits(marks, context.Request, pageOrigin, linksClients))
                    || (marks?.GetMetadata<ServerChecked>() is not null && context.Request.Headers.Origin.Count != 0)
                )
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(Refusal.Forbidden, ApiJson.Strict.Refusal);
                    return;
                }

                await next(context);
            }
        );

    private static bool Admits(EndpointMetadataCollection marks, HttpRequest request, string pageOrigin, bool linksClients)
    {
        var uploader = Takes(marks, Accepts.Uploader);
        var client = Takes(marks, Accepts.Client);
        var headers = request.Headers;
        if (!uploader && !client || !headers.ContainsKey("Authorization"))
        {
            return !(uploader && headers.ContainsKey(DeviceUpload.IdHeader)) && IsPageWrite(request, pageOrigin);
        }

        // The uploader names its grant beside its bearer, but on the route that is its alone; a client never does.
        return (client && !headers.ContainsKey(DeviceUpload.IdHeader) ? linksClients : uploader) &&
            headers.Authorization.Count == 1 && !headers.ContainsKey("Origin") &&
            !headers.ContainsKey("Cookie") && !headers.ContainsKey(WriteHeader) &&
            !headers.ContainsKey("X-Inferno-Session") && !headers.ContainsKey("Sec-Fetch-Site");
    }

    private static bool IsPageWrite(HttpRequest request, string pageOrigin) =>
        request.Headers.Origin is [{ } origin] && string.Equals(origin, pageOrigin, StringComparison.Ordinal)
        && request.Headers[WriteHeader] is [WriteHeaderValue];
}
