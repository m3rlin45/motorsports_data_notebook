using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inferno.Uploader;

namespace Inferno.Uploader.Tests;

public sealed class DeviceSenderTests
{
    private static readonly string Token = DeviceApproval.Bearer(new byte[32]);
    private const string Device = "a54c5bba-c74c-4922-a310-2555adb9263a";
    private static readonly DeviceGrant Grant = new(Guid.Parse(Device), Guid.Parse(Team), "Track team");
    private const string Id = "d0db6a75-5576-4420-a251-b47dc50a9128";
    private const string Team = "b4b02160-c61b-4414-a9d2-1c97b20d7652";
#if UPLOADER_PRODUCTION
    private const string App = "https://inferno.racing/api/upload/";
    private const string Bucket = "inferno-racing-prod-raw";
    private const string OtherBucket = "inferno-racing-staging-raw";
#else
    private const string App = "https://staging.inferno.racing/api/upload/";
    private const string Bucket = "inferno-racing-staging-raw";
    private const string OtherBucket = "inferno-racing-prod-raw";
#endif
    private const string Storage = "https://storage.googleapis.com/upload/storage/v1/b/" + Bucket + "/o";
    private const string Session = Storage + "?uploadType=resumable&upload_id=offline-session";
    private const string Name = "race.XRK";
    private const long Modified = 1_700_000_000_000;
    private const int Chunk = 8 * 1024 * 1024;

    [Fact]
    public async Task ProbesBeforeSendingAndCommitsOnlyAfterTheRemainingBytes()
    {
        var bytes = new byte[Chunk + 256 * 1024 + 17];
        new Random(19).NextBytes(bytes);
        var start = 256 * 1024;
        var progress = start;
        // Include the optional name and generation parameters returned by GCS.
        var address = Session + $"&name=incoming%2F{Team}%2F{Id}&ifGenerationMatch=0";
        using var handler = new Script(
            request => Init(request, bytes, address),
            request => Probe(request, bytes.Length, Incomplete(start)),
            request =>
            {
                Assert.Equal(address, request.Url);
                AssertChunk(request, bytes, progress, Chunk);
                // The provider can acknowledge only a prefix of the submitted chunk.
                progress += Chunk / 2;
                return Incomplete(progress);
            },
            request =>
            {
                AssertChunk(request, bytes, progress, Chunk / 2 + 17);
                return Response(201);
            },
            Commit);
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Stored, await Send(sender, bytes));
        handler.Done();
    }

    [Fact]
    public async Task RetriesLostChunkAndCommitResponsesThroughInitAfterRestart()
    {
        var data = new byte[Chunk + 19];
        new Random(17).NextBytes(data);
        using (var first = new Script(
            r => Init(r, data),
            r => Probe(r, data.Length, Incomplete(0)),
            request =>
            {
                AssertChunk(request, data, 0, Chunk);
                // The server accepted the first chunk before the response was lost.
                throw new HttpRequestException(Session);
            }))
        using (var sender = new DeviceSender(Token, Grant, first))
        {
            Assert.Equal(SendResult.Retry, await Send(sender, data));
            first.Done();
        }

        using (var second = new Script(
            r => Init(r, data),
            r => Probe(r, data.Length, Incomplete(Chunk)),
            request =>
            {
                AssertChunk(request, data, Chunk, 19);
                return Response(200);
            },
            request =>
            {
                using var ignored = Commit(request);
                // Commit succeeds server-side with an interrupted response.
                throw new HttpRequestException(Token);
            }))
        using (var sender = new DeviceSender(Token, Grant, second))
        {
            Assert.Equal(SendResult.Retry, await Send(sender, data));
            second.Done();
        }

        using var third = new Script(request =>
        {
            using var ignored = Init(request, data);
            return Stored();
        });
        using var last = new DeviceSender(Token, Grant, third);
        Assert.Equal(SendResult.Stored, await Send(last, data));
        third.Done();
    }

    [Fact]
    public async Task AlreadyCompleteStorageSessionSkipsEveryChunk()
    {
        var bytes = "recording"u8.ToArray();
        using var handler = new Script(
            r => Init(r, bytes),
            r => Probe(r, bytes.Length, Response(200)),
            Commit);
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Stored, await Send(sender, bytes));
        handler.Done();
    }

    [Theory]
    [InlineData(401, SendResult.Revoked)]
    [InlineData(403, SendResult.Revoked)]
    [InlineData(409, SendResult.Retry)]
    [InlineData(410, SendResult.Skipped)]
    [InlineData(429, SendResult.Retry)]
    [InlineData(499, SendResult.Retry)]
    [InlineData(503, SendResult.Retry)]
    [InlineData(400, SendResult.Rejected)]
    [InlineData(413, SendResult.QuotaExceeded)]
    [InlineData(422, SendResult.Rejected)]
    [InlineData(307, SendResult.Retry)]
    public async Task ClassifiesAppFailuresBeforeAnyTransfer(int status, SendResult expected)
    {
        using var handler = new Script(request =>
        {
            AssertApi(request, "init");
            // Even an invalid oversized response cannot disguise revoked credentials or
            // force the client to read a response body from an error.
            var response = Response(status, new string('a', 17 * 1024));
            if (status == 307)
            {
                response.Headers.Location = new Uri("https://other.example/redirect");
            }

            return response;
        });
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(expected, await Send(sender, [1, 2]));
        handler.Done();
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task RevocationDuringTransferStopsAtCommit(int status)
    {
        var bytes = new byte[] { 1, 2 };
        using var handler = new Script(
            r => Init(r, bytes),
            r => Probe(r, bytes.Length, Incomplete(0)),
            r =>
            {
                AssertChunk(r, bytes, 0, bytes.Length);
                return Response(200);
            },
            r =>
            {
                AssertApi(r, "commit");
                return Response(status);
            });
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Revoked, await Send(sender, bytes));
        handler.Done();
    }

    [Theory]
    [InlineData("http://storage.googleapis.com/upload/storage/v1/b/" + Bucket + "/o?uploadType=resumable&upload_id=x")]
    [InlineData("https://storage.googleapis.com.evil.example/upload/storage/v1/b/" + Bucket + "/o?uploadType=resumable&upload_id=x")]
    [InlineData("https://other.example@storage.googleapis.com/upload/storage/v1/b/" + Bucket + "/o?uploadType=resumable&upload_id=x")]
    [InlineData("https://storage.googleapis.com:444/upload/storage/v1/b/" + Bucket + "/o?uploadType=resumable&upload_id=x")]
    [InlineData("https://storage.googleapis.com/upload/storage/v1/b/" + OtherBucket + "/o?uploadType=resumable&upload_id=x")]
    [InlineData("https://storage.googleapis.com/storage/v1/b/" + Bucket + "/o?uploadType=resumable&upload_id=x")]
    [InlineData(Storage + "?uploadType=resumable&upload_id=x#private")]
    [InlineData("https://storage.googleapis.com/upload/storage/v1/b/other/../" + Bucket + "/o?uploadType=resumable&upload_id=x")]
    [InlineData(Storage + "?uploadType=resumable&upload_id=")]
    [InlineData(Storage + "?uploadType=resumable&upload_id=x%20y")]
    [InlineData(Storage + "?uploadType=resumable&upload_id=x&upload_id=y")]
    [InlineData(Storage + "?uploadType=media&upload_id=x")]
    [InlineData(Storage + "?upload_id=x")]
    [InlineData(Session + "&redirect=https://other.example")]
    [InlineData(Session + "&ifGenerationMatch=1")]
    [InlineData(Session + "&name=t%2F" + Team + "%2Fraw%2F" + Id)]
    [InlineData(Session + "&name=incoming%2F" + Team + "%2Faaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")]
    [InlineData(Session + "&name=incoming%2Faaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa%2F" + Id)]
    public async Task RejectsMalformedOrOutOfScopeSessionBeforeSendingBytes(string address)
    {
        var bytes = new byte[] { 7, 8 };
        using var handler = new Script(r => Init(r, bytes, address));
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Retry, await Send(sender, bytes));
        handler.Done();
    }

    [Theory]
    [InlineData(308, "bytes=0-1")]
    [InlineData(308, "bytes=1-1")]
    [InlineData(308, "bytes=0-99999999999999999999999")]
    [InlineData(308, "bytes=0--1")]
    [InlineData(403, null)]
    public async Task InvalidStorageProbeDoesNotStartACommit(int status, string? range)
    {
        var bytes = new byte[] { 1, 2 };
        using var handler = new Script(
            r => Init(r, bytes),
            request =>
            {
                var response = Response(status);
                if (range is not null)
                {
                    Assert.True(response.Headers.TryAddWithoutValidation("Range", range));
                }

                return Probe(request, bytes.Length, response);
            });
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Retry, await Send(sender, bytes));
        handler.Done();
    }

    [Theory]
    [InlineData(404)]
    [InlineData(410)]
    [InlineData(499)]
    public async Task ExpiredProbeRequestsRecoveryBeforeRetrying(int status)
    {
        var bytes = new byte[] { 1, 2 };
        using var handler = new Script(
            r => Init(r, bytes),
            r => Probe(r, bytes.Length, Response(status)),
            r => { using var ignored = Commit(r); return Response(409); },
            r => Init(r, bytes),
            r => Probe(r, bytes.Length, Response(200)),
            Commit);
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Retry, await Send(sender, bytes));
        Assert.Equal(SendResult.Stored, await Send(sender, bytes));
        handler.Done();
    }

    [Theory]
    [InlineData(404)]
    [InlineData(410)]
    [InlineData(499)]
    public async Task ExpiredChunkCanRecoverAnAlreadyStoredObject(int status)
    {
        var bytes = new byte[] { 1, 2 };
        using var handler = new Script(
            r => Init(r, bytes),
            r => Probe(r, bytes.Length, Incomplete(0)),
            r => { AssertChunk(r, bytes, 0, bytes.Length); return Response(status); },
            Commit);
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Stored, await Send(sender, bytes));
        handler.Done();
    }

    [Theory]
    [InlineData(422)]
    [InlineData(410)]
    [InlineData(499)]
    public async Task CommitRejectionRetainsWorkForRetry(int status)
    {
        var bytes = new byte[] { 1, 2 };
        using var handler = new Script(
            r => Init(r, bytes),
            r => Probe(r, bytes.Length, Response(200)),
            r => { AssertApi(r, "commit"); return Response(status); });
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Retry, await Send(sender, bytes));
        handler.Done();
    }

    [Fact]
    public async Task StopsAfterAChunkThatDoesNotAdvanceProgress()
    {
        var bytes = new byte[] { 1, 2 };
        using var handler = new Script(
            r => Init(r, bytes),
            r => Probe(r, bytes.Length, Incomplete(1)),
            r =>
            {
                AssertChunk(r, bytes, 1, 1);
                return Incomplete(1);
            });
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Retry, await Send(sender, bytes));
        handler.Done();
    }

    [Theory]
    [InlineData(307)]
    [InlineData(308)]
    public async Task RefusesAnyStorageRedirectEvenWithAResumableResponseCode(int status)
    {
        var bytes = new byte[] { 1, 2 };
        using var handler = new Script(
            r => Init(r, bytes),
            request =>
            {
                var response = Response(status);
                response.Headers.Location = new Uri("https://other.example/upload");
                return Probe(request, bytes.Length, response);
            });
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Retry, await Send(sender, bytes));
        handler.Done();
    }

    [Theory]
    [InlineData("{\"id\":\"" + Id + "\",\"status\":\"stored\",\"newField\":1}")]
    [InlineData("{\"id\":\"" + Id + "\",\"status\":\"stored\",\"status\":\"stored\"}")]
    [InlineData("{\"id\":\"00000000-0000-0000-0000-000000000000\",\"status\":\"stored\"}")]
    [InlineData("{\"status\":\"stored\"}")]
    [InlineData("{\"id\":\"" + Id + "\"}")]
    [InlineData("{\"id\":\"" + Id + "\",\"status\":\"uploading\"}")]
    [InlineData("{\"id\":\"" + Id + "\",\"status\":\"stored\",\"url\":\"" + Session + "\"}")]
    [InlineData("null")]
    public async Task RefusesInvalidAppSuccessJson(string json)
    {
        using var handler = new Script(request =>
        {
            AssertApi(request, "init");
            return Response(200, json);
        });
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Retry, await Send(sender, [1, 2]));
        handler.Done();
    }

    [Fact]
    public async Task CommitMustConfirmTheSameId()
    {
        var bytes = new byte[] { 1, 2 };
        using var handler = new Script(
            r => Init(r, bytes),
            r => Probe(r, bytes.Length, Response(200)),
            r =>
            {
                AssertApi(r, "commit");
                return Response(200, """{"id":"11111111-1111-1111-1111-111111111111","status":"stored"}""");
            });
        using var sender = new DeviceSender(Token, Grant, handler);
        Assert.Equal(SendResult.Retry, await Send(sender, bytes));
        handler.Done();
    }

    [Fact]
    public async Task InvalidFileMetadataDoesNotSendAnything()
    {
        using var handler = new Script();
        using var sender = new DeviceSender(Token, Grant, handler);
        using var content = new MemoryStream([1, 2]);
        Assert.Equal(SendResult.Rejected, await sender.SendAsync(content, "../file.xrk", Modified, new string('a', 64), TestContext.Current.CancellationToken));
        Assert.Equal(SendResult.Rejected, await sender.SendAsync(content, Name, Modified, new string('G', 64), TestContext.Current.CancellationToken));
        handler.Done();
    }

    [Fact]
    public async Task CallerCancellationPropagatesAndDoesNotSendAnything()
    {
        using var handler = new Script();
        using var sender = new DeviceSender(Token, Grant, handler);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        using var stream = new MemoryStream([1, 2]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.SendAsync(stream, Name, Modified, new string('a', 64), cancellation.Token));
        handler.Done();
    }

    private static async Task<SendResult> Send(DeviceSender sender, byte[] bytes)
    {
        using var content = new MemoryStream(bytes);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        return await sender.SendAsync(content, Name, Modified, hash, TestContext.Current.CancellationToken);
    }

    private static HttpResponseMessage Init(Request request, byte[] bytes, string address = Session)
    {
        AssertApi(request, "init");
        using var body = JsonDocument.Parse(request.Bytes);
        var root = body.RootElement;
        Assert.Equal(4, root.EnumerateObject().Count());
        Assert.Equal(Name, root.GetProperty("name").GetString());
        Assert.Equal(bytes.Length, root.GetProperty("size").GetInt64());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), root.GetProperty("sha256").GetString());
        Assert.Equal(Modified, root.GetProperty("modifiedMs").GetInt64());
        return Response(200, JsonSerializer.Serialize(new { id = Id, status = "uploading", url = address }));
    }

    private static HttpResponseMessage Commit(Request request)
    {
        AssertApi(request, "commit");
        using var body = JsonDocument.Parse(request.Bytes);
        Assert.Equal($"{{\"id\":\"{Id}\"}}", body.RootElement.GetRawText());
        return Stored();
    }

    private static void AssertApi(Request request, string action)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(App + action, request.Url);
        Assert.Equal("Bearer " + Token, request.Authorization);
        Assert.Equal(Device, request.DeviceId);
        Assert.False(request.HasOrigin);
        Assert.Equal("application/json", request.ContentType);
        Assert.False(request.HasCookie);
    }

    private static HttpResponseMessage Probe(Request request, int size, HttpResponseMessage response)
    {
        AssertStorage(request);
        Assert.Equal($"bytes */{size}", request.ContentRange);
        Assert.Empty(request.Bytes);
        return response;
    }

    private static void AssertChunk(Request request, byte[] bytes, int offset, int count)
    {
        AssertStorage(request);
        Assert.Equal($"bytes {offset}-{offset + count - 1}/{bytes.Length}", request.ContentRange);
        Assert.Equal(count, request.Bytes.Length);
        Assert.True(bytes.AsSpan(offset, count).SequenceEqual(request.Bytes));
    }

    private static void AssertStorage(Request request)
    {
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.StartsWith(Storage + "?", request.Url);
        Assert.Null(request.Authorization);
        Assert.Null(request.DeviceId);
        Assert.False(request.HasOrigin);
        Assert.False(request.HasCookie);
        Assert.Equal("application/octet-stream", request.ContentType);
    }

    private static HttpResponseMessage Stored() => Response(200, $"{{\"id\":\"{Id}\",\"status\":\"stored\"}}");

    private static HttpResponseMessage Incomplete(int offset)
    {
        var response = Response(308);
        if (offset > 0)
        {
            Assert.True(response.Headers.TryAddWithoutValidation("Range", $"bytes=0-{offset - 1}"));
        }
        return response;
    }

    private static HttpResponseMessage Response(int status, string json = "{}") => new((HttpStatusCode)status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };

    private sealed record Request(HttpMethod Method, string Url, string? Authorization, bool HasCookie, string? DeviceId, bool HasOrigin,
        string? ContentType, string? ContentRange, byte[] Bytes);

    private sealed class Script(params Func<Request, HttpResponseMessage>[] steps) : HttpMessageHandler
    {
        private int position;

        public void Done() => Assert.Equal(steps.Length, position);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.True(position < steps.Length, "Unexpected HTTP request.");
            var captured = new Request(request.Method, request.RequestUri!.AbsoluteUri,
                request.Headers.Authorization?.ToString(), request.Headers.Contains("Cookie"),
                request.Headers.TryGetValues("X-Inferno-Device", out var device) ? device.Single() : null,
                request.Headers.Contains("Origin"),
                request.Content?.Headers.ContentType?.MediaType, request.Content?.Headers.ContentRange?.ToString(),
                request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken));
            return steps[position++](captured);
        }
    }
}
