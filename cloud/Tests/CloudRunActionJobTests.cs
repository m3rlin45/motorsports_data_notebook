using System.Net;
using InfernoCloud.Master;
using Microsoft.Extensions.Logging.Abstractions;

namespace InfernoCloud.Tests;

/// <summary>
/// The start of the job operator-action through Cloud Run's API (part C of slice 8): the token
/// asked of the metadata server, then the job run with an empty body under it, and a start that
/// fails answered false. No Google is asked: a handler answers in its place.
/// </summary>
public sealed class CloudRunActionJobTests
{
    private const string Job = "projects/inferno-racing-staging/locations/asia-northeast1/jobs/operator-action";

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
                : new HttpResponseMessage(run) { Content = new StringContent("{}") };
        }
    }

    private static async Task<(bool Started, Google Google)> StartAsync(HttpStatusCode token, string tokenBody, HttpStatusCode run)
    {
        var google = new Google(token, tokenBody, run);
        using var http = new HttpClient(google);
        var started = await new CloudRunActionJob(http, Job, NullLogger.Instance).StartAsync(Cancel);
        return (started, google);
    }

    /// <summary>The token from the metadata server, then a POST to the job's run with an empty body and that token: no override.</summary>
    [Fact]
    public async Task TheJobIsRunWithTheAccountsTokenAndNothingOverridden()
    {
        var (started, google) = await StartAsync(HttpStatusCode.OK, """{"access_token":"ya29.planted","expires_in":3599,"token_type":"Bearer"}""", HttpStatusCode.OK);

        Assert.True(started);
        (HttpMethod, string, string?, string?, string?)[] sent =
        [
            (HttpMethod.Get, CloudRunActionJob.TokenAddress, "Google", null, null),
            (HttpMethod.Post, $"https://run.googleapis.com/v2/{Job}:run", null, "Bearer ya29.planted", "{}"),
        ];
        Assert.Equal(sent, google.Sent);
    }

    /// <summary>No token, or Cloud Run's refusal, is a start that did not happen; nothing is run without a token.</summary>
    [Theory]
    [InlineData(HttpStatusCode.NotFound, """{"access_token":"t"}""", HttpStatusCode.OK, 1)]
    [InlineData(HttpStatusCode.OK, """{"token_type":"Bearer"}""", HttpStatusCode.OK, 1)]
    [InlineData(HttpStatusCode.OK, "not json", HttpStatusCode.OK, 1)]
    [InlineData(HttpStatusCode.OK, """{"access_token":"t"}""", HttpStatusCode.Forbidden, 2)]
    [InlineData(HttpStatusCode.OK, """{"access_token":"t"}""", HttpStatusCode.InternalServerError, 2)]
    public async Task AStartThatFailsIsSaidToHaveFailed(HttpStatusCode token, string tokenBody, HttpStatusCode run, int sent)
    {
        var (started, google) = await StartAsync(token, tokenBody, run);

        Assert.False(started);
        Assert.Equal(sent, google.Sent.Count);
    }

    /// <summary>The job is taken from the deploy's variable only in its one form, naming operator-action.</summary>
    [Theory]
    [InlineData(Job, true)]
    [InlineData("projects/example/locations/asia-northeast1/jobs/operator-action", true)]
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
