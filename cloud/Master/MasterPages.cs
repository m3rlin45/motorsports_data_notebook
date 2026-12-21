using System.Reflection;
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
