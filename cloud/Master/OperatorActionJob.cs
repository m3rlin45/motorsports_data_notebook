using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Master;

/// <summary>
/// What starts the command operator-action once an operator has approved an action (#434 B9; slice
/// 8, part C): an execution of the one Cloud Run job, with no arguments and nothing overridden.
/// </summary>
public interface IOperatorActionJob
{
    /// <summary>Starts an execution of the job; false where it could not be started, which the log says.</summary>
    Task<bool> StartAsync(CancellationToken cancel);
}

/// <summary>
/// The job started through Cloud Run's Admin API (<c>jobs.run</c>, with an empty body: no
/// override), as the master tool's own service account, whose one right there is the invoker's on
/// that one job (infra/modules/platform/master.tf): it can start that job and no other, and give it
/// nothing. The token is the service account's, asked of the metadata server each time, as starts
/// are few; nothing is kept.
/// </summary>
/// <param name="http">The client, which sends to the metadata server and to Cloud Run.</param>
/// <param name="job">The job's full name: <c>projects/PROJECT/locations/REGION/jobs/operator-action</c>.</param>
/// <param name="logger">Where a start that fails is said, with its status and nothing it was sent.</param>
public sealed partial class CloudRunActionJob(HttpClient http, string job, ILogger logger) : IOperatorActionJob
{
    /// <summary>The variable the deploy names the job in (master.tf).</summary>
    public const string Variable = "OPERATOR_ACTION_JOB";

    /// <summary>Where the metadata server answers the service account's token, for Google's APIs.</summary>
    public const string TokenAddress =
        "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes=https://www.googleapis.com/auth/cloud-platform";

    /// <summary>Cloud Run's Admin API.</summary>
    public const string RunApi = "https://run.googleapis.com/v2/";

    /// <summary>The job told in <see cref="Variable"/>, where it is one of the form; null otherwise.</summary>
    public static string? JobOf(string? told) => told is not null && JobName().IsMatch(told) ? told : null;

    public async Task<bool> StartAsync(CancellationToken cancel)
    {
        try
        {
            using var asked = new HttpRequestMessage(HttpMethod.Get, TokenAddress);
            asked.Headers.Add("Metadata-Flavor", "Google");
            using var answer = await http.SendAsync(asked, cancel);
            if (!answer.IsSuccessStatusCode)
            {
                logger.LogError("The operator's action job was not started: the metadata server answered {Status} for a token.", (int)answer.StatusCode);
                return false;
            }

            using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(cancel));
            if (!json.RootElement.TryGetProperty("access_token", out var token) || token.ValueKind != JsonValueKind.String)
            {
                logger.LogError("The operator's action job was not started: the metadata server answered no token.");
                return false;
            }

            using var run = new HttpRequestMessage(HttpMethod.Post, $"{RunApi}{job}:run")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            run.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.GetString());
            using var started = await http.SendAsync(run, cancel);
            if (!started.IsSuccessStatusCode)
            {
                logger.LogError("The operator's action job was not started: Cloud Run answered {Status}.", (int)started.StatusCode);
                return false;
            }

            logger.LogInformation("The operator's action job was started.");
            return true;
        }
        catch (Exception failed) when (failed is HttpRequestException or JsonException || (failed is TaskCanceledException && !cancel.IsCancellationRequested))
        {
            logger.LogError("The operator's action job was not started: {Why}.", failed.GetType().Name);
            return false;
        }
    }

    [GeneratedRegex("^projects/[a-z][a-z0-9-]{4,28}[a-z0-9]/locations/[a-z0-9-]+/jobs/operator-action$")]
    private static partial Regex JobName();
}
