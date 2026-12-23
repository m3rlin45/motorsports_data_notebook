#if DEBUG
using System.Net;
using InfernoCloud.Server;
using InfernoCloud.Service;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

public sealed class LocalStorageTests
{
    private const string Secret = "planted-session-credential";
    private const string Session = $"https://storage.googleapis.com/upload/storage/v1/b/test-uploads/o?uploadType=resumable&upload_id={Secret}";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ADeskForwardsOnlyTheResumablePutWithoutLoggingTheSession()
    {
        using var provider = new TestStorage();
        using var http = new HttpClient(provider);
        using var log = new EveryLogLine();
        await using var app = new WebApplicationFactory<WebServer>().WithWebHostBuilder(host => host.ConfigureTestServices(services =>
        {
            services.AddSingleton(Deployment.Local);
            services.AddSingleton(http);
            services.AddSingleton<IUploadStorage>(new UploadStorage(http, "test-uploads", Deployment.Local.WebOrigin));
            log.Add(services);
        }));
        using var browser = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        foreach (var bad in new[] { Session.Replace("test-uploads", "other"), Session.Replace("storage.googleapis.com", "other.example"), Session + "&upload_id=second" })
        {
            using var invalid = Put(bad);
            using var refused = await browser.SendAsync(invalid, Cancel);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        using var valid = Put(Session);
        using var answer = await browser.SendAsync(valid, Cancel);
        Assert.Equal(HttpStatusCode.PermanentRedirect, answer.StatusCode);
        Assert.Equal("bytes=0-2", Assert.Single(answer.Headers.GetValues("Range")));
        Assert.Null(answer.Headers.Location);
        Assert.Equal(1, provider.Calls);
        Assert.DoesNotContain(log.Lines, line => line.Message.Contains(Secret, StringComparison.Ordinal));
    }

    private static HttpRequestMessage Put(string session)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/local-storage") { Content = new ByteArrayContent([1, 2, 3]) };
        request.Content.Headers.Add("Content-Range", "bytes 0-2/5");
        request.Content.Headers.Add("Content-Type", "application/octet-stream");
        request.Headers.Add("X-Inferno-Upload-Session", session);
        request.Headers.Add("Cookie", "private");
        return request;
    }

    private sealed class TestStorage : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Calls++;
            Assert.Equal(Session, request.RequestUri!.AbsoluteUri);
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Empty(request.Headers);
            Assert.Equal("bytes 0-2/5", request.Content!.Headers.ContentRange!.ToString());
            var bytes = await request.Content.ReadAsByteArrayAsync(cancel);
            Assert.Equal<byte>([1, 2, 3], bytes);
            var answer = new HttpResponseMessage(HttpStatusCode.PermanentRedirect);
            answer.Headers.TryAddWithoutValidation("Range", "bytes=0-2");
            answer.Headers.Location = new Uri("https://example.com");
            return answer;
        }
    }
}
#endif
