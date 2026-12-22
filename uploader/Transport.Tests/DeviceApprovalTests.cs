using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Inferno.Uploader.Tests;

public sealed class DeviceApprovalTests
{
    private const string Id = "c314c1dd-4cca-4bdd-9fb5-c7eb02d3385a";
    private const string Team = "0140fe26-40b9-4f6d-8798-3a442e65121e";
    private const string Answer = "{\"id\":\"" + Id + "\",\"teamId\":\"" + Team + "\",\"teamName\":\"Pit team\"}";
    private static readonly string Token = DeviceApproval.Bearer(new byte[32]);

    [Fact]
    public void PairingCodeIsTheDigestOfTheRawSecret()
    {
        byte[] secret = Enumerable.Range(0, 32).Select(n => (byte)n).ToArray();
        string bearer = DeviceApproval.Bearer(secret);
        string code = DeviceApproval.PairingCode(secret);
        Assert.Equal(43, bearer.Length);
        Assert.Equal(43, code.Length);
        Assert.Equal(secret, Base64Url.DecodeFromChars(bearer));
        Assert.Equal(SHA256.HashData(secret), Base64Url.DecodeFromChars(code));
        Assert.NotEqual(bearer, code);
    }

    [Fact]
    public async Task ApprovalContactOnlySendsTheSecretToTheBuiltEndpoint()
    {
        using var handler = new Reply(HttpStatusCode.OK, Answer);
        using var approval = new DeviceApproval(handler);
        var grant = Assert.IsType<DeviceGrant>(await approval.ContactAsync(Token, TestContext.Current.CancellationToken));
        Assert.Equal(Guid.Parse(Id), grant.Id);
        Assert.Equal(Guid.Parse(Team), grant.TeamId);
        Assert.Equal("Pit team", grant.TeamName);
        Assert.True(grant.Matches(grant with { TeamName = "Renamed team" }));
        Assert.False(grant.Matches(grant with { Id = Guid.NewGuid() }));
        Assert.False(grant.Matches(grant with { TeamId = Guid.NewGuid() }));
        Assert.False(grant.Matches(null));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task UnapprovedOrRevokedDeviceCannotReturnAGrant()
    {
        using var handler = new Reply(HttpStatusCode.Unauthorized, Answer);
        using var approval = new DeviceApproval(handler);
        Assert.Null(await approval.ContactAsync(Token, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("{\"id\":\"" + Id + "\",\"teamName\":\"Pit team\"}")]
    [InlineData("{\"id\":\"" + Id + "\",\"teamId\":\"00000000-0000-0000-0000-000000000000\",\"teamName\":\"Pit team\"}")]
    [InlineData("{\"id\":\"" + Id + "\",\"teamId\":\"" + Team + "\",\"teamName\":\"\"}")]
    [InlineData("{\"id\":\"" + Id + "\",\"id\":\"" + Team + "\",\"teamId\":\"" + Team + "\",\"teamName\":\"Pit team\"}")]
    [InlineData("{\"id\":\"" + Id + "\",\"teamId\":\"" + Team + "\",\"teamName\":\"Pit team\",\"token\":\"extra\"}")]
    [InlineData("null")]
    public async Task MalformedGrantFailsClosed(string body)
    {
        using var handler = new Reply(HttpStatusCode.OK, body);
        using var approval = new DeviceApproval(handler);
        await Assert.ThrowsAsync<HttpRequestException>(() => approval.ContactAsync(Token, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task OtherStatusIsATransientFailureAndDoesNotExposeBody(HttpStatusCode status)
    {
        using var handler = new Reply(status, Token);
        using var approval = new DeviceApproval(handler);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => approval.ContactAsync(Token, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(Token, error.Message);
        Assert.Null(error.InnerException);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task NoncanonicalCredentialNeverContactsServer()
    {
        using var handler = new Reply(HttpStatusCode.OK, Answer);
        using var approval = new DeviceApproval(handler);
        await Assert.ThrowsAsync<ArgumentException>(() => approval.ContactAsync(Token + "=", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => approval.ContactAsync(Token[..^1] + "B", TestContext.Current.CancellationToken));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task CancellationNeverContactsServer()
    {
        using var handler = new Reply(HttpStatusCode.OK, Answer);
        using var approval = new DeviceApproval(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => approval.ContactAsync(Token, new CancellationToken(true)));
        Assert.Equal(0, handler.Calls);
    }

    private sealed class Reply(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
#if UPLOADER_PRODUCTION
            Assert.Equal("https://inferno.racing/api/upload/device", request.RequestUri!.AbsoluteUri);
#else
            Assert.Equal("https://staging.inferno.racing/api/upload/device", request.RequestUri!.AbsoluteUri);
#endif
            Assert.Equal("Bearer " + Token, request.Headers.Authorization?.ToString());
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.False(request.Headers.Contains("Origin"));
            Assert.False(request.Headers.Contains("X-Inferno-Device"));
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
            Assert.Equal("{}", await request.Content.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }
}
