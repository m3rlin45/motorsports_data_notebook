using System.Text.Json;
using System.Text.RegularExpressions;
using InfernoCloud.Client;

namespace InfernoCloud.TestTool;

/// <summary>
/// A real browser's visit to staging: a headless Chrome with a virtual authenticator, driven over its
/// DevTools protocol by <c>browser.mjs</c> under Node. The link and the file's name go to the script
/// on its standard input, for a command line can be read by others.
/// </summary>
public sealed partial class Browser(string node)
{
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    private static readonly string Script = Path.Combine(AppContext.BaseDirectory, "browser.mjs");

    // The places the script names. Anything else it says is not repeated.
    private static readonly string[] Stages = ["starting Chrome", "opening the invitation", "making the passkey", "signing in to the web app", "uploading the file"];

    /// <summary>Enrols by the invitation's link and signs in to the web app, and there uploads a file of the name given, if any.</summary>
    public async Task<BrowserVisit> VisitAsync(Hidden link, string? file, CancellationToken cancel)
    {
        var (_, said) = await Subprocess.RunAsync(node, [Script], JsonSerializer.Serialize(new BrowserErrand(link, file), ToolJson.Default.BrowserErrand), Longest, cancel);
        try
        {
            if (JsonSerializer.Deserialize(said, ToolJson.Default.BrowserSaid) is { } end)
            {
                var stopped = Stages.Contains(end.Stage) ? end.Stage : "an unknown place";
                return new BrowserVisit(
                    end.SignedIn,
                    end.Uploaded,
                    end.Refused is { } refused && RefusedCall().IsMatch(refused) ? $"{stopped}, after {refused}" : stopped
                );
            }
        }
        catch (JsonException)
        {
            // Said below.
        }

        throw new ToolFailure("The browser's script ended with no answer.");
    }

    [GeneratedRegex("^(/api/[a-z/-]{1,60}|storage) ([0-9]{3}|blocked by CORS|unanswered)$")]
    private static partial Regex RefusedCall();
}

/// <param name="Stage">What the browser was doing last, with the last call that was refused: where it stopped, if it did.</param>
public sealed record BrowserVisit(bool SignedIn, bool Uploaded, string Stage);

internal sealed record BrowserErrand(Hidden Link, string? File);

internal sealed record BrowserSaid(string Stage, bool SignedIn, bool Uploaded, string? Refused);
