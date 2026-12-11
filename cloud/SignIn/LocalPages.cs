#if DEBUG
using System.Text.Json;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace InfernoCloud.SignIn;

/// <summary>
/// The sign-in host's pages, served by the service itself in a run at a desk only
/// (<see cref="Service.Deployment.Local"/>), where no Hosting is in front of it. Everywhere else
/// Hosting serves them (<c>cloud/firebase.json</c>), and this is never added: it is compiled into
/// a Debug build only, so the published image serves no file at all.
/// </summary>
/// <remarks>
/// The folder is named by <see cref="Variable"/>; the headers and the clean addresses are read
/// from the sign-in site's entry of the <c>firebase.json</c> beside it, so that the desk's pages
/// are given what Hosting gives them. Only what that entry uses is read: headers for every path
/// (<c>"source": "**"</c>) and <c>cleanUrls</c>; headers for any other path stop the service at
/// start, rather than be left out.
/// </remarks>
public static class LocalPages
{
    /// <summary>The variable that names the folder of the pages (<c>cloud/signin_web</c>).</summary>
    public const string Variable = "INFERNO_SIGNIN_WEB";

    internal static void UseLocalPages(this WebApplication app, string folder)
    {
        folder = Path.GetFullPath(folder);
        var (headers, cleanUrls) = HostingEntry(folder);
        var files = new PhysicalFileProvider(folder);
        var types = new FileExtensionContentTypeProvider();

        app.Use(
            async (context, next) =>
            {
                var path = context.Request.Path.Value ?? "/";
                if (!HttpMethods.IsGet(context.Request.Method) || path.StartsWith("/api/", StringComparison.Ordinal))
                {
                    await next(context);
                    return;
                }

                var name = path == "/" ? "index.html" : path[1..];
                if (cleanUrls && !Path.HasExtension(name))
                {
                    name += ".html";
                }

                var file = files.GetFileInfo(name);
                if (!file.Exists || file.IsDirectory || !types.TryGetContentType(name, out var type))
                {
                    await next(context);
                    return;
                }

                foreach (var (key, value) in headers)
                {
                    context.Response.Headers[key] = value;
                }

                context.Response.ContentType = type;
                await context.Response.SendFileAsync(file, context.RequestAborted);
            }
        );
    }

    /// <summary>The headers and the clean addresses Hosting gives the site whose folder this is.</summary>
    private static (List<(string Key, string Value)> Headers, bool CleanUrls) HostingEntry(string folder)
    {
        var configuration = Path.Combine(Path.GetDirectoryName(folder)!, "firebase.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(configuration));
        var site = Path.GetFileName(folder);
        var entry = document
            .RootElement.GetProperty("hosting")
            .EnumerateArray()
            .Single(candidate => candidate.GetProperty("public").GetString() == site);

        var headers = new List<(string, string)>();
        if (entry.TryGetProperty("headers", out var rules))
        {
            foreach (var rule in rules.EnumerateArray())
            {
                if (rule.GetProperty("source").GetString() != "**")
                {
                    throw new InvalidOperationException(
                        $"{configuration}: the {site} site has headers for a path other than \"**\", which a local run does not read."
                    );
                }

                foreach (var header in rule.GetProperty("headers").EnumerateArray())
                {
                    headers.Add((header.GetProperty("key").GetString()!, header.GetProperty("value").GetString()!));
                }
            }
        }

        var cleanUrls = entry.TryGetProperty("cleanUrls", out var clean) && clean.GetBoolean();
        return (headers, cleanUrls);
    }
}
#endif
