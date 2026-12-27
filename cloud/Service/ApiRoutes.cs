using InfernoCloud.Data;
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
/// A customer route carries its <see cref="Permission"/>. One that <see cref="Kinds.Device"/> may ask also accepts the
/// older uploader's bearer-only request without an origin, session or cookie, and one that <see cref="Kinds.Cli"/> may a linked
/// program's, the same without <see cref="DeviceUpload.IdHeader"/>. No other page route accepts either form.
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

    public static Permission PermissionOf(HttpContext http) => http.GetEndpoint()!.Metadata.GetRequiredMetadata<Permission>();

    // The hash of a linked client's token, or null for a page's request: any on a route no client may ask,
    // where a page's bearer is passed over. One that is no token is empty, which no row's hash is, so it never reads as a page's.
    public static byte[]? ClientHash(HttpRequest request) =>
        PermissionOf(request.HttpContext).Kinds.HasFlag(Kinds.Cli) && request.Headers.ContainsKey("Authorization") ? BearerHash(request) ?? [] : null;

    public sealed class ServerChecked
    {
        private ServerChecked() { }

        internal static ServerChecked Mark { get; } = new();
    }

    public static RouteGroupBuilder MapPagesGroup(this WebApplication app) => app.MapGroup(PagesPrefix).WithMetadata(PageChecked.Mark);

    public static RouteGroupBuilder MapServerGroup(this WebApplication app) => app.MapGroup(ServerPrefix).WithMetadata(ServerChecked.Mark);

    public static void UseApiChecks(this WebApplication app, string pageOrigin, bool linksClients = false) =>
        app.Use(
            async (context, next) =>
            {
                var marks = context.GetEndpoint()?.Metadata;
                if (
                    (marks?.GetMetadata<PageChecked>() is not null && !Admits(marks.GetMetadata<Permission>()?.Kinds ?? Kinds.Browser, context.Request, pageOrigin, linksClients))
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

    private static bool Admits(Kinds kinds, HttpRequest request, string pageOrigin, bool linksClients)
    {
        var device = kinds.HasFlag(Kinds.Device);
        var client = kinds.HasFlag(Kinds.Cli);
        var headers = request.Headers;
        if (!device && !client || !headers.ContainsKey("Authorization"))
        {
            return !(device && headers.ContainsKey(DeviceUpload.IdHeader)) && IsPageWrite(request, pageOrigin);
        }

        // The older uploader names its grant beside its bearer, but on the route that is its alone; a linked program never does.
        return (client && !headers.ContainsKey(DeviceUpload.IdHeader) ? linksClients : device) &&
            headers.Authorization.Count == 1 && !headers.ContainsKey("Origin") &&
            !headers.ContainsKey("Cookie") && !headers.ContainsKey(WriteHeader) &&
            !headers.ContainsKey("X-Inferno-Session") && !headers.ContainsKey("Sec-Fetch-Site");
    }

    private static bool IsPageWrite(HttpRequest request, string pageOrigin) =>
        request.Headers.Origin is [{ } origin] && string.Equals(origin, pageOrigin, StringComparison.Ordinal)
        && request.Headers[WriteHeader] is [WriteHeaderValue];
}
