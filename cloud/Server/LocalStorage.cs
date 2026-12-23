#if DEBUG
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using InfernoCloud.Service;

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
        if (request.Method == HttpMethod.Post && asked.AbsolutePath.Split('/') is ["", "upload", "storage", "v1", "b", var bucket, "o"])
        {
            // Testbench is in memory and may have been restarted since the last upload.
            using var make = new HttpRequestMessage(HttpMethod.Post, $"{Testbench}/storage/v1/b?project=local")
            {
                Content = new StringContent($$"""{"name":"{{bucket}}"}""", Encoding.UTF8, "application/json"),
            };
            using var made = await base.SendAsync(make, cancellationToken);
            if (!made.IsSuccessStatusCode && made.StatusCode != HttpStatusCode.Conflict)
            {
                throw new HttpRequestException("The desk's storage bucket could not be made.");
            }
        }

        request.RequestUri = new Uri(Testbench + asked.PathAndQuery);
        var answer = await base.SendAsync(request, cancellationToken);
        answer.Headers.Location = answer.Headers.Location is { } session ? new Uri(asked, session.PathAndQuery) : null;
        return answer;
    }

    /// <summary>The browser's same-origin PUT to Testbench. The session credential is in a header to keep it out of request URL logs.</summary>
    public static void Map(WebApplication app, UploadStorage storage, HttpClient http)
    {
        app.MapPut("/local-storage", async (HttpContext context, CancellationToken cancel) =>
        {
            if (context.Request.Headers["X-Inferno-Upload-Session"] is not [{ } url]
                || context.Request.Headers["Content-Range"] is not [{ } text]
                || !ContentRangeHeaderValue.TryParse(text, out var range) || range.Unit != "bytes"
                || context.Request.ContentType != "application/octet-stream")
            {
                context.Response.StatusCode = 400;
                return;
            }

            Uri session;
            try
            {
                session = storage.ValidateLocalSession(url);
            }
            catch (UploadStorageFailed)
            {
                context.Response.StatusCode = 400;
                return;
            }

            using var request = new HttpRequestMessage(HttpMethod.Put, session) { Content = new StreamContent(context.Request.Body) };
            request.Content.Headers.ContentLength = context.Request.ContentLength;
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Content.Headers.ContentRange = range;
            try
            {
                using var answer = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
                context.Response.StatusCode = (int)answer.StatusCode;
                if (answer.Headers.TryGetValues("Range", out var progress))
                {
                    context.Response.Headers["Range"] = progress.ToArray();
                }
            }
            catch (Exception failed) when (failed is HttpRequestException or IOException || failed is OperationCanceledException && !cancel.IsCancellationRequested)
            {
                context.Response.StatusCode = 503;
            }
        });
    }
}
#endif
