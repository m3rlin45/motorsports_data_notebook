using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Inferno.Uploader;

namespace InfernoCloud.TestTool;

public static class TestToolProgram
{
    public static Task<int> Main(string[] args) =>
        RunAsync(
            args,
            new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false },
            AccessTokenAsync,
            arguments => OutputOfAsync("just", ["cloud-local-make-team", .. arguments]),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "inferno"),
            (services, user, name, content) => Browser.UploadAsync(services.Site, user, name, content, null, _ => Task.CompletedTask),
            Console.Out
        );

    public static async Task<int> RunAsync(
        string[] args, HttpMessageHandler handler, Func<Task<string>> accessToken, Func<string[], Task> makeLocally,
        string folder, Func<Services, TestUser, string, byte[], Task> browse, TextWriter output)
    {
        if (Built(nameof(UploaderEnvironment.AppOrigin)) != Site.Staging.Web || Built(nameof(UploaderEnvironment.StorageBucket)) != Site.Bucket)
        {
            throw new InvalidOperationException("The uploader's code is not the staging build.");
        }

        var (site, asked) = args is ["--local", .. var rest] ? (Site.Local, rest) : (Site.Staging, args);
        folder = site == Site.Local ? Path.Combine(folder, "local") : folder;
        var local = new LocalServers(handler);
        if (site == Site.Local && await local.MissingAsync(storage: asked is ["acceptance"]) is { } missing)
        {
            output.WriteLine($"failed servers: {missing}");
            return 1;
        }

        var services = new Services(site, site == Site.Local ? local : handler, accessToken, makeLocally, folder);
        return asked switch
        {
            ["new-team", var name] => await StepAsync(output, "new-team", async () =>
            {
                var owner = await services.NewTeamAsync(name);
                return $"team {owner.Team}, owner {owner.Address}";
            }),
            ["new-team", var name, "--member"] => await StepAsync(output, "new-team", async () =>
            {
                var (owner, member) = await services.NewTeamAsync(name, withMember: true);
                return $"team {owner.Team}, owner {owner.Address}, member {member!.Address}";
            }),
            ["sign-in", var address] => await StepAsync(output, "sign-in", async () =>
            {
                var read = await services.PostAsync(site.Web, "/api/session/read", new { }, await services.SignInAsync(TestUser.Load(folder, address)));
                return $"team {read.GetProperty("team").GetProperty("id").GetGuid()} as {read.GetProperty("role").GetString()}";
            }),
            ["acceptance"] => await new Acceptance(services, browse, output).RunAsync(),
            ["recovery-fixture"] => await StepAsync(output, "recovery-fixture", new RecoveryFixture(services).RunAsync, raw: true),
            _ => await StepAsync(output, "usage", () => throw new Failure("[--local] new-team NAME [--member] | sign-in ADDRESS | acceptance | recovery-fixture")),
        }
            ? 0
            : 1;
    }

    /// <summary>Whether the step passed. Of a failure only our own words are printed, since another's could hold a secret.</summary>
    public static async Task<bool> StepAsync(TextWriter output, string name, Func<Task<string>> step, bool raw = false)
    {
        try
        {
            var result = await step();
            output.WriteLine(raw ? result : $"passed {name}: {result}");
            return true;
        }
        catch (Exception failed)
        {
            output.WriteLine($"failed {name}: {(failed is Failure ? failed.Message : $"{failed.GetType().Name}\n{failed.StackTrace}")}");
            return false;
        }
    }

    // Read from the assembly that runs: the compiler would copy a constant's value into this one.
    private static string? Built(string name) => typeof(UploaderEnvironment).GetField(name)?.GetRawConstantValue() as string;

    private static async Task<string> OutputOfAsync(string program, string[] arguments)
    {
        using var run = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true })!;
        var said = (await run.StandardOutput.ReadToEndAsync()).Trim();
        await run.WaitForExitAsync();
        return run.ExitCode == 0 ? said : throw new Failure($"{program} failed: {said}");
    }

    private static async Task<string> AccessTokenAsync()
    {
        try
        {
            return await OutputOfAsync("gcloud", ["auth", "print-access-token"]);
        }
        catch (Win32Exception)
        {
            // Cloud Build's step has no gcloud, and the build's identity at the metadata server.
            using var http = new HttpClient { DefaultRequestHeaders = { { "Metadata-Flavor", "Google" } } };
            return JsonElement.Parse(await http.GetStringAsync("http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token")).GetProperty("access_token").GetString()!;
        }
    }
}
