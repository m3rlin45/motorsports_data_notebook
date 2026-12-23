using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Web;
using InfernoCloud.Service;

namespace InfernoCloud.Tests;

// Cloud Storage as far as an upload of ours goes: the metadata server's token, a resumable session and its bytes,
// and what UploadStorage asks to verify an object and promote it. Whoever has a session's address can send its
// bytes, and everything else asks for the token.
internal sealed class StorageStandIn : HttpMessageHandler
{
    public const string Origin = "https://storage.googleapis.com";
    public const string Bucket = "inferno-racing-staging-raw";

    private const string Token = "a-token-of-the-storage";
    private const string Sessions = $"/upload/storage/v1/b/{Bucket}/o";
    private const string Objects = $"/storage/v1/b/{Bucket}/o/";

    private readonly ConcurrentDictionary<string, string> sessions = new();
    private readonly ConcurrentDictionary<string, byte[]> objects = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var (path, query) = (request.RequestUri!.AbsolutePath, HttpUtility.ParseQueryString(request.RequestUri.Query));
        if (request.RequestUri.Host == "metadata.google.internal")
        {
            return Json(new { access_token = Token });
        }

        if (request.Method == HttpMethod.Put && path == Sessions && sessions.TryGetValue(query["upload_id"]!, out var name))
        {
            Assert.Null(request.Headers.Authorization);
            var (content, range) = (await request.Content!.ReadAsByteArrayAsync(cancel), request.Content.Headers.ContentRange!);
            if (!range.HasRange)
            {
                return new HttpResponseMessage(HttpStatusCode.PermanentRedirect);
            }

            Assert.Equal($"bytes 0-{content.Length - 1}/{content.Length}", range.ToString());
            objects[name] = content;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }

        Assert.Equal($"Bearer {Token}", request.Headers.Authorization?.ToString());
        if (path == Sessions)
        {
            var id = Secret.New().Text;
            sessions[id] = query["name"]!;
            var opened = new HttpResponseMessage(HttpStatusCode.OK);
            opened.Headers.Location = new Uri($"{Origin}{Sessions}?uploadType=resumable&name={Uri.EscapeDataString(query["name"]!)}&upload_id={id}");
            return opened;
        }

        var names = path[Objects.Length..].Split($"/rewriteTo/b/{Bucket}/o/").Select(Uri.UnescapeDataString).ToArray();
        if (!objects.TryGetValue(names[0], out var found))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        if (names.Length == 2)
        {
            objects[names[1]] = found;
            return Json(new { done = true, resource = Resource(names[1], found) });
        }

        return query["alt"] == "media" ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(found) } : Json(Resource(names[0], found));
    }

    private static object Resource(string name, byte[] content) =>
        new
        {
            bucket = Bucket,
            name,
            generation = "1",
            size = $"{content.Length}",
        };

    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
}
