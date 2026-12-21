using System.Net;
using InfernoCloud.Master;

namespace InfernoCloud.Tests;

/// <summary>
/// The start of the job operator-action through Cloud Run's API (part C of slice 8): the token
/// asked of the metadata server, then the job run with an empty body under it, and a start that
/// fails answered false. No Google is asked: a handler answers in its place.
/// </summary>
public sealed class CloudRunActionJobTests
{
    private const string Job = "projects/inferno-racing-staging/locations/asia-northeast1/jobs/operator-action";
    private const string AccessToken = "ya29.planted";
    private const string TokenJson = $$"""{"access_token":"{{AccessToken}}","expires_in":3599,"token_type":"Bearer"}""";
    private const string ProviderDetail = "planted provider response detail";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Answers the metadata server's token and Cloud Run's start as told, and keeps what it was sent.</summary>
    private sealed class Google(HttpStatusCode token, string tokenBody, HttpStatusCode run) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Address, string? Flavor, string? Authorization, string? Body)> Sent { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Sent.Add((
                request.Method,
                request.RequestUri!.ToString(),
                request.Headers.TryGetValues("Metadata-Flavor", out var flavor) ? string.Join(",", flavor) : null,
                request.Headers.Authorization?.ToString(),
                request.Content is null ? null : await request.Content.ReadAsStringAsync(cancel)
            ));
            return request.RequestUri!.Host == "metadata.google.internal"
                ? new HttpResponseMessage(token) { Content = new StringContent(tokenBody) }
                : new HttpResponseMessage(run) { Content = new StringContent(run == HttpStatusCode.OK ? "{}" : ProviderDetail) };
        }
    }

    private static async Task<(bool Started, Google Google, string[] Messages)> StartAsync(HttpStatusCode token, string tokenBody, HttpStatusCode run)
    {
        var google = new Google(token, tokenBody, run);
        using var http = new HttpClient(google);
        using var log = new EveryLogLine();
        var started = await new CloudRunActionJob(http, Job, log.CreateLogger(typeof(CloudRunActionJob).FullName!)).StartAsync(Cancel);
        return (started, google, log.Lines.Select(line => line.Message).ToArray());
    }

    /// <summary>The token from the metadata server, then a POST to the job's run with an empty body and that token: no override.</summary>
    [Fact]
    public async Task TheJobIsRunWithTheAccountsTokenAndNothingOverridden()
    {
        var (started, google, _) = await StartAsync(HttpStatusCode.OK, TokenJson, HttpStatusCode.OK);

        Assert.True(started);
        (HttpMethod, string, string?, string?, string?)[] sent =
        [
            (
                HttpMethod.Get,
                "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes=https://www.googleapis.com/auth/cloud-platform",
                "Google",
                null,
                null
            ),
            (HttpMethod.Post, $"https://run.googleapis.com/v2/{Job}:run", null, $"Bearer {AccessToken}", "{}"),
        ];
        Assert.Equal(sent, google.Sent);
    }

    /// <summary>No token, or Cloud Run's refusal, is a start that did not happen; nothing is run without a token.</summary>
    [Theory]
    [InlineData(HttpStatusCode.NotFound, TokenJson, HttpStatusCode.OK, 1, "metadata server answered 404")]
    [InlineData(HttpStatusCode.OK, """{"token_type":"Bearer"}""", HttpStatusCode.OK, 1, "metadata server answered no token")]
    [InlineData(HttpStatusCode.OK, ProviderDetail, HttpStatusCode.OK, 1, "Json")]
    [InlineData(HttpStatusCode.OK, TokenJson, HttpStatusCode.Forbidden, 2, "Cloud Run answered 403")]
    public async Task AStartThatFailsIsSaidToHaveFailed(HttpStatusCode token, string tokenBody, HttpStatusCode run, int sent, string reason)
    {
        var (started, google, messages) = await StartAsync(token, tokenBody, run);

        Assert.False(started);
        Assert.Equal(sent, google.Sent.Count);
        Assert.Contains(messages, message => message.Contains("was not started", StringComparison.Ordinal) && message.Contains(reason, StringComparison.Ordinal));
        Assert.All(
            messages,
            message =>
            {
                Assert.DoesNotContain(AccessToken, message, StringComparison.Ordinal);
                Assert.DoesNotContain(ProviderDetail, message, StringComparison.Ordinal);
            }
        );
    }

    /// <summary>The job is taken from the deploy's variable only in its one form, naming operator-action.</summary>
    [Theory]
    [InlineData(Job, true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("projects/example/locations/asia-northeast1/jobs/make-team", false)]
    [InlineData("projects/example/locations/asia-northeast1/jobs/operator-action:run", false)]
    [InlineData("projects/example/locations/asia-northeast1/jobs/operator-action/executions/x", false)]
    [InlineData("projects/../locations/asia-northeast1/jobs/operator-action", false)]
    [InlineData("https://run.googleapis.com/v2/projects/example/locations/asia-northeast1/jobs/operator-action", false)]
    public void TheJobIsOneOfItsForm(string? told, bool taken)
    {
        Assert.Equal(taken ? told : null, CloudRunActionJob.JobOf(told));
    }
}
