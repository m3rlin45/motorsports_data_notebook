using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Inferno.Client;

namespace Inferno.Uploader.Tests;

public sealed class LinkedSenderTests : HttpMessageHandler
{
    private const string Id = "d0db6a75-5576-4420-a251-b47dc50a9128";
    private const string Team = "b4b02160-c61b-4414-a9d2-1c97b20d7652";
#if UPLOADER_PRODUCTION
    private const string Web = "https://inferno.racing", SignIn = "https://auth.inferno.racing";
    private const string Bucket = "inferno-racing-prod-raw", OtherBucket = "inferno-racing-staging-raw";
#else
    private const string Web = "https://staging.inferno.racing", SignIn = "https://auth.staging.inferno.racing";
    private const string Bucket = "inferno-racing-staging-raw", OtherBucket = "inferno-racing-prod-raw";
#endif
    private const string Init = Web + "/api/upload/init", Commit = Web + "/api/upload/commit";
    private const string Host = "https://storage.googleapis.com", Path = "/upload/storage/v1/b/" + Bucket + "/o";
    private const string Good = "?uploadType=resumable&upload_id=x", Session = Host + Path + Good;
    private const string Uploading = "{\"id\":\"" + Id + "\",\"status\":\"uploading\",\"url\":\"" + Session + "\"}";
    private const string Stored = "{\"id\":\"" + Id + "\",\"status\":\"stored\"}";
    private const int Chunk = 8 * 1024 * 1024;

    private static readonly string Secret = new('A', 43);

    private readonly Queue<Func<HttpResponseMessage>> answers = [];
    private readonly List<string> asked = []; // a service's address, or storage's range
    private readonly List<byte[]> sent = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var storage = request.Method == HttpMethod.Put;
        asked.Add(storage ? $"{request.Content!.Headers.ContentRange}" : request.RequestUri!.AbsoluteUri);
        sent.Add(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
        Assert.Equal(storage || asked[^1].StartsWith(SignIn, StringComparison.Ordinal) ? null : $"Bearer {Secret}", request.Headers.Authorization?.ToString());
        Assert.All(request.Headers, header => Assert.Equal("Authorization", header.Key)); // no Origin, cookie or header of a page
        Assert.Equal(storage ? "application/octet-stream" : "application/json", $"{request.Content.Headers.ContentType}");
        return answers.Dequeue()();
    }

    private void Answers(int status, string body = "", string? range = null, string? location = null) => answers.Enqueue(() =>
    {
        var answer = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
        _ = range is null || answer.Headers.TryAddWithoutValidation("Range", range);
        _ = location is null || answer.Headers.TryAddWithoutValidation("Location", location);
        return answer;
    });

    private async Task<SendResult> SendAsync(byte[] bytes, CancellationToken? cancel = null)
    {
        using var content = new MemoryStream(bytes);
        var linked = new Linked(Secret, Secret, Web, Guid.Parse(Team));
        var result = await new LinkedSender(new ServiceClient(Hosts.Built, this), linked).SendAsync(content, "race.XRK", 1_700_000_000_000, Convert.ToHexStringLower(SHA256.HashData(bytes)), cancel ?? TestContext.Current.CancellationToken);
        Assert.Empty(answers);
        return result;
    }

    [Fact]
    public async Task AFileGoesOnFromWhatStorageHasAndIsThenCommitted()
    {
        var bytes = RandomNumberGenerator.GetBytes(Chunk + 100);
        Answers(200, Uploading.Replace(Good, $"{Good}&name=incoming%2F{Team}%2F{Id}&ifGenerationMatch=0", StringComparison.Ordinal));
        Answers(308, range: "bytes=0-9");
        Answers(308, range: "bytes=0-4194303"); // only a part of the chunk
        Answers(201);
        Answers(200, Stored);
        Assert.Equal(SendResult.Stored, await SendAsync(bytes));
        Assert.Equal([Init, $"bytes */{bytes.Length}", $"bytes 10-{Chunk + 9}/{bytes.Length}", $"bytes 4194304-{bytes.Length - 1}/{bytes.Length}", Commit], asked);
        Assert.Equal($$"""{"name":"race.XRK","size":{{bytes.Length}},"sha256":"{{Convert.ToHexStringLower(SHA256.HashData(bytes))}}","modifiedMs":1700000000000}""", Encoding.UTF8.GetString(sent[0]));
        Assert.Empty(sent[1]);
        Assert.True(bytes.AsSpan(10, Chunk).SequenceEqual(sent[2]) && bytes.AsSpan(4194304).SequenceEqual(sent[3]));
        Assert.Equal($$"""{"id":"{{Id}}"}""", Encoding.UTF8.GetString(sent[4]));
    }

    [Theory]
    [InlineData(200, Stored, SendResult.Stored)]
    [InlineData(200, """{"status":"deleted"}""", SendResult.Skipped)]
    [InlineData(200, """{"status":"purged"}""", SendResult.Skipped)]
    [InlineData(200, """{"status":"refused","reason":"a reason"}""", SendResult.Skipped)]
    [InlineData(200, """{"status":"stored"}""", SendResult.Retry)]
    [InlineData(200, """{"status":"later"}""", SendResult.Retry)]
    [InlineData(200, "null", SendResult.Retry)]
    [InlineData(307, "", SendResult.Retry)]
    [InlineData(400, """{"error":"refused"}""", SendResult.Rejected)]
    [InlineData(401, "not JSON", SendResult.Revoked)]
    [InlineData(403, "{}", SendResult.Revoked)]
    [InlineData(409, "{}", SendResult.Retry)]
    [InlineData(413, "{}", SendResult.QuotaExceeded)]
    [InlineData(422, "{}", SendResult.Retry)]
    [InlineData(429, "{}", SendResult.Retry)]
    [InlineData(503, "", SendResult.Retry)]
    public async Task TheServicesAnswerDecidesBeforeATransferAndAtTheCommit(int status, string body, SendResult expected)
    {
        Answers(status, body);
        Assert.Equal(expected, await SendAsync([1, 2]));
        Assert.Equal([Init], asked);

        Answers(200, Uploading);
        Answers(200);
        Answers(status, body);
        Assert.Equal(expected, await SendAsync([1, 2]));
        Assert.Equal([Init, Init, "bytes */2", Commit], asked);
    }

    [Fact]
    public async Task TheCommitMustNameTheSameFile()
    {
        Answers(200, Uploading);
        Answers(200);
        Answers(200, Stored.Replace(Id, Team, StringComparison.Ordinal));
        Assert.Equal(SendResult.Retry, await SendAsync([1, 2]));
    }

    [Theory]
    [InlineData("http://storage.googleapis.com" + Path + Good)]
    [InlineData("https://storage.googleapis.com.evil.example" + Path + Good)]
    [InlineData("https://other.example@storage.googleapis.com" + Path + Good)]
    [InlineData("https://storage.googleapis.com:444" + Path + Good)]
    [InlineData(Host + "/upload/storage/v1/b/" + OtherBucket + "/o" + Good)]
    [InlineData(Host + "/storage/v1/b/" + Bucket + "/o" + Good)]
    [InlineData(Host + "/upload/storage/v1/b/other/../" + Bucket + "/o" + Good)]
    [InlineData(Session + "#private")]
    [InlineData(Host + Path + "?uploadType=resumable&upload_id=")]
    [InlineData(Host + Path + "?uploadType=resumable&upload_id=x%20y")]
    [InlineData(Host + Path + "?uploadType=media&upload_id=x")]
    [InlineData(Host + Path + "?upload_id=x")]
    [InlineData(Session + "&upload_id=y")]
    [InlineData(Session + "&redirect=https://other.example")]
    [InlineData(Session + "&ifGenerationMatch=1")]
    [InlineData(Session + "&name=t%2F" + Team + "%2Fraw%2F" + Id)]
    [InlineData(Session + "&name=incoming%2F" + Team + "%2F" + Team)]
    [InlineData(Session + "&name=incoming%2F" + Id + "%2F" + Id)]
    public async Task NoByteGoesToAnAddressThatIsNotThisFilesUpload(string address)
    {
        Answers(200, Uploading.Replace(Session, address, StringComparison.Ordinal));
        Assert.Equal(SendResult.Retry, await SendAsync([7, 8]));
        Assert.Equal([Init], asked);
    }

    [Theory]
    [InlineData(308, "bytes=0-1", null)]
    [InlineData(308, "bytes=1-1", null)]
    [InlineData(308, "bytes=0-99999999999999999999999", null)]
    [InlineData(308, "bytes=0--1", null)]
    [InlineData(308, null, "https://other.example/upload")]
    [InlineData(200, null, "https://other.example/upload")]
    [InlineData(403, null, null)]
    public async Task AnAnswerThatIsNotStoragesStartsNoCommit(int status, string? range, string? location)
    {
        Answers(200, Uploading);
        Answers(status, "", range, location);
        Assert.Equal(SendResult.Retry, await SendAsync([1, 2]));

        // Nor does one to a chunk, or a chunk that got nowhere.
        Answers(200, Uploading);
        Answers(308);
        Answers(status, "", range, location);
        Assert.Equal(SendResult.Retry, await SendAsync([1, 2]));
        Assert.DoesNotContain(Commit, asked);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(410)]
    [InlineData(499)]
    public async Task ADeadSessionIsSettledByTheCommit(int status)
    {
        Answers(200, Uploading);
        Answers(status);
        Answers(409);
        Assert.Equal(SendResult.Retry, await SendAsync([1, 2]));
        Answers(200, Uploading);
        Answers(308);
        Answers(status);
        Answers(200, Stored);
        Assert.Equal(SendResult.Stored, await SendAsync([1, 2]));
    }

    [Fact]
    public async Task ALostAnswerIsTriedAgainAndCancellationEndsTheTransfer()
    {
        Answers(200, Uploading);
        answers.Enqueue(() => throw new HttpRequestException(Session));
        Assert.Equal(SendResult.Retry, await SendAsync([1, 2]));

        asked.Clear();
        using var cancel = new CancellationTokenSource();
        Answers(200, Uploading);
        answers.Enqueue(() =>
        {
            cancel.Cancel();
            return new HttpResponseMessage((HttpStatusCode)308);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SendAsync([1, 2], cancel.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SendAsync([1, 2], cancel.Token));
        Assert.Equal([Init, "bytes */2"], asked);
        Assert.Throws<ArgumentException>(() => new LinkedSender(new ServiceClient(Hosts.Built, this), new Linked(Secret, Secret, Web)));
    }

    [Fact]
    public async Task ALinkIsMadeFromThePastedTextAndTheAddresssOwnVerifier()
    {
        var linking = new Linking(new ServiceClient(Hosts.Built, this), "A computer");
        Assert.Null(await linking.RedeemAsync(Secret, TestContext.Current.CancellationToken));
        Assert.Empty(asked);
        Answers(200, $$"""{"token":"{{Secret}}","team":"{{Team}}","teamName":"A team"}""");
        Assert.Equal(new Linked(Secret, Secret, Web, Guid.Parse(Team), "A team"), await linking.RedeemAsync($" {Secret}.{Secret}\n", TestContext.Current.CancellationToken));
        Assert.Equal([$"{SignIn}/server/token"], asked);
        var verifier = JsonElement.Parse(sent[0]).GetProperty("verifier").GetString()!;
        Assert.Equal($"{SignIn}/link#challenge={Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))}&name=A%20computer", linking.Address);
        Assert.EndsWith("&name=A%20computer&kind=uploader", new Linking(new ServiceClient(Hosts.Built, this), "A computer", Linking.Uploader).Address, StringComparison.Ordinal);
    }
}
