using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using InfernoCloud.Client;

namespace InfernoCloud.TestTool;

/// <summary>
/// The way through IAP: a token for the operator API that a service account signs for itself, by
/// gcloud, as the pipeline does for its check (<c>authorization</c> of cloud/deploy/steps/lib.sh). The
/// account is the one gcloud is set to impersonate, or else the one it is signed in as.
/// </summary>
public sealed class Gcloud(string program, TimeProvider clock)
{
    /// <summary>The longest that IAP takes.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(1);

    public async Task<Hidden> SignAsync(CancellationToken cancel)
    {
        var account = await AccountAsync(cancel);
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var claims = new JsonObject
        {
            ["iss"] = account,
            ["sub"] = account,
            ["aud"] = $"{Staging.MasterOrigin}/*",
            ["iat"] = now,
            ["exp"] = now + (long)Lifetime.TotalSeconds,
        };

        // gcloud writes the token to a file: in a folder made for the user alone, and gone after.
        var folder = Directory.CreateTempSubdirectory("inferno-test-tool-");
        try
        {
            var (unsigned, signed) = (Path.Combine(folder.FullName, "claims"), Path.Combine(folder.FullName, "jwt"));
            await File.WriteAllTextAsync(unsigned, claims.ToJsonString(), cancel);
            var (exit, _) = await RunAsync(["iam", "service-accounts", "sign-jwt", unsigned, signed, $"--iam-account={account}", "--quiet"], cancel);
            return exit == 0 && File.Exists(signed)
                ? new Hidden((await File.ReadAllTextAsync(signed, cancel)).Trim())
                : throw new ToolFailure("The service account could not sign its token for IAP: it needs the right to sign as itself (infra/README.md).");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private async Task<string> AccountAsync(CancellationToken cancel)
    {
        // The setting may be a chain of accounts, each impersonating the next; the last one acts.
        var (_, impersonated) = await RunAsync(["config", "get-value", "auth/impersonate_service_account"], cancel);
        var account = impersonated.Split(',')[^1].Trim();
        if (account.Length == 0)
        {
            account = (await RunAsync(["config", "get-value", "account"], cancel)).Said.Trim();
        }

        return account.EndsWith(".iam.gserviceaccount.com", StringComparison.Ordinal)
            ? account
            : throw new ToolFailure("gcloud is signed in as no service account, and set to impersonate none, so it cannot sign its way through IAP.");
    }

    // What gcloud says on its error stream is read and dropped.
    private async Task<(int Exit, string Said)> RunAsync(IEnumerable<string> arguments, CancellationToken cancel)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(program, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true },
        };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            throw new ToolFailure("gcloud could not be started. The tool signs in to the operator API with it.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Longest);
        try
        {
            process.StandardInput.Close();
            var said = process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            await errors;
            return (process.ExitCode, await said);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            cancel.ThrowIfCancellationRequested();
            throw new ToolFailure($"gcloud did not end within {Longest.TotalSeconds:0} s.");
        }
    }
}
