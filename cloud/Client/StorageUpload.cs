using System.Net;
using System.Net.Http.Headers;

namespace InfernoCloud.Client;

/// <summary>The bytes of an upload the web app reserved, sent to Cloud Storage in one request, as a browser sends a small file's.</summary>
public static class StorageUpload
{
    private const string Host = "storage.googleapis.com";

    /// <param name="address">The reservation's address (<see cref="FileUpload.Url"/>), which no failure repeats.</param>
    public static async Task SendAsync(HttpMessageHandler handler, Hidden address, byte[] content, CancellationToken cancel)
    {
        if (!Uri.TryCreate(address.Text, UriKind.Absolute, out var to) || to.Scheme != Uri.UriSchemeHttps || to.Host != Host || !to.IsDefaultPort)
        {
            throw new ServiceFailure("The web app gave an upload address that is not Cloud Storage's, and nothing was sent there.", null, null);
        }

        using var http = new HttpClient(handler, disposeHandler: false) { Timeout = ServiceClient.Timeout };
        using var request = new HttpRequestMessage(HttpMethod.Put, to) { Content = new ByteArrayContent(content) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, content.Length - 1, content.Length);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Created))
            {
                throw new ServiceFailure($"Cloud Storage answered {(int)response.StatusCode} to an upload's bytes.", response.StatusCode, null);
            }
        }
        catch (Exception failed) when (failed is HttpRequestException || (failed is OperationCanceledException && !cancel.IsCancellationRequested))
        {
            throw new ServiceFailure("Cloud Storage could not be reached with an upload's bytes.", null, null);
        }
    }
}
