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
/// A customer route's mark (#970): what it accepts, and whether it has a command. It says so and
/// checks nothing: a request is checked by the marks of <see cref="ApiRoutes"/> and by the route.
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
/// Endpoints carrying <see cref="DeviceUpload"/> also accept a separate bearer-only
/// request without an origin, session or cookie. No other page route accepts that form.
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
    public sealed class DeviceUpload
    {
        public const string IdHeader = "X-Inferno-Device";

        internal static bool Accepts(HttpRequest request, string pageOrigin)
        {
            var headers = request.Headers;
            if (!headers.ContainsKey("Authorization"))
            {
                return !headers.ContainsKey(IdHeader) && IsPageWrite(request, pageOrigin);
            }

            return headers.Authorization.Count == 1 && !headers.ContainsKey("Origin") &&
                !headers.ContainsKey("Cookie") && !headers.ContainsKey(WriteHeader) &&
                !headers.ContainsKey("X-Inferno-Session") && !headers.ContainsKey("Sec-Fetch-Site");
        }
    }

    public sealed class ServerChecked
    {
        private ServerChecked() { }

        internal static ServerChecked Mark { get; } = new();
    }

    public static RouteGroupBuilder MapPagesGroup(this WebApplication app) => app.MapGroup(PagesPrefix).WithMetadata(PageChecked.Mark);

    public static RouteGroupBuilder MapServerGroup(this WebApplication app) => app.MapGroup(ServerPrefix).WithMetadata(ServerChecked.Mark);

    public static void HasCommand(this RouteHandlerBuilder route, Accepts accepts) => route.WithMetadata(new CustomerRoute(accepts));

    public static void IsBrowserOnly(this RouteHandlerBuilder route, BrowserOnly why, Accepts accepts) => route.WithMetadata(new CustomerRoute(accepts, Why: why));

    public static void HasNoCommandYet(this RouteHandlerBuilder route, int issue, Accepts accepts) => route.WithMetadata(new CustomerRoute(accepts, Issue: issue));

    // Called by the uploader alone, so there is no command to give it (#969).
    public static void IsTheUploaders(this RouteHandlerBuilder route) => route.WithMetadata(new CustomerRoute(Accepts.Uploader));

    public static void UseApiChecks(this WebApplication app, string pageOrigin) =>
        app.Use(
            async (context, next) =>
            {
                var marks = context.GetEndpoint()?.Metadata;
                if (
                    (marks?.GetMetadata<PageChecked>() is not null &&
                        !(marks.GetMetadata<DeviceUpload>() is null
                            ? IsPageWrite(context.Request, pageOrigin)
                            : DeviceUpload.Accepts(context.Request, pageOrigin)))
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

    private static bool IsPageWrite(HttpRequest request, string pageOrigin) =>
        request.Headers.Origin is [{ } origin] && string.Equals(origin, pageOrigin, StringComparison.Ordinal)
        && request.Headers[WriteHeader] is [WriteHeaderValue];
}
