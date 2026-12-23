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
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "inferno"),
            (user, name, content) => Browser.UploadAsync(user, name, content),
            Console.Out
        );

    public static async Task<int> RunAsync(
        string[] args, HttpMessageHandler handler, Func<Task<string>> accessToken, string folder, Func<TestUser, string, byte[], Task> browse, TextWriter output)
    {
        if (Built(nameof(UploaderEnvironment.AppOrigin)) != Staging.Web || Built(nameof(UploaderEnvironment.StorageBucket)) != Staging.Bucket)
        {
            throw new InvalidOperationException("The uploader's code is not the staging build.");
        }

        var staging = new Staging(handler, accessToken, folder);
        return args switch
        {
            ["new-team", var name] => await StepAsync(output, "new-team", async () =>
            {
                var owner = await staging.NewTeamAsync(name);
                return $"team {owner.Team}, owner {owner.Address}";
            }),
            ["sign-in", var address] => await StepAsync(output, "sign-in", async () =>
            {
                var read = await staging.PostAsync(Staging.Web, "/api/session/read", new { }, await staging.SignInAsync(TestUser.Load(folder, address)));
                return $"team {read.GetProperty("team").GetProperty("id").GetGuid()} as {read.GetProperty("role").GetString()}";
            }),
            ["acceptance"] => await new Acceptance(staging, handler, browse, output).RunAsync(),
            _ => await StepAsync(output, "usage", () => throw new Failure("new-team NAME | sign-in ADDRESS | acceptance")),
        }
            ? 0
            : 1;
    }

    /// <summary>Whether the step passed. Of a failure only our own words are printed, since another's could hold a secret.</summary>
    public static async Task<bool> StepAsync(TextWriter output, string name, Func<Task<string>> step)
    {
        try
        {
            output.WriteLine($"passed {name}: {await step()}");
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

    private static async Task<string> AccessTokenAsync()
    {
        try
        {
            using var gcloud = Process.Start(new ProcessStartInfo("gcloud", ["auth", "print-access-token"]) { RedirectStandardOutput = true })!;
            return (await gcloud.StandardOutput.ReadToEndAsync()).Trim() is { Length: > 0 } token ? token : throw new Failure("gcloud gave no access token");
        }
        catch (Win32Exception)
        {
            // Cloud Build's step has no gcloud, and the build's identity at the metadata server.
            using var http = new HttpClient { DefaultRequestHeaders = { { "Metadata-Flavor", "Google" } } };
            return JsonElement.Parse(await http.GetStringAsync("http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token")).GetProperty("access_token").GetString()!;
        }
    }
}
