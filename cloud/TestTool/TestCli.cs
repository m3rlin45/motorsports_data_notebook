using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Inferno.Client;
using InfernoCloud.Cli;

namespace InfernoCloud.TestTool;

/// <summary>inferno as a test user runs it, on a computer of its own: its real commands, and in the person's place the link page's requests with a fresh key touch.</summary>
public sealed partial class TestCli(Services services, TestUser user, string folder, bool readOnly = false)
{
    private static readonly HashSet<string> Words = [.. CommandLine.Commands.SelectMany(command => command.Name)];

    private readonly StringBuilder said = new();
    private readonly Hosts hosts = services.Site == Site.Local ? Hosts.Local : Hosts.Staging;

    public TokenStore Store { get; } = new(folder, services.Site == Site.Local ? Hosts.Local : Hosts.Staging);

    /// <summary>All that the commands wrote, to standard output and to standard error.</summary>
    public string Said => said.ToString();

    /// <summary>What a command wrote to standard output, once it ended as expected.</summary>
    public async Task<string> RunAsync(Exit expected, params string[] args)
    {
        using var output = new MemoryStream();
        await using var error = new StringWriter();
        var exit = await new CommandLine(hosts, services.Handler, Store, () => ApproveAsync(error.ToString()), output, error).RunAsync(args);
        var written = Encoding.UTF8.GetString(output.ToArray());
        said.Append(written).Append(error);
        return exit == (int)expected ? written : throw new Failure($"inferno {string.Join(' ', args.TakeWhile(Words.Contains))} ended as {(Exit)exit}, not {expected}");
    }

    public async Task<JsonElement> ReadAsync(params string[] args) => JsonElement.Parse(await RunAsync(Exit.Done, [.. args, "--json"]));

    private async Task<string?> ApproveAsync(string printed)
    {
        var link = Address().Match(printed);
        var name = Uri.UnescapeDataString(link.Groups[2].Value);
        var request = new { pass = (await services.SignInAsync(user)).Pass, challenge = link.Groups[1].Value, name, readOnly };
        return (await services.PostAsync(services.Site.SignIn, "/api/cli/link", request)).GetProperty("paste").GetString();
    }

    [GeneratedRegex(@"/link#challenge=([^&\s]+)&name=(\S+)")]
    private static partial Regex Address();
}
