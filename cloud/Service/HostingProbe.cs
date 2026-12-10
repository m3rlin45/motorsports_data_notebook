using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Service;

/// <summary>
/// TEMPORARY (#434, slice 4, stage 1): remove it, and its call in <c>/version</c>, in the stage of
/// slice 4 that reads the session cookie for real. It measures, in staging only, what Firebase
/// Hosting passes on to a service: which forwarding headers arrive, and what is left when a
/// browser sends two <c>__session</c> cookies (Hosting passes on only the cookie of that name). It
/// adds nothing to an answer; it writes one line to the service's log, which stays in the project.
/// </summary>
/// <remarks>
/// The line holds the values of <c>Host</c> and of the five headers in <see cref="Named"/> only;
/// of every other header its name; of cookies, counts, and of each <c>__session</c> the length of
/// its value and where it stood. Never a cookie's value.
/// </remarks>
public static class HostingProbe
{
    /// <summary>The log category the line is written under.</summary>
    public const string Category = "InfernoCloud.HostingProbe";

    private const string Session = "__session";

    /// <summary>The headers whose values the line holds, if they arrived.</summary>
    private static readonly string[] Named = ["X-Forwarded-Host", "X-Forwarded-Proto", "Forwarded", "Origin", "Referer"];

    /// <summary>
    /// Writes the line for <paramref name="context"/>'s request where the service runs in staging,
    /// and does nothing anywhere else (production, or no environment told).
    /// </summary>
    public static void Write(HttpContext context)
    {
        if (context.RequestServices.GetService<Deployment>() != Deployment.Staging)
        {
            return;
        }

        context
            .RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger(Category)
            .LogInformation("hosting probe (temporary, #434 slice 4): {Probe}", Describe(context.Request));
    }

    /// <summary>The line's text for <paramref name="request"/>, as <see cref="Write"/> logs it.</summary>
    /// <remarks>
    /// A cookie's position is its place, from 1, among every name=value pair of the raw
    /// <c>Cookie</c> header lines taken in the order they arrived, with the line it was in.
    /// </remarks>
    public static string Describe(HttpRequest request)
    {
        var line = new StringBuilder();
        line.Append("host=").Append(Quoted(request.Host.Value ?? ""));
        foreach (var name in Named)
        {
            if (request.Headers.TryGetValue(name, out var values))
            {
                line.Append(' ').Append(name.ToLowerInvariant()).Append('=');
                line.AppendJoin(',', values.Select(value => Quoted(value ?? "")));
            }
        }

        var names = request.Headers.Keys.Select(name => name.ToLowerInvariant()).Order(StringComparer.Ordinal);
        line.Append(" headers=[").AppendJoin(',', names).Append(']');

        // The raw header, split as plainly as can be: every `;`-separated pair of every line.
        var cookieLines = request.Headers.Cookie;
        var raw = cookieLines
            .SelectMany(
                (text, index) =>
                    (text ?? "")
                        .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                        .Select(pair => (Line: index + 1, Pair: pair))
            )
            .Select(
                (cookie, index) =>
                    (
                        Position: index + 1,
                        cookie.Line,
                        Name: cookie.Pair.Split('=', 2)[0].Trim(),
                        Value: cookie.Pair.Contains('=') ? cookie.Pair.Split('=', 2)[1].Trim() : ""
                    )
            )
            .ToList();
        var rawSessions = raw.Where(cookie => cookie.Name == Session).ToList();

        line.Append(" cookie-lines=").Append(cookieLines.Count);

        // As ASP.NET Core sees them: a collection keyed by name, so one __session at most.
        line.Append(" aspnet: cookies=").Append(request.Cookies.Count);
        // The name matched exactly, for the count and the length alike, whatever case the
        // collection's own lookup ignores.
        var keptName = request.Cookies.Keys.FirstOrDefault(name => name == Session);
        line.Append(" __session=").Append(keptName is null ? 0 : 1);
        if (keptName is not null && request.Cookies[keptName] is { } kept)
        {
            var same = rawSessions
                .Where(cookie => cookie.Value == kept || Uri.UnescapeDataString(cookie.Value) == kept)
                .Select(cookie => $"#{cookie.Position}")
                .ToList();
            line.Append(" (length ").Append(kept.Length);
            line.Append(", same as raw ").Append(same.Count > 0 ? string.Join(',', same) : "none").Append(')');
        }

        line.Append(" raw: cookies=").Append(raw.Count);
        line.Append(" __session=").Append(rawSessions.Count);
        if (rawSessions.Count > 0)
        {
            line.Append(" [")
                .AppendJoin(
                    ", ",
                    rawSessions.Select(cookie => $"#{cookie.Position} in line {cookie.Line} length {cookie.Value.Length}")
                )
                .Append(']');
        }

        return line.ToString();
    }

    private static string Quoted(string value) =>
        $"\"{JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"";
}
