#if DEBUG
namespace InfernoCloud.Server;

/// <summary>
/// Cloud Storage and its token at a desk (a Debug build only): whatever is asked goes to the Storage Testbench of
/// <c>uploader/Testbench/start.sh</c> with a token that is none, so no credential is used and Google is never asked.
/// </summary>
public sealed class LocalStorage() : DelegatingHandler(SignInClient.Handler())
{
    private const string Testbench = "http://127.0.0.1:18736";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var asked = request.RequestUri!;
        if (asked.Host == "metadata.google.internal")
        {
            return new HttpResponseMessage { Content = new StringContent("""{"access_token":"none"}""") };
        }

        request.Headers.Remove("Origin"); // The Testbench refuses any but its own.
        request.RequestUri = new Uri(Testbench + asked.PathAndQuery);
        var answer = await base.SendAsync(request, cancellationToken);
        answer.Headers.Location = answer.Headers.Location is { } session ? new Uri(asked, session.PathAndQuery) : null;
        return answer;
    }
}
#endif
