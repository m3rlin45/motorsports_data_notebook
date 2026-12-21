#if DEBUG
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Net.Http.Headers;

namespace InfernoCloud.Service;

/// <summary>
/// A site's pages, served by its service itself in a run at a desk only
/// (<see cref="Deployment.Local"/>), where no Hosting is in front of it: the main site's by the
/// web server, the sign-in host's by the sign-in service. Everywhere else Hosting serves them
/// (<c>cloud/firebase.json</c>), and this is never added: it is compiled into a Debug build only,
/// so the published image serves no file at all.
/// </summary>
/// <remarks>
/// <para>
/// The folder is named by <see cref="Variable"/>; the headers and the clean addresses are read
/// from the entry of the <c>firebase.json</c> beside it whose <c>public</c> is the folder's name,
/// so that the desk's pages are given what Hosting gives them. A rule's headers are given to every
/// path its source matches, as Hosting matches it on the address asked for, a later rule's in place
/// of an earlier one's: on a file, and on what the service answers with 200, as Hosting was seen to
/// give them on staging, beside any header the service gave itself; an answer of any other status
/// is given none, as Hosting gives an error none. Three forms of source
/// are read, those the two sites use: <c>**</c> (every path), a path of its own (<c>/signed-in</c>), and
/// files by their extension (<c>**/*.@(js|css)</c>). Any other form stops the service at start,
/// rather than be left out.
/// </para>
/// <para>
/// With <c>cleanUrls</c>, as Hosting does: a page is served at its address without <c>.html</c>,
/// and its address with it is sent there (301).
/// </para>
/// </remarks>
public static class LocalPages
{
    /// <summary>The variable that names the folder of the pages (<c>cloud/web</c>, <c>cloud/signin_web</c>).</summary>
    public const string Variable = "INFERNO_PAGES";

    /// <summary>Serves the pages of <paramref name="folder"/>, ahead of anything mapped after it.</summary>
    public static void UseLocalPages(this WebApplication app, string folder)
    {
        folder = Path.GetFullPath(folder);
        var (rules, cleanUrls) = HostingEntry(folder);
        var files = new PhysicalFileProvider(folder);
        var types = new FileExtensionContentTypeProvider();

        app.Use(
            async (context, next) =>
            {
                var path = context.Request.Path.Value ?? "/";
                if (!HttpMethods.IsGet(context.Request.Method) || path.StartsWith("/api/", StringComparison.Ordinal))
                {
                    await ServiceAnswersAsync(context, next, rules, path);
                    return;
                }

                var asked = path[1..];
                if (cleanUrls && asked.EndsWith(".html", StringComparison.Ordinal) && files.GetFileInfo(asked) is { Exists: true, IsDirectory: false })
                {
                    var clean = asked[..^".html".Length];
                    context.Response.Redirect(clean == "index" ? "/" : $"/{clean}", permanent: true);
                    return;
                }

                var name = asked.Length == 0 ? "index.html"
                    : cleanUrls && !Path.HasExtension(asked) ? $"{asked}.html"
                    : asked;

                var file = files.GetFileInfo(name);
                if (!file.Exists || file.IsDirectory || !types.TryGetContentType(name, out var type))
                {
                    await ServiceAnswersAsync(context, next, rules, path);
                    return;
                }

                // A page Hosting serves never reaches the service, so the service's own mark on its
                // answers (MapPipelineRoutes) is not a page's: a page has what the rules give it.
                context.Response.Headers.Remove(HeaderNames.CacheControl);
                foreach (var (key, value) in HeadersFor(rules, path))
                {
                    context.Response.Headers[key] = value;
                }

                context.Response.ContentType = type;
                await context.Response.SendFileAsync(file, context.RequestAborted);
            }
        );
    }

    /// <summary>
    /// What the service answers, given the rules' headers where its status is 200 and it gave no
    /// header of that name itself.
    /// </summary>
    private static Task ServiceAnswersAsync(HttpContext context, RequestDelegate next, List<Rule> rules, string path)
    {
        context.Response.OnStarting(() =>
        {
            if (context.Response.StatusCode == StatusCodes.Status200OK)
            {
                foreach (var (key, value) in HeadersFor(rules, path))
                {
                    context.Response.Headers.TryAdd(key, value);
                }
            }

            return Task.CompletedTask;
        });
        return next(context);
    }

    /// <summary>The headers of the rules whose source matches the path, a later rule's in place of an earlier one's.</summary>
    private static Dictionary<string, string> HeadersFor(List<Rule> rules, string path)
    {
        var given = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules.Where(rule => rule.Matches(path)))
        {
            foreach (var (key, value) in rule.Headers)
            {
                given[key] = value;
            }
        }

        return given;
    }

    /// <summary>A header rule of Hosting's: the paths its source matches, and its headers.</summary>
    private sealed record Rule(Func<string, bool> Matches, List<(string Key, string Value)> Headers);

    /// <summary>Files by their extension, as the main site's rule names its scripts and stylesheets.</summary>
    private static readonly Regex ByExtension = new(@"^\*\*/\*\.@\(([a-z0-9]+(?:\|[a-z0-9]+)*)\)$", RegexOptions.CultureInvariant);

    /// <summary>A path of its own: no character a glob gives a meaning to.</summary>
    private static readonly Regex OnePath = new(@"^/[A-Za-z0-9._/-]*$", RegexOptions.CultureInvariant);

    /// <summary>The header rules and the clean addresses Hosting gives the site whose folder this is.</summary>
    private static (List<Rule> Rules, bool CleanUrls) HostingEntry(string folder)
    {
        var configuration = Path.Combine(Path.GetDirectoryName(folder)!, "firebase.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(configuration));
        var site = Path.GetFileName(folder);
        var entry = document
            .RootElement.GetProperty("hosting")
            .EnumerateArray()
            .Single(candidate => candidate.GetProperty("public").GetString() == site);

        var rules = new List<Rule>();
        if (entry.TryGetProperty("headers", out var given))
        {
            foreach (var rule in given.EnumerateArray())
            {
                var source = rule.GetProperty("source").GetString()!;
                var headers = rule.GetProperty("headers")
                    .EnumerateArray()
                    .Select(header => (header.GetProperty("key").GetString()!, header.GetProperty("value").GetString()!))
                    .ToList();
                rules.Add(new Rule(Matcher(source, configuration, site), headers));
            }
        }

        var cleanUrls = entry.TryGetProperty("cleanUrls", out var clean) && clean.GetBoolean();
        return (rules, cleanUrls);
    }

    /// <summary>Which paths a rule's source matches, in the three forms read.</summary>
    private static Func<string, bool> Matcher(string source, string configuration, string site)
    {
        if (source == "**")
        {
            return _ => true;
        }

        if (OnePath.IsMatch(source))
        {
            return path => string.Equals(path, source, StringComparison.Ordinal);
        }

        if (ByExtension.Match(source) is { Success: true } extensions)
        {
            var endings = extensions.Groups[1].Value.Split('|').Select(extension => $".{extension}").ToArray();
            return path => endings.Any(ending => path.EndsWith(ending, StringComparison.Ordinal));
        }

        throw new InvalidOperationException(
            $"{configuration}: the {site} site has headers for \"{source}\", a source a local run does not read (it reads \"**\", a path, and \"**/*.@(…)\")."
        );
    }
}
#endif
