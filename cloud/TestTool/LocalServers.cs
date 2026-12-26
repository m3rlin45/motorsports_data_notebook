namespace InfernoCloud.TestTool;

/// <summary>Lets a local run ask the servers of this machine alone.</summary>
public sealed class LocalServers(HttpMessageHandler servers) : DelegatingHandler(servers)
{
    private const string Testbench = "http://127.0.0.1:18736";

    /// <summary>Which server is not running and how to start it, or null.</summary>
    public async Task<string?> MissingAsync(bool storage)
    {
        using var http = new HttpClient(this, disposeHandler: false);
        var (server, start) = ("the sign-in service", "just cloud-run-signin");
        try
        {
            await http.GetAsync($"{Site.Local.SignIn}/health");
            (server, start) = ("the web server", "just cloud-run");
            await http.GetAsync($"{Site.Local.Web}/health");
            (server, start) = ("the Storage Testbench", "uploader/Testbench/start.sh");
            using var answer = storage ? await http.GetAsync($"{Testbench}/storage/v1/b?project=local") : null;
            answer?.EnsureSuccessStatusCode();
            return null;
        }
        catch (HttpRequestException)
        {
            return $"{server} is not running: start it with {start}";
        }
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        request.RequestUri!.IsLoopback ? base.SendAsync(request, cancellationToken) : throw new Failure("a local run asked for an address that is not local");
}
