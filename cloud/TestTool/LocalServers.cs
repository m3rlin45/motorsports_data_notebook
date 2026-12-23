using System.Net;
using System.Net.Http.Json;

namespace InfernoCloud.TestTool;

/// <summary>Sends what the uploader and the page ask of staging's fixed addresses to the servers of a local run, and all else nowhere.</summary>
public sealed class LocalServers(HttpMessageHandler servers) : DelegatingHandler(servers)
{
    private const string Testbench = "http://127.0.0.1:18736";

    /// <summary>Which server is not running and how to start it, or null. Makes the Testbench's bucket, unless an earlier run did (a conflict).</summary>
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
            using var made = storage ? await http.PostAsJsonAsync($"{Testbench}/storage/v1/b?project=local", new { name = Site.Bucket }) : null;
            return made is null or { IsSuccessStatusCode: true } or { StatusCode: HttpStatusCode.Conflict } ? null : $"{server} made no bucket";
        }
        catch (HttpRequestException)
        {
            return $"{server} is not running: start it with {start}";
        }
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var asked = request.RequestUri!;
        var origin = asked.GetLeftPart(UriPartial.Authority);
        origin = origin == Site.Staging.Web ? Site.Local.Web
            : origin == Site.Storage ? Testbench
            : asked.IsLoopback ? origin
            : throw new Failure("a local run asked for an address that is not local");
        _ = origin == Testbench && request.Headers.Remove("Origin"); // It refuses any but its own.
        request.RequestUri = new Uri(origin + asked.PathAndQuery);
        return base.SendAsync(request, cancellationToken);
    }
}
