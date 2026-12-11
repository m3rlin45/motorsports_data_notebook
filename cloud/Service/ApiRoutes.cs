using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace InfernoCloud.Service;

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
/// The check belongs to the route, not to a path: it runs on every request whose route carries a
/// mark, after routing has chosen the route (so whatever the letter case of the path that reached
/// it) and before the route's handler binds or reads anything. A request that reaches no route is
/// the framework's 404 or 405.
/// </para>
/// </remarks>
public static class ApiRoutes
{
    /// <summary>The header every write of a page carries.</summary>
    public const string WriteHeader = "X-Inferno";

    /// <summary>Its one value.</summary>
    public const string WriteHeaderValue = "1";

    /// <summary>The prefix of every route a page calls: its group's.</summary>
    public const string PagesPrefix = "/api";

    /// <summary>The prefix of every route another service of ours calls: its group's.</summary>
    public const string ServerPrefix = "/server";

    /// <summary>The sign-in service's route the web app's server redeems a code at, for a sign-in's token, within its group.</summary>
    public const string TokenRoute = "/token";

    /// <summary>The sign-in service's route the web app's server ends a sign-in at, within its group.</summary>
    public const string RevokeRoute = "/revoke";

    /// <summary>The token route's path.</summary>
    public const string TokenPath = ServerPrefix + TokenRoute;

    /// <summary>The revocation route's path.</summary>
    public const string RevokePath = ServerPrefix + RevokeRoute;

    /// <summary>The mark of a page's route, which the page check holds; the pages' group gives it to every route of it.</summary>
    public sealed class PageChecked
    {
        private PageChecked() { }

        internal static PageChecked Mark { get; } = new();
    }

    /// <summary>The mark of a route another service of ours calls, which the server check holds; the server's group gives it to every route of it.</summary>
    public sealed class ServerChecked
    {
        private ServerChecked() { }

        internal static ServerChecked Mark { get; } = new();
    }

    /// <summary>The group every route of the pages is mapped through.</summary>
    public static RouteGroupBuilder MapPagesGroup(this WebApplication app) => app.MapGroup(PagesPrefix).WithMetadata(PageChecked.Mark);

    /// <summary>The group every route another service of ours calls is mapped through.</summary>
    public static RouteGroupBuilder MapServerGroup(this WebApplication app) => app.MapGroup(ServerPrefix).WithMetadata(ServerChecked.Mark);

    /// <summary>
    /// The checks, on the route routing chose: a middleware after routing and before the route's
    /// handler, so that nothing of the request is bound or read before them. Add it before any
    /// route of the two groups is mapped.
    /// </summary>
    /// <param name="app">The service's application.</param>
    /// <param name="pageOrigin">
    /// The origin of the service's own pages, from the compiled table: the sign-in host's for the
    /// sign-in service, the web app's for the web server.
    /// </param>
    public static void UseApiChecks(this WebApplication app, string pageOrigin) =>
        app.Use(
            async (context, next) =>
            {
                var marks = context.GetEndpoint()?.Metadata;
                if (
                    (marks?.GetMetadata<PageChecked>() is not null && !IsPageWrite(context.Request, pageOrigin))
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

    /// <summary>Whether a request is a write of the service's own pages.</summary>
    private static bool IsPageWrite(HttpRequest request, string pageOrigin) =>
        request.Headers.Origin is [{ } origin] && string.Equals(origin, pageOrigin, StringComparison.Ordinal)
        && request.Headers[WriteHeader] is [WriteHeaderValue];
}
