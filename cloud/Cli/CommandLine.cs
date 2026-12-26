using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InfernoCloud.Cli;

/// <summary>A command: how it is written, what it is for, what it does, and the customer routes it calls, which it reads from here.</summary>
public sealed record Command(string Usage, string About, Func<CommandLine, Command, Dictionary<string, string>, Task<byte[]>> AnswerAsync, params string[] Routes)
{
    public string[] Name { get; } = [.. Usage.Split(' ').TakeWhile(word => char.IsLower(word[0]))];
}

/// <summary>inferno's commands (#974), run by the program, by the tests and by the acceptance run alike.</summary>
/// <param name="paste">Reads the text the person copies from the link page.</param>
public sealed class CommandLine(Hosts hosts, HttpMessageHandler handler, TokenStore store, Func<Task<string?>> paste, Stream output, TextWriter error)
{
    private const string Argument = "";

    private static readonly JsonSerializerOptions AnswersActedOn = new(JsonSerializerDefaults.Web);

    private readonly ServiceClient client = new(hosts, handler);

    // The parity test holds these routes to the services' marks (cloud/Tests/CustomerRoutesTests.cs).
    public static IReadOnlyList<Command> Commands { get; } =
    [
        new("link [--name NAME]", "Link this computer to one of your teams", (line, _, given) => line.LinkAsync(given)),
        new("unlink", "End this computer's link", (line, _, _) => line.UnlinkAsync()),
        new("whoami", "Show the team, the person and the role of the link", Sends((_, _) => new { }), "/api/session/read"),
        new("files list [--deleted] [--before ID]", "List files, newest first; --before takes the answer's next", Sends((given, _) => new { before = Before(given), deleted = given.ContainsKey("--deleted") }), "/api/files/list"),
        new("files delete ID", "Delete a file, which can be restored for 14 days", Sends((given, _) => new { id = Id(given[Argument]) }), "/api/files/delete"),
        new("files restore ID", "Restore a deleted file", Sends((given, _) => new { id = Id(given[Argument]) }), "/api/files/restore"),
        new("files retry ID", "Try a failed import again", Sends((given, _) => new { id = Id(given[Argument]) }), "/api/files/retry"),
        new("upload FILE", "Upload an .xrk or .xrz file; run it again to resume", (line, command, given) => line.UploadAsync(command, given[Argument]), "/api/upload/init", "/api/upload/commit"),
        new("team", "Show the team's members and invitations", Sends((_, linked) => new { view = linked.View, binding = Binding(linked) }), "/api/view/team"),
        new("audit [--before ID]", "Show the team's audit log; --before takes the last entry's id", Sends((given, linked) => new { view = linked.View, binding = Binding(linked), before = Before(given) }), "/api/view/audit"),
        new("uploaders", "Show the team's uploaders", Sends((_, linked) => new { view = linked.View, binding = Binding(linked) }), "/api/view/devices"),
    ];

    public async Task<int> RunAsync(params string[] args)
    {
        await using var text = new StreamWriter(output, leaveOpen: true);
        try
        {
            if (args is [] or ["--help"])
            {
                text.WriteLine("inferno COMMAND [--json]\n\n" + string.Join('\n', Commands.Select(each => $"  {each.Usage,-38}{each.About}")));
                text.WriteLine("\n--json prints the service's answer as it was sent.\nExit codes: 0 done, 1 refused, 2 usage or a file of this computer, 3 signed out, 4 unavailable.");
                return (int)(args is [] ? Exit.Usage : Exit.Done);
            }

            string[] words = [.. args.Where(word => word != "--json")];
            var command = Commands.FirstOrDefault(each => words.Take(each.Name.Length).SequenceEqual(each.Name))
                ?? throw new Failed(Exit.Usage, "no such command. See inferno --help");
            var answer = await command.AnswerAsync(this, command, Given(command, words[command.Name.Length..]));
            if (words.Length < args.Length)
            {
                await output.WriteAsync(answer);
            }
            else if (JsonElement.Parse(answer) is var said && said.ValueKind == JsonValueKind.Object && !said.EnumerateObject().Any())
            {
                text.WriteLine("done");
            }
            else
            {
                Printer.Print(text, said);
            }

            return (int)Exit.Done;
        }
        catch (Failed failed)
        {
            error.WriteLine($"inferno: {failed.Message}");
            return (int)failed.Exit;
        }
        catch (JsonException)
        {
            error.WriteLine("inferno: the service's answer is not one this command knows");
            return (int)Exit.Unavailable;
        }
        catch (Exception failed) when (failed is IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"inferno: {failed.Message}");
            return (int)Exit.Usage;
        }
    }

    // The options and the argument, as the command's usage writes them. A wrong word is not repeated: it could be the pasted text.
    private static Dictionary<string, string> Given(Command command, string[] words)
    {
        var given = new Dictionary<string, string>();
        var known = true;
        for (var at = 0; known && at < words.Length; at++)
        {
            var word = words[at];
            known = !word.StartsWith("--", StringComparison.Ordinal) ? given.TryAdd(Argument, word)
                : command.Usage.Contains($"[{word}]", StringComparison.Ordinal) ? given.TryAdd(word, "")
                : command.Usage.Contains($"[{word} ", StringComparison.Ordinal) && ++at < words.Length && given.TryAdd(word, words[at]);
        }

        return known && given.ContainsKey(Argument) == char.IsUpper(command.Usage[^1]) ? given : throw new Failed(Exit.Usage, $"usage: inferno {command.Usage}");
    }

    private static Guid Id(string text) => Guid.TryParse(text, out var id) ? id : throw new Failed(Exit.Usage, "an ID is as the answers print it");

    private static Guid? Before(Dictionary<string, string> given) => given.TryGetValue("--before", out var id) ? Id(id) : null;

    // A command that is one call.
    private static Func<CommandLine, Command, Dictionary<string, string>, Task<byte[]>> Sends(Func<Dictionary<string, string>, Linked, object> body) =>
        (line, command, given) =>
        {
            var linked = line.Held();
            return line.CallAsync(command.Routes[0], body(given, linked), linked);
        };

    private Task<byte[]> CallAsync(string route, object body, Linked linked) =>
        client.PostAsync(route.StartsWith("/api/view/", StringComparison.Ordinal) ? hosts.SignIn : hosts.Web, route, body, linked.Token);

    private Linked Held() => store.Load() ?? throw new Failed(Exit.SignedOut, "this computer is not linked. Run inferno link");

    // The page's proof beside the view (infra/README.md), from the token.
    private static string Binding(Linked linked)
    {
        var mark = Hashed([.. "inferno-session-mark-v1\n"u8, .. Base64Url.DecodeFromChars(linked.Token)]);
        return Hashed([.. "inferno-view-browser-v1\n"u8, .. Encoding.ASCII.GetBytes(mark)]);
    }

    private static string Hashed(byte[] bytes) => Base64Url.EncodeToString(SHA256.HashData(bytes));

    private static bool IsSecret(string? text) => text is { Length: 43 } && Base64Url.IsValid(text, out var bytes) && bytes == 32;

    private async Task<byte[]> LinkAsync(Dictionary<string, string> given)
    {
        if (store.Load() is not null)
        {
            throw new Failed(Exit.Refused, "this computer is linked already. Run inferno unlink first");
        }

        var name = given.GetValueOrDefault("--name", Environment.MachineName).Trim();
        if (name.Length is 0 or > 60)
        {
            throw new Failed(Exit.Usage, "a NAME has 1 to 60 characters");
        }

        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        error.WriteLine("Open this address, approve the link, and paste the text it shows here (it is not echoed):");
        error.WriteLine($"{hosts.SignIn}/link#challenge={Hashed(Encoding.ASCII.GetBytes(verifier))}&name={Uri.EscapeDataString(name)}");
        if ((await paste())?.Trim().Split('.') is not [var code, var view] || !IsSecret(code) || !IsSecret(view))
        {
            throw new Failed(Exit.Usage, "that is not the text the page shows");
        }

        var token = ActedOn<TokenAnswer>(await client.PostAsync(hosts.SignIn, "/server/token", new { code, verifier, client = true }, token: null)).Token;
        store.Save(new Linked(IsSecret(token) ? token! : throw new JsonException(), view, hosts.Web));
        return JsonSerializer.SerializeToUtf8Bytes(new { linked = true });
    }

    private async Task<byte[]> UnlinkAsync()
    {
        await client.PostAsync(hosts.SignIn, "/server/revoke", new { token = Held().Token }, token: null);
        store.Forget();
        return JsonSerializer.SerializeToUtf8Bytes(new { linked = false });
    }

    private async Task<byte[]> UploadAsync(Command command, string path)
    {
        var linked = Held();
        await using var content = File.OpenRead(path);
        var modifiedMs = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();
        var sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(content));
        var upload = ActedOn<UploadAnswer>(await CallAsync(command.Routes[0], new { name = Path.GetFileName(path), size = content.Length, sha256, modifiedMs }, linked));
        if (upload is { Status: "uploading", Id: { } id, Url: { } address })
        {
            await client.TransferAsync(content, address);
            upload = ActedOn<UploadAnswer>(await CallAsync(command.Routes[1], new { id }, linked));
        }

        return upload.Status switch
        {
            "stored" => JsonSerializer.SerializeToUtf8Bytes(new { id = upload.Id, status = upload.Status }),
            "deleted" => throw new Failed(Exit.Refused, "deleted: the team deleted this file. Restore it instead"),
            "purged" => throw new Failed(Exit.Refused, "purged: the team removed this file for good. Only the website uploads it again"),
            "refused" => throw new Failed(Exit.Refused, $"refused: this file was uploaded before and not imported ({Printer.Clean(upload.Reason ?? "no reason")})"),
            _ => throw new JsonException(),
        };
    }

    private static T ActedOn<T>(byte[] answer) => JsonSerializer.Deserialize<T>(answer, AnswersActedOn) ?? throw new JsonException();

    // The two answers read into fields, both credentials: neither is printed. Fields added later are passed over.
    private sealed record TokenAnswer(string? Token);

    private sealed record UploadAnswer(Guid? Id, string? Status, string? Url, string? Reason);
}
