using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using InfernoCloud.Service;
using Microsoft.AspNetCore.WebUtilities;

namespace InfernoCloud.Tests;

public sealed class UploadStorageTests
{
    private const string Bucket = "test-uploads";
    private const string Origin = "https://staging.example";
    private const string Provider = "https://storage.googleapis.com";
    private const string Upload = $"/upload/storage/v1/b/{Bucket}/o";
    private const string Objects = $"/storage/v1/b/{Bucket}/o/";
    private const string Secret = "planted-session-credential";
    private const string Token = "planted-storage-token";
    private const string Session = $"{Provider}{Upload}?uploadType=resumable&upload_id={Secret}";
    private static readonly Guid Team = Guid.NewGuid();
    private static readonly Guid Id = Guid.NewGuid();
    private static readonly byte[] Bytes = [0, 1, 2, 3, 255];
    private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Bytes));
    private static string Incoming => $"incoming/{Team:D}/{Id:D}";
    private static string Raw => $"t/{Team:D}/raw/{Hash}";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SessionIsPinnedToTheTeamUploadAndReservedLength()
    {
        using var google = new Google(
            request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal(Upload, request.RequestUri!.AbsolutePath);
                var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
                Assert.Equal(Incoming, query["name"].ToString());
                Assert.Equal("resumable", query["uploadType"].ToString());
                Assert.Equal("0", query["ifGenerationMatch"].ToString());
                Assert.Equal(Origin, Assert.Single(request.Headers.GetValues("Origin")));
                Assert.Equal(Bytes.Length.ToString(), Assert.Single(request.Headers.GetValues("X-Upload-Content-Length")));
                Assert.Equal("application/octet-stream", Assert.Single(request.Headers.GetValues("X-Upload-Content-Type")));
                return Location(Session + $"&name={Uri.EscapeDataString(Incoming)}");
            }
        );
        using var http = new HttpClient(google);
        var session = await new UploadStorage(http, Bucket, Origin).StartAsync(Team, Id, Bytes.Length, Cancel);
        Assert.Equal(Session + $"&name={Uri.EscapeDataString(Incoming)}", session);
    }

    [Theory]
    [InlineData("https://example.com" + Upload + "?uploadType=resumable&upload_id=" + Secret)]
    [InlineData("http://storage.googleapis.com" + Upload + "?uploadType=resumable&upload_id=" + Secret)]
    [InlineData("https://storage.googleapis.com:444" + Upload + "?uploadType=resumable&upload_id=" + Secret)]
    [InlineData("https://storage.googleapis.com/upload/storage/v1/b/other/o?uploadType=resumable&upload_id=" + Secret)]
    [InlineData(Session + "&name=t%2Fforeign%2Fraw%2Fwrong")]
    [InlineData(Session + "&upload_id=second")]
    [InlineData(Session + "#fragment")]
    [InlineData("/relative?uploadType=resumable&upload_id=" + Secret)]
    public async Task APlantedSessionIsNeverReturnedOrContacted(string location)
    {
        using var google = new Google(_ => Location(location));
        using var http = new HttpClient(google);
        var storage = new UploadStorage(http, Bucket, Origin);
        var start = await Assert.ThrowsAsync<UploadStorageFailed>(() => storage.StartAsync(Team, Id, Bytes.Length, Cancel));
        var cancel = await Assert.ThrowsAsync<UploadStorageFailed>(() => storage.CancelAsync(location, Cancel));
        Assert.DoesNotContain(Secret, start.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, cancel.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, google.StorageCalls);
    }

    [Fact]
    public async Task StartRefusesAnotherUploadsLocationEvenWithinTheSameTeam()
    {
        using var google = new Google(_ => Location(Session + $"&name=incoming%2F{Team:D}%2F{Guid.NewGuid():D}"));
        using var http = new HttpClient(google);
        await Assert.ThrowsAsync<UploadStorageFailed>(() => new UploadStorage(http, Bucket, Origin).StartAsync(Team, Id, Bytes.Length, Cancel));
    }

    [Theory]
    [InlineData(200)]
    [InlineData(499)]
    [InlineData(404)]
    [InlineData(410)]
    public async Task CancellationUsesOnlyTheSessionCredentialAndCanBeRetried(int status)
    {
        var namedSession = Session + $"&name={Uri.EscapeDataString(Incoming)}";
        using var google = new Google(
            request =>
            {
                Assert.Equal(HttpMethod.Delete, request.Method);
                Assert.Equal(namedSession, request.RequestUri!.AbsoluteUri);
                Assert.Null(request.Headers.Authorization);
                Assert.Equal(0L, request.Content!.Headers.ContentLength);
                return new HttpResponseMessage((HttpStatusCode)status);
            }
        );
        using var http = new HttpClient(google);
        var storage = new UploadStorage(http, Bucket, Origin);
        await storage.CancelAsync(namedSession, Cancel);
        Assert.Equal(1, google.StorageCalls);
        Assert.Equal(0, google.TokenCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFinalPutThatWinsCancellationKeepsItsCharge(bool completed)
    {
        var deleted = false;
        using var google = new Google(request =>
        {
            if (request.Method == HttpMethod.Delete)
            {
                deleted = true;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            Assert.True(deleted);
            return completed ? Read(request, Incoming, "7", Bytes) : new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var http = new HttpClient(google);
        Assert.Equal(!completed, await new UploadStorage(http, Bucket, Origin).CancelEmptyAsync(Team, Id, Session, Cancel));
    }

    [Theory]
    [InlineData("live")]
    [InlineData("deleted")]
    [InlineData("absent")]
    public async Task CleanupChecksLiveBeforeSoftDeletedUsingOnlyList(string state)
    {
        var created = DateTime.UtcNow.AddHours(-1);
        var hardDelete = created.AddDays(17);
        var calls = 0;
        using var google = new Google(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(Objects.TrimEnd('/'), request.RequestUri!.AbsolutePath);
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            Assert.Equal(Incoming, query["prefix"].ToString());
            Assert.Equal(calls++ == 0 ? "" : "true", query.GetValueOrDefault("softDeleted").ToString());
            if (state == "absent" || state == "deleted" && calls == 1)
            {
                return Json("""{"kind":"storage#objects"}""");
            }

            var item = new { bucket = Bucket, name = Incoming, timeCreated = created, hardDeleteTime = hardDelete };
            return Json(JsonSerializer.Serialize(new { kind = "storage#objects", items = new[] { item } }));
        });
        using var http = new HttpClient(google);
        var deadline = await new UploadStorage(http, Bucket, Origin).IncomingRetentionAsync(Team, Id, Cancel);
        Assert.Equal(state == "live" ? 1 : 2, calls);
        Assert.Equal(state switch { "live" => created.AddDays(16), "deleted" => hardDelete, _ => (DateTime?)null }, deadline);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"kind":"storage#objects","nextPageToken":"more"}""")]
    [InlineData("""{"kind":"storage#objects","items":[{}]}""")]
    public async Task UncertainIncomingListsLeaveCleanupPending(string response)
    {
        using var google = new Google(_ => Json(response));
        using var http = new HttpClient(google);
        await Assert.ThrowsAsync<UploadStorageFailed>(() => new UploadStorage(http, Bucket, Origin).IncomingRetentionAsync(Team, Id, Cancel));
    }

    [Fact]
    public async Task ProviderErrorsNeverEchoASessionCredential()
    {
        using var google = new Google(_ => throw new HttpRequestException("could not reach " + Session));
        using var http = new HttpClient(google);
        var failed = await Assert.ThrowsAsync<UploadStorageFailed>(() => new UploadStorage(http, Bucket, Origin).CancelAsync(Session, Cancel));
        Assert.DoesNotContain(Secret, failed.ToString(), StringComparison.Ordinal);
        Assert.Null(failed.InnerException);
    }

    [Fact]
    public async Task CommitHashesStoredBytesAndPromotesOnlyTheVerifiedGeneration()
    {
        using var google = new Google(
            request => request.Method == HttpMethod.Get ? Read(request, Incoming, "7", Bytes) : Rewrite(request, Promoted())
        );
        using var http = new HttpClient(google);
        await new UploadStorage(http, Bucket, Origin).CommitAsync(Team, Id, Bytes.Length, Hash, Cancel);
        Assert.Equal(3, google.StorageCalls);
    }

    [Fact]
    public async Task ACommitCanResumeAMultiCallRewrite()
    {
        var first = true;
        using var google = new Google(
            request =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    return Read(request, Incoming, "7", Bytes);
                }

                var query = QueryHelpers.ParseQuery(request.RequestUri!.Query);
                if (first)
                {
                    first = false;
                    Assert.False(query.ContainsKey("rewriteToken"));
                    return Rewrite(request, Json("""{"done":false,"rewriteToken":"continue+here"}"""));
                }

                Assert.Equal("continue+here", query["rewriteToken"].ToString());
                return Rewrite(request, Promoted());
            }
        );
        using var http = new HttpClient(google);
        await new UploadStorage(http, Bucket, Origin).CommitAsync(Team, Id, Bytes.Length, Hash, Cancel);
        Assert.Equal(4, google.StorageCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentOrRepeatedPromotionChecksExistingRawBytes(bool same)
    {
        var rawBytes = same ? Bytes : new byte[Bytes.Length];
        using var google = new Google(
            request =>
            {
                if (request.Method == HttpMethod.Post)
                {
                    return Rewrite(request, new HttpResponseMessage(HttpStatusCode.PreconditionFailed));
                }

                return request.RequestUri!.AbsolutePath == Objects + Uri.EscapeDataString(Raw)
                    ? Read(request, Raw, "8", rawBytes)
                    : Read(request, Incoming, "7", Bytes);
            }
        );
        using var http = new HttpClient(google);
        var storage = new UploadStorage(http, Bucket, Origin);
        if (same)
        {
            await storage.CommitAsync(Team, Id, Bytes.Length, Hash, Cancel);
        }
        else
        {
            await Assert.ThrowsAsync<UploadStorageFailed>(() => storage.CommitAsync(Team, Id, Bytes.Length, Hash, Cancel));
        }

        Assert.Equal(5, google.StorageCalls);
    }

    [Theory]
    [InlineData(4, 5)]
    [InlineData(5, 4)]
    [InlineData(5, 6)]
    [InlineData(5, 5)]
    public async Task NoPromotionForWrongMetadataLengthActualLengthOrChecksum(int reportedSize, int actualSize)
    {
        using var google = new Google(
            request =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                return Read(request, Incoming, "7", new byte[actualSize], reportedSize);
            }
        );
        using var http = new HttpClient(google);
        await Assert.ThrowsAsync<UploadMismatch>(() => new UploadStorage(http, Bucket, Origin).CommitAsync(Team, Id, Bytes.Length, Hash, Cancel));
        Assert.Equal(reportedSize == Bytes.Length ? 2 : 1, google.StorageCalls);
    }

    [Fact]
    public async Task AFileThatHasNotFinishedUploadingDoesNotPromoteEvenIfTheRawHashExists()
    {
        using var google = new Google(
            request =>
            {
                Assert.Equal(Objects + Uri.EscapeDataString(Incoming), request.RequestUri!.AbsolutePath);
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        );
        using var http = new HttpClient(google);
        await Assert.ThrowsAsync<UploadNotReady>(() => new UploadStorage(http, Bucket, Origin).CommitAsync(Team, Id, Bytes.Length, Hash, Cancel));
        Assert.Equal(1, google.StorageCalls);
    }

    [Fact]
    public async Task ASourceGenerationChangeDoesNotSucceedWhenTheDestinationIsMissing()
    {
        using var google = new Google(
            request => request.Method == HttpMethod.Post
                ? Rewrite(request, new HttpResponseMessage(HttpStatusCode.PreconditionFailed))
                : request.RequestUri!.AbsolutePath == Objects + Uri.EscapeDataString(Raw)
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : Read(request, Incoming, "7", Bytes)
        );
        using var http = new HttpClient(google);
        await Assert.ThrowsAsync<UploadStorageFailed>(() => new UploadStorage(http, Bucket, Origin).CommitAsync(Team, Id, Bytes.Length, Hash, Cancel));
        Assert.Equal(4, google.StorageCalls);
    }

    [Fact]
    public async Task OriginalListingIsBoundedAndValidatesEachObjectBeforePassingItToCleanup()
    {
        const string cursor = "previous+page=";
        using var google = new Google(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(Objects.TrimEnd('/'), request.RequestUri!.AbsolutePath);
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            Assert.Equal("t/", query["prefix"].ToString());
            Assert.Equal("t/*/raw/*", query["matchGlob"].ToString());
            Assert.Equal("20", query["maxResults"].ToString());
            Assert.Equal(cursor, query["pageToken"].ToString());
            Assert.Equal("items(bucket,name,generation,timeCreated),nextPageToken", query["fields"].ToString());
            var good = new { bucket = Bucket, name = Raw, generation = "123", timeCreated = "2026-12-01T00:00:00.123Z" };
            return Json(JsonSerializer.Serialize(new
            {
                items = new[]
                {
                    good,
                    good with { bucket = "another-bucket" },
                    good with { name = Incoming },
                    good with { name = Raw.ToUpperInvariant() },
                    good with { generation = "0" },
                    good with { timeCreated = "invalid" },
                },
                nextPageToken = "next+page=",
            }));
        });
        using var http = new HttpClient(google);
        var page = await new UploadStorage(http, Bucket, Origin).ListRawAsync(cursor, 20, Cancel);
        var item = Assert.Single(page.Items);
        Assert.Equal((Team, Hash, 123UL, DateTimeOffset.Parse("2026-12-01T00:00:00.123Z")), (item.TeamId, item.Sha256, item.Generation, item.CreatedAt));
        Assert.Equal((5, "next+page="), (page.InvalidCount, page.NextCursor));
        Assert.Equal(1, google.StorageCalls);
    }

    [Fact]
    public async Task EmptyPageCanHaveAContinuation()
    {
        using var google = new Google(_ => Json("""{"nextPageToken":"continue"}"""));
        using var http = new HttpClient(google);
        var page = await new UploadStorage(http, Bucket, Origin).ListRawAsync(null, 20, Cancel);
        Assert.Empty(page.Items);
        Assert.Equal("continue", page.NextCursor);
    }

    [Theory]
    [InlineData(204, true)]
    [InlineData(404, true)]
    [InlineData(412, false)]
    public async Task OriginalDeletionIsConditionalOnTheExactCheckedGeneration(int statusCode, bool removed)
    {
        using var google = new Google(request =>
        {
            Assert.Equal(HttpMethod.Delete, request.Method);
            Assert.Equal(Objects + Uri.EscapeDataString(Raw), request.RequestUri!.AbsolutePath);
            Assert.Equal($"Bearer {Token}", request.Headers.Authorization?.ToString());
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            Assert.Equal("18446744073709551614", query["generation"].ToString());
            Assert.Equal("18446744073709551614", query["ifGenerationMatch"].ToString());
            return new HttpResponseMessage((HttpStatusCode)statusCode);
        });
        using var http = new HttpClient(google);
        var item = new RawObject(Team, Hash, ulong.MaxValue - 1, DateTimeOffset.UtcNow);
        Assert.Equal(removed, await new UploadStorage(http, Bucket, Origin).DeleteRawAsync(item, Cancel));
        Assert.Equal(1, google.StorageCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OriginalExistenceCheckListsOnlyTheExactName(bool found)
    {
        using var google = new Google(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(Objects.TrimEnd('/'), request.RequestUri!.AbsolutePath);
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            Assert.Equal(Raw, query["prefix"].ToString());
            Assert.Equal(Raw, query["matchGlob"].ToString());
            Assert.Equal("1", query["maxResults"].ToString());
            Assert.Equal("items(bucket,name,generation,timeCreated),nextPageToken", query["fields"].ToString());
            return found ? Json(JsonSerializer.Serialize(new { items = new[] { new { bucket = Bucket, name = Raw, generation = "123", timeCreated = "2026-12-01T00:00:00.123Z" } } })) : Json("{}");
        });
        using var http = new HttpClient(google);
        Assert.Equal(found, await new UploadStorage(http, Bucket, Origin).RawExistsAsync(Team, Hash, Cancel));
        Assert.Equal(1, google.StorageCalls);
    }

    [Theory]
    [InlineData("""{"nextPageToken":"more"}""")]
    [InlineData("""{"items":null}""")]
    [InlineData("""{"items":[{"bucket":"another-bucket","name":"other"}]}""")]
    [InlineData("""{"items":[{},{}]}""")]
    public async Task IncompleteOrInvalidExistenceChecksAreNotReportedAsMissing(string response)
    {
        using var google = new Google(_ => Json(response));
        using var http = new HttpClient(google);
        await Assert.ThrowsAsync<UploadStorageFailed>(() => new UploadStorage(http, Bucket, Origin).RawExistsAsync(Team, Hash, Cancel));
    }

    private static HttpResponseMessage Read(HttpRequestMessage request, string name, string generation, byte[] bytes, int? reportedSize = null)
    {
        Assert.Equal(Objects + Uri.EscapeDataString(name), request.RequestUri!.AbsolutePath);
        var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
        if (!query.ContainsKey("alt"))
        {
            return Json(Metadata(name, generation, reportedSize ?? bytes.Length));
        }

        Assert.Equal("media", query["alt"].ToString());
        Assert.Equal(generation, query["generation"].ToString());
        Assert.Equal(generation, query["ifGenerationMatch"].ToString());
        Assert.Equal("gzip", Assert.Single(request.Headers.AcceptEncoding).Value);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new UnseekableBytes(bytes)) };
    }

    private static HttpResponseMessage Rewrite(HttpRequestMessage request, HttpResponseMessage response)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"{Objects}{Uri.EscapeDataString(Incoming)}/rewriteTo/b/{Bucket}/o/{Uri.EscapeDataString(Raw)}", request.RequestUri!.AbsolutePath);
        var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
        Assert.Equal("7", query["sourceGeneration"].ToString());
        Assert.Equal("7", query["ifSourceGenerationMatch"].ToString());
        Assert.Equal("0", query["ifGenerationMatch"].ToString());
        return response;
    }

    private static string Metadata(string name, string generation, int size) =>
        JsonSerializer.Serialize(new { bucket = Bucket, name, generation, size = size.ToString() });

    private static HttpResponseMessage Promoted() => Json($$"""{"done":true,"resource":{{Metadata(Raw, "8", Bytes.Length)}}}""");

    private static HttpResponseMessage Location(string uri)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.Location = new Uri(uri, UriKind.RelativeOrAbsolute);
        return response;
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private sealed class UnseekableBytes(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private sealed class Google(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int StorageCalls { get; private set; }
        public int TokenCalls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (request.RequestUri!.Host == "metadata.google.internal")
            {
                TokenCalls++;
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("Google", Assert.Single(request.Headers.GetValues("Metadata-Flavor")));
                Assert.Equal("https://www.googleapis.com/auth/devstorage.read_write", QueryHelpers.ParseQuery(request.RequestUri.Query)["scopes"].ToString());
                Assert.Null(request.Headers.Authorization);
                return Task.FromResult(Json($$"""{"access_token":"{{Token}}"}"""));
            }

            StorageCalls++;
            Assert.Equal("storage.googleapis.com", request.RequestUri.Host);
            if (request.Method != HttpMethod.Delete)
            {
                Assert.Equal($"Bearer {Token}", request.Headers.Authorization?.ToString());
            }

            return Task.FromResult(answer(request));
        }
    }
}
