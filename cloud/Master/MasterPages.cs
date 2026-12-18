using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace InfernoCloud.Master;

/// <summary>
/// The master tool's pages, served by the program itself in a Release build: it has no Hosting
/// site in front of it, and <c>LocalPages</c> is a Debug build's only. Each page is a file of
/// <c>pages/</c> compiled into the program and answered at one path of its own; nothing is read
/// from a folder or from the request, so no path reaches anything but the table here.
/// </summary>
/// <remarks>
/// Every page has the sign-in host's headers (<c>cloud/firebase.json</c>): the same content
/// policy, no referrer, no sniffing; <c>no-store</c> is every answer's (<c>MapPipelineRoutes</c>).
/// </remarks>
public static class MasterPages
{
    /// <summary>The content policy of every page: the sign-in host's, word for word.</summary>
    public const string ContentPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self'; worker-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    /// <summary>The pages: the path each is answered at, its file in <c>pages/</c>, and its type.</summary>
    public static IReadOnlyList<(string Path, string File, string Type)> Table { get; } =
    [
        ("/", "index.html", "text/html; charset=utf-8"),
        ("/master.js", "master.js", "text/javascript; charset=utf-8"),
        ("/master.css", "master.css", "text/css; charset=utf-8"),
    ];

    /// <summary>Adds <c>GET</c> of each page. Call it after <c>MapPipelineRoutes</c>.</summary>
    public static WebApplication MapMasterPages(this WebApplication app)
    {
        foreach (var (path, name, type) in Table)
        {
            var body = Read(name);
            app.MapGet(
                path,
                (HttpContext context) =>
                {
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

    /// <summary>A page's bytes, from the program; a page the table names and the build left out stops the service at start.</summary>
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
