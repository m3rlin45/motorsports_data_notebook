using System.Text;
using Inferno.Client;

namespace InfernoCloud.Cli;

internal static class Program
{
    private static readonly Hosts Built =
#if INFERNO_LOCAL
        Hosts.Local;
#else
        Hosts.Staging;
#endif

    public static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            using var handler = ServiceClient.CreateHandler();
            await using var output = Console.OpenStandardOutput();
            return await new CommandLine(Built, handler, new TokenStore(TokenStore.UserFolder, Built), PasteAsync, output, Console.Error).RunAsync(args);
        }
        catch (Exception failed)
        {
            // Its message could hold a credential.
            Console.Error.WriteLine($"inferno: failed unexpectedly ({failed.GetType().Name})");
            return (int)Exit.Unavailable;
        }
    }

    // A script's standard input, or a prompt that does not echo what is pasted.
    private static async Task<string?> PasteAsync()
    {
        if (Console.IsInputRedirected)
        {
            return await Console.In.ReadLineAsync();
        }

        var pasted = new StringBuilder();
        while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
        {
            pasted.Append(key.KeyChar);
        }

        return pasted.ToString();
    }
}
