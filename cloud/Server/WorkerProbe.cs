using System.Globalization;
using Microsoft.Net.Http.Headers;

namespace InfernoCloud.Server;

/// <summary>
/// TEMPORARY (worker probe): one GET route of the web server in staging with its database alone,
/// which answers what a service worker's script could come with, so that one reading through
/// Hosting shows two things the rule of <c>firebase.json</c> rests on (infra/README.md, "No service
/// worker"): whether Hosting's <c>Service-Worker-Allowed</c> replaces, precedes, follows or loses to
/// one the service sends itself, and which 2xx statuses Hosting gives its rules to. It answers a
/// fixed short text with the status its path names, from a closed list, and a
/// <c>Service-Worker-Allowed</c> of its own that allows nothing of ours. It reads nothing of the
/// request, touches no database and no cookie. It is taken out, with the tests that name it, once
/// it has been read.
/// </summary>
public static class WorkerProbe
{
    /// <summary>TEMPORARY (worker probe): the route's one pattern.</summary>
    public const string Pattern = "/worker-probe/{status}";

    /// <summary>TEMPORARY (worker probe): the statuses it answers with; any other is a 404.</summary>
    public static readonly int[] Statuses = [200, 201, 203, 206];

    /// <summary>TEMPORARY (worker probe): the service's own value, a path no page of ours is under.</summary>
    public const string ServiceSays = "/web-server-says/";

    /// <summary>TEMPORARY (worker probe): the fixed text it answers.</summary>
    public const string Text = "worker probe";

    /// <summary>TEMPORARY (worker probe): maps the route, which the caller does in staging with its database alone.</summary>
    internal static void MapWorkerProbe(this WebApplication app) =>
        app.MapGet(
            Pattern,
            (HttpContext http, string status) =>
            {
                // Exactly one of the list's numbers as written: no sign, no leading zero, no other.
                var code = Statuses.FirstOrDefault(each => each.ToString(CultureInfo.InvariantCulture) == status);
                if (code == 0)
                {
                    return Results.NotFound();
                }

                http.Response.Headers["Service-Worker-Allowed"] = ServiceSays;
                if (code == StatusCodes.Status206PartialContent)
                {
                    http.Response.Headers[HeaderNames.ContentRange] = $"bytes 0-{Text.Length - 1}/{Text.Length}";
                }

                return Results.Text(Text, "text/plain", statusCode: code);
            }
        );
}
