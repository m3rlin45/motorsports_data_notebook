using System.Reflection;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InfernoCloud.Master;

public static class MasterPages
{
    public const string ContentPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; worker-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    public static IReadOnlyList<(string Path, string File, string Type)> Table { get; } =
    [
        ("/", "index.html", "text/html; charset=utf-8"),
        ("/master.js", "master.js", "text/javascript; charset=utf-8"),
        ("/master.css", "master.css", "text/css; charset=utf-8"),
    ];

    // Marks a request that was already forwarded, which is always given the page: were Google ever to hand the service
    // another Host than the browser's, the console would still open and not redirect without end.
    private const string Forwarded = "forwarded";

    public static WebApplication MapMasterPages(this WebApplication app, Deployment? deployment)
    {
        foreach (var (path, name, type) in Table)
        {
            var body = Read(name);
            app.MapGet(
                path,
                (HttpContext context) =>
                {
                    if (path == "/" && deployment is not null && IsAtAnotherAddress(context.Request, deployment))
                    {
                        return Results.Redirect($"{deployment.MasterOrigin}/?{Forwarded}");
                    }

                    var headers = context.Response.Headers;
                    headers.ContentSecurityPolicy = ContentPolicy;
                    headers["Referrer-Policy"] = "no-referrer";
                    headers.XContentTypeOptions = "nosniff";
                    return Results.Bytes(body, type);
                }
            );
        }

        return app;
    }

    // Cloud Run gives the service more than one run.app address, and the API takes requests only from a page of
    // MasterOrigin. The Host decides only whether to forward, never where to.
    private static bool IsAtAnotherAddress(HttpRequest request, Deployment deployment) =>
        request.Host.Host.EndsWith(".run.app", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(request.Host.Host, new Uri(deployment.MasterOrigin).Host, StringComparison.OrdinalIgnoreCase)
        && !request.Query.ContainsKey(Forwarded);

    private static byte[] Read(string name)
    {
        using var stream =
            Assembly.GetExecutingAssembly().GetManifestResourceStream($"pages/{name}")
            ?? throw new InvalidOperationException($"The master tool's page {name} is not in the program.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
