using System.Text;
using System.Text.Json;
using Inferno.Client;
using InfernoCloud.Cli;

namespace InfernoCloud.TestTool;

/// <summary>inferno as a test user runs it, on a computer of its own: its real commands, and the test tool in the link page's place.</summary>
public sealed class TestCli(Services services, TestUser user, string folder, bool readOnly = false)
{
    private static readonly HashSet<string> Words = [.. CommandLine.Commands.SelectMany(command => command.Name)];

    private readonly StringBuilder said = new();

    public TokenStore Store { get; } = new(folder, services.Hosts);

    /// <summary>All that the commands wrote, to standard output and to standard error.</summary>
    public string Said => said.ToString();

    /// <summary>What a command wrote to standard output, once it ended as expected.</summary>
    public async Task<string> RunAsync(Exit expected, params string[] args)
    {
        using var output = new MemoryStream();
        await using var error = new StringWriter();
        var exit = await new CommandLine(services.Hosts, services.Handler, Store, async () => await services.ApproveAsync(user, error.ToString(), readOnly), output, error).RunAsync(args);
        var written = Encoding.UTF8.GetString(output.ToArray());
        said.Append(written).Append(error);
        return exit == (int)expected ? written : throw new Failure($"inferno {string.Join(' ', args.TakeWhile(Words.Contains))} ended as {(Exit)exit}, not {expected}");
    }

    public async Task<JsonElement> ReadAsync(params string[] args) => JsonElement.Parse(await RunAsync(Exit.Done, [.. args, "--json"]));
}
