using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Master;

public interface IOperatorActionJob
{
    Task<bool> StartAsync(CancellationToken cancel);
}

public sealed partial class CloudRunActionJob(HttpClient http, string job, ILogger logger) : IOperatorActionJob
{
    public const string Variable = "OPERATOR_ACTION_JOB";

    public const string TokenAddress =
        "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes=https://www.googleapis.com/auth/cloud-platform";

    public const string RunApi = "https://run.googleapis.com/v2/";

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
