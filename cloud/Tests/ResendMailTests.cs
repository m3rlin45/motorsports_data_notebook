using System.Net;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.Extensions.Logging;

namespace InfernoCloud.Tests;

/// <summary>
/// The Resend sender (#434, slice 5) against <see cref="PlantedResend"/>: the key read once from
/// Secret Manager with the program's own token and kept; each request as the pages give it; the
/// token sent to Secret Manager alone and the key to Resend alone; a key refused read once more;
/// and every refusal, odd answer, silence and broken connection a <see cref="MailFailed"/> that
/// holds nothing of the mail, its address, its link, the key, a token or what the far end wrote in
/// words, in its message, as text, or in any log line it reaches.
/// </summary>
public sealed class ResendMailTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Address = "ada@example.com";

    private static readonly InvitationLink Link = new(Guid.CreateVersion7(), InvitationLink.NewToken());

    private static OutgoingMail Invitation() => InvitationMail.Compose(Deployment.Staging, Address, "Alpha", "Ada Owner", Link);

    private static (ResendMail Mail, PlantedResend Resend) Sender(TimeSpan? timeout = null)
    {
        var resend = new PlantedResend();
        return (new ResendMail(resend, PlantedResend.Secret, timeout ?? ResendMail.Timeout, resend.Clock), resend);
    }

    private static string[] Calls(PlantedResend resend) => [.. resend.Requests.Select(request => $"{request.Method} {request.Address}")];

    private static readonly string[] KeyRead = [$"GET {ResendMail.MetadataToken}", $"GET {PlantedResend.SecretAddress}"];

    private static readonly string Send = $"POST {ResendMail.Emails}";

    /// <summary>
    /// A send: the program's token from the metadata server, with the scope Secret Manager's access
    /// requires; the key's latest version from Secret Manager with that token; Resend's send with
    /// the key, as JSON of the message's fields. A second send uses the key kept.
    /// </summary>
    [Fact]
    public async Task ASendReadsTheKeyOnceAndPostsTheFields()
    {
        var (mail, resend) = Sender();
        using var _ = mail;

        // Each send answers Resend's id of its message.
        Assert.Equal("49a3999c-0ce1-4ea6-ab68-afcd6dc2e701", await mail.SendAsync(Invitation(), Cancel));
        Assert.Equal("49a3999c-0ce1-4ea6-ab68-afcd6dc2e702", await mail.SendAsync(Invitation(), Cancel));

        Assert.Equal([.. KeyRead, Send, Send], Calls(resend));
        Assert.Equal(
            "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/token?scopes=https://www.googleapis.com/auth/cloud-platform",
            ResendMail.MetadataToken
        );
        Assert.Equal(
            "https://secretmanager.googleapis.com/v1/projects/inferno-racing-staging/secrets/resend-api-key/versions/latest:access",
            PlantedResend.SecretAddress
        );
        Assert.Equal("https://api.resend.com/emails", ResendMail.Emails);

        var (metadata, secret, send) = (resend.Requests[0], resend.Requests[1], resend.Requests[2]);
        Assert.Equal(("Google", null, null, ""), (metadata.Flavor, metadata.Authorization, metadata.ContentType, metadata.Body));
        Assert.Equal(("Bearer metadata-token-1", null, null, ""), (secret.Authorization, secret.Flavor, secret.ContentType, secret.Body));
        Assert.Equal(($"Bearer {PlantedResend.FirstKey}", null, "application/json"), (send.Authorization, send.Flavor, send.ContentType));

        var posted = DecodedMail.Of(send.Body);
        Assert.Equal(("Inferno Racing (staging)", Deployment.Staging.SenderAddress, Address), (posted.FromName, posted.FromAddress, posted.To));
        Assert.Equal(InvitationMail.Subject, posted.Subject);
        Assert.Equal(Invitation().Text, posted.Text);
        Assert.Equal(new Dictionary<string, string> { ["Auto-Submitted"] = "auto-generated" }, posted.Headers);
    }

    /// <summary>
    /// Every request says what it is from, the proof's ask of the domains among them: Resend refuses
    /// one that does not (403).
    /// </summary>
    [Fact]
    public async Task EveryRequestCarriesAUserAgent()
    {
        var (mail, resend) = Sender();
        using var _ = mail;

        await mail.SendAsync(Invitation(), Cancel);
        await mail.AskForDomainsAsync(Cancel);

        Assert.Equal([.. KeyRead, Send, $"GET {ResendMail.Domains}"], Calls(resend));
        Assert.All(resend.Requests, request => Assert.Equal(ResendMail.UserAgent, request.UserAgent));
        Assert.Matches("^[A-Za-z0-9.-]+/[0-9.]+$", ResendMail.UserAgent);
    }

    /// <summary>
    /// The program's token goes to Secret Manager and nowhere else, the key to Resend and nowhere
    /// else, and the metadata server is sent no credential at all.
    /// </summary>
    [Fact]
    public async Task TheTokenGoesToSecretManagerAloneAndTheKeyToResendAlone()
    {
        var (mail, resend) = Sender();
        using var _ = mail;

        await mail.SendAsync(Invitation(), Cancel);
        await mail.AskForDomainsAsync(Cancel);

        foreach (var request in resend.Requests)
        {
            var host = new Uri(request.Address).Host;
            var sent = $"{request.Address} {request.Authorization} {request.Body}";
            Assert.Equal(host == "secretmanager.googleapis.com", sent.Contains("metadata-token", StringComparison.Ordinal));
            Assert.Equal(host == "api.resend.com", sent.Contains(PlantedResend.FirstKey, StringComparison.Ordinal));
            Assert.DoesNotContain(PlantedResend.Data(PlantedResend.FirstKey), sent, StringComparison.Ordinal);
            if (host == "metadata.google.internal")
            {
                Assert.Null(request.Authorization);
            }
        }
    }

    /// <summary>
    /// A key replaced since it was read: Resend refuses the one kept (401 or 403); the key is read
    /// once more and the send made again with the new one. A 401 or 403 sent nothing, so the
    /// message goes once.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "validation_error")]
    [InlineData(HttpStatusCode.Forbidden, "restricted_api_key")]
    public async Task AKeyReplacedIsReadOnceMoreAndTheSendMadeAgain(HttpStatusCode status, string name)
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        await mail.SendAsync(Invitation(), Cancel);

        resend.Stored = PlantedResend.SecondKey;
        resend.Live.Remove(PlantedResend.FirstKey);
        resend.Plant = request =>
            request.Address == ResendMail.Emails && request.Authorization == $"Bearer {PlantedResend.FirstKey}"
                ? PlantedResend.Answer(status, $$"""{"statusCode":{{(int)status}},"message":"{{PlantedResend.Words}}","name":"{{name}}"}""")
                : null;
        // The send made again with the new key answers its id too.
        Assert.Equal("49a3999c-0ce1-4ea6-ab68-afcd6dc2e702", await mail.SendAsync(Invitation(), Cancel));
        await mail.SendAsync(Invitation(), Cancel);

        Assert.Equal([.. KeyRead, Send, Send, .. KeyRead, Send, Send], Calls(resend));
        Assert.Equal(
            [$"Bearer {PlantedResend.FirstKey}", $"Bearer {PlantedResend.FirstKey}", $"Bearer {PlantedResend.SecondKey}", $"Bearer {PlantedResend.SecondKey}"],
            resend.Requests.Where(request => request.Address == ResendMail.Emails).Select(request => request.Authorization)
        );
        Assert.Equal("Bearer metadata-token-2", resend.Requests[5].Authorization);
    }

    /// <summary>A key refused that Secret Manager still holds is read once more and not used again: the send fails with the refusal.</summary>
    [Fact]
    public async Task AKeyRefusedAndNotReplacedFailsWithTheRefusal()
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.Live.Clear();

        var failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));

        Assert.Equal([.. KeyRead, Send, .. KeyRead], Calls(resend));
        Assert.Equal((MailStep.Send, (int?)401, "validation_error"), (failed.Step, failed.Status, failed.Code));
        Assert.Equal("mail: the message cannot be said to be sent: Resend answered 401 validation_error", failed.Message);
        Assert.False(failed.MayHaveBeenSent);
        HoldsNoSecret(failed);
    }

    public static readonly TheoryData<HttpStatusCode, string, string?> Refusals = new()
    {
        { HttpStatusCode.BadRequest, """{"statusCode":400,"message":"free text the far end wrote","name":"validation_error"}""", "validation_error" },
        { HttpStatusCode.UnprocessableEntity, """{"statusCode":422,"message":"free text the far end wrote","name":"invalid_parameter"}""", "invalid_parameter" },
        { HttpStatusCode.TooManyRequests, """{"statusCode":429,"message":"free text the far end wrote","name":"daily_quota_exceeded"}""", "daily_quota_exceeded" },
        { HttpStatusCode.TooManyRequests, """{"statusCode":429,"message":"free text the far end wrote","name":"rate_limit_exceeded"}""", "rate_limit_exceeded" },
        { HttpStatusCode.InternalServerError, """{"statusCode":500,"message":"free text the far end wrote","name":"application_error"}""", "application_error" },
        // A message of any kind, or none, leaves the name read.
        { HttpStatusCode.BadRequest, """{"statusCode":400,"message":["free text the far end wrote"],"name":"validation_error"}""", "validation_error" },
        { HttpStatusCode.BadRequest, """{"statusCode":400,"message":{"text":"free text the far end wrote"},"name":"validation_error"}""", "validation_error" },
        { HttpStatusCode.BadRequest, """{"statusCode":400,"message":null,"name":"validation_error"}""", "validation_error" },
        { HttpStatusCode.BadRequest, """{"name":"validation_error"}""", "validation_error" },
        // A name not of the form Resend's have is no code.
        { HttpStatusCode.BadRequest, """{"statusCode":400,"message":"free text the far end wrote","name":"Validation_Error"}""", null },
        { HttpStatusCode.BadRequest, """{"statusCode":400,"message":"free text the far end wrote","name":"free text the far end wrote"}""", null },
        { HttpStatusCode.BadRequest, """{"statusCode":400,"name":"validation-error"}""", null },
        { HttpStatusCode.BadRequest, """{"statusCode":400,"name":""}""", null },
        { HttpStatusCode.BadRequest, """{"statusCode":400,"name":7}""", null },
        { HttpStatusCode.BadRequest, """{"statusCode":400,"name":"a","name":"b"}""", null },
        { HttpStatusCode.BadRequest, """{"statusCode":400,"message":"free text the far end wrote"}""", null },
        { HttpStatusCode.BadRequest, """[{"name":"validation_error"}]""", null },
    };

    /// <summary>
    /// A send refused is its status and Resend's error name and nothing else, and is not tried
    /// again: a quota's 429 among them, for nothing is retried or queued.
    /// </summary>
    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task ARefusalIsTheStatusAndTheNameAndNothingElse(HttpStatusCode status, string body, string? code)
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.Plant = request => request.Address == ResendMail.Emails ? PlantedResend.Answer(status, body) : null;

        var failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));

        Assert.Equal((MailStep.Send, (int?)(int)status, code, false), (failed.Step, failed.Status, failed.Code, failed.KeyNotForSendersDomain));
        Assert.Equal(
            code is null
                ? $"mail: the message cannot be said to be sent: Resend answered {(int)status} with no error code"
                : $"mail: the message cannot be said to be sent: Resend answered {(int)status} {code}",
            failed.Message
        );
        Assert.Equal(status == HttpStatusCode.InternalServerError, failed.MayHaveBeenSent);
        Assert.Equal(1, resend.To(ResendMail.Emails));
        HoldsNoSecret(failed);
    }

    /// <summary>A refusal that is not JSON has no code.</summary>
    [Fact]
    public async Task ARefusalThatIsNotJsonHasNoCode()
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.Plant = request =>
            request.Address == ResendMail.Emails ? PlantedResend.Answer(HttpStatusCode.BadGateway, """{"name":"application_error"}""", "text/html") : null;

        var failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));

        Assert.Equal((502, (string?)null, true), (failed.Status, failed.Code, failed.MayHaveBeenSent));
        HoldsNoSecret(failed);
    }

    /// <summary>
    /// A key tied to another domain, as staging measured it (403 and Resend's words, no name): a
    /// failure like any other in an ordinary send, which reads the key once more as for any 403 and,
    /// the key being the same, sends nothing more. It holds the fact and never the words.
    /// </summary>
    [Fact]
    public async Task AKeyTiedToAnotherDomainIsAFailureThatHoldsTheFactAndNotTheWords()
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.KeyDomain = "example.org";

        var failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));

        Assert.Equal([.. KeyRead, Send, .. KeyRead], Calls(resend));
        Assert.Equal((MailStep.Send, (int?)403, (string?)null, true, false), (failed.Step, failed.Status, failed.Code, failed.KeyNotForSendersDomain, failed.MayHaveBeenSent));
        Assert.Equal("mail: the message cannot be said to be sent: Resend answered 403, refusing the key for the sender's domain", failed.Message);
        HoldsNoSecret(failed);

        // The words name the domain of the message's own sender, never another.
        resend.KeyDomain = PlantedResend.Domain(Deployment.Staging.SenderAddress);
        resend.Plant = request =>
            request.Address == ResendMail.Emails ? PlantedResend.Answer(HttpStatusCode.Forbidden, PlantedResend.KeyNotForDomain("example.org")) : null;
        failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));
        Assert.Equal((403, (string?)null, false), (failed.Status, failed.Code, failed.KeyNotForSendersDomain));
        Assert.Equal("mail: the message cannot be said to be sent: Resend answered 403 with no error code", failed.Message);
        HoldsNoSecret(failed);
    }

    public static readonly TheoryData<string?, string> OddAnswers = new()
    {
        { null, """{"id":"49a3999c-0ce1-4ea6-ab68-afcd6dc2e794"}""" },
        { "text/plain", """{"id":"49a3999c-0ce1-4ea6-ab68-afcd6dc2e794"}""" },
        { "application/json", "{}" },
        { "application/json", """{"id":null}""" },
        { "application/json", """{"id":5}""" },
        { "application/json", """{"id":""}""" },
        { "application/json", """{"id":"49a3999c 0ce1"}""" },
        { "application/json", """{"id":"free text the far end wrote"}""" },
        { "application/json", $$"""{"id":"{{new string('a', 129)}}"}""" },
        { "application/json", """{"id":"a","id":"b"}""" },
        { "application/json", "{\"id\":\"a\"" },
        { "application/json", $$"""{"id":"a","pad":"{{new string('x', StrictJson.MaxBodyBytes)}}"}""" },
    };

    /// <summary>
    /// A 2xx that is not the documented answer fails, as a message that may have been sent; fields
    /// Resend adds are passed over.
    /// </summary>
    [Theory]
    [MemberData(nameof(OddAnswers))]
    public async Task AnAnswerThatIsNotTheDocumentedOneFails(string? mediaType, string body)
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.Plant = request => request.Address == ResendMail.Emails ? PlantedResend.Answer(HttpStatusCode.OK, body, mediaType) : null;

        var failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));

        Assert.Equal((MailStep.Send, (int?)200, (string?)null, true), (failed.Step, failed.Status, failed.Code, failed.MayHaveBeenSent));
        Assert.Equal("mail: the message cannot be said to be sent: Resend answered 200 with what is not the answer it documents", failed.Message);
        HoldsNoSecret(failed);
    }

    [Fact]
    public async Task FieldsResendAddsArePassedOver()
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.Plant = request =>
            request.Address == ResendMail.Emails ? PlantedResend.Answer(HttpStatusCode.OK, """{"object":"email","id":"49a3999c-0ce1-4ea6-ab68-afcd6dc2e794","x":[1]}""") : null;

        Assert.Equal("49a3999c-0ce1-4ea6-ab68-afcd6dc2e794", await mail.SendOnceAsync(Invitation(), Cancel));
    }

    public static readonly TheoryData<string> NotKeys = new(
        "sk_live_0123456789abcdef",
        "re_",
        "RE_abc",
        "re_abc def",
        "re_abc-def",
        "re_abc\n",
        "\nre_abc",
        "re_abcé",
        "free text the far end wrote"
    );

    /// <summary>
    /// What Secret Manager holds must be a key of the form Resend's have and nothing else (no line
    /// end, no space): anything else fails the key's step and nothing is sent.
    /// </summary>
    [Theory]
    [MemberData(nameof(NotKeys))]
    public async Task AValueThatIsNotAKeyIsNeverSent(string stored)
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.Stored = stored;

        var failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));

        Assert.Equal((MailStep.Key, (int?)200, (string?)null), (failed.Step, failed.Status, failed.Code));
        Assert.Equal("mail: the mail key could not be read: Secret Manager answered 200 with what is not the answer it documents", failed.Message);
        Assert.Equal(0, resend.To(ResendMail.Emails));
        Assert.DoesNotContain(stored.Trim(), failed.ToString(), StringComparison.Ordinal);
        HoldsNoSecret(failed);
    }

    [Fact]
    public void AKeyIsAtMostItsLongest()
    {
        Assert.True(ResendMail.IsKey(PlantedResend.FirstKey));
        Assert.True(ResendMail.IsKey("re_" + new string('a', ResendMail.KeyLength - 3)));
        Assert.False(ResendMail.IsKey("re_" + new string('a', ResendMail.KeyLength - 2)));
    }

    public static readonly TheoryData<string> OddSecrets = new(
        """{"name":"projects/1/secrets/resend-api-key/versions/2","payload":{"data":"not base64!"}}""",
        """{"name":"projects/1/secrets/resend-api-key/versions/2","payload":{}}""",
        """{"name":"projects/1/secrets/resend-api-key/versions/2"}""",
        """{"payload":{"data":null}}""",
        """{"payload":{"data":"cmVfYQ==","data":"cmVfYg=="}}"""
    );

    [Theory]
    [MemberData(nameof(OddSecrets))]
    public async Task ASecretManagerAnswerThatIsNotTheDocumentedOneFails(string body)
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.Plant = request => request.Address == PlantedResend.SecretAddress ? PlantedResend.Answer(HttpStatusCode.OK, body) : null;

        var failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));

        Assert.Equal((MailStep.Key, (int?)200), (failed.Step, failed.Status));
        Assert.Equal(0, resend.To(ResendMail.Emails));
    }

    /// <summary>Secret Manager's refusal is the key's step, with its status and Google's error status; never its message.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "PERMISSION_DENIED")]
    [InlineData(HttpStatusCode.NotFound, "NOT_FOUND")]
    [InlineData(HttpStatusCode.BadRequest, "FAILED_PRECONDITION")]
    public async Task ASecretManagerRefusalIsTheKeysStep(HttpStatusCode status, string code)
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.Plant = request =>
            request.Address == PlantedResend.SecretAddress
                ? PlantedResend.Answer(status, $$$"""{"error":{"code":{{{(int)status}}},"message":"{{{PlantedResend.Words}}}","status":"{{{code}}}"}}""")
                : null;

        var failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));

        Assert.Equal((MailStep.Key, (int?)(int)status, code), (failed.Step, failed.Status, failed.Code));
        Assert.Equal($"mail: the mail key could not be read: Secret Manager answered {(int)status} {code}", failed.Message);
        Assert.Equal(0, resend.To(ResendMail.Emails));
        HoldsNoSecret(failed);

        // A key not read is asked for again at the next send.
        resend.Plant = _ => null;
        await mail.SendAsync(Invitation(), Cancel);
        Assert.Equal(1, resend.To(ResendMail.Emails));
    }

    /// <summary>The metadata server's failure is named as its own, and Secret Manager is not asked.</summary>
    [Fact]
    public async Task AMetadataServerFailureIsNamedAsItsOwn()
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.Plant = request => request.Address == ResendMail.MetadataToken ? PlantedResend.Answer(HttpStatusCode.NotFound, "Not Found", "text/html") : null;

        var failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));

        Assert.Equal("mail: the mail key could not be read: the metadata server answered 404 with no error code", failed.Message);
        Assert.Equal([$"GET {ResendMail.MetadataToken}"], Calls(resend));

        resend.Plant = request =>
            request.Address == ResendMail.MetadataToken ? PlantedResend.Answer(HttpStatusCode.OK, """{"access_token":"has a space","expires_in":3599}""") : null;
        failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));
        Assert.Equal("mail: the mail key could not be read: the metadata server answered 200 with what is not the answer it documents", failed.Message);
        HoldsNoSecret(failed);
    }

    /// <summary>
    /// A call has its limit: past it the step fails, saying so, and may have sent; the caller's own
    /// cancellation still cancels. The limit is timed by the planted clock, which moves only once
    /// the call that hangs is held, so the calls before it cannot run out of time first.
    /// </summary>
    [Fact]
    public async Task ACallThatDoesNotAnswerInTimeFails()
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.Hang = request => request.Address == ResendMail.Emails;

        var sending = mail.SendAsync(Invitation(), Cancel);
        await resend.OutwaitAsync(sending, ResendMail.Timeout, Cancel);
        var failed = await Assert.ThrowsAsync<MailFailed>(() => sending);

        Assert.Equal((MailStep.Send, (int?)null, null, false, true), (failed.Step, failed.Status, failed.Code, failed.KeyNotForSendersDomain, failed.MayHaveBeenSent));
        Assert.Equal("mail: the message cannot be said to be sent: Resend did not answer within 10 s", failed.Message);

        var (slow, unread) = Sender();
        using var __ = slow;
        unread.Hang = request => request.Address == PlantedResend.SecretAddress;
        sending = slow.SendAsync(Invitation(), Cancel);
        await unread.OutwaitAsync(sending, ResendMail.Timeout, Cancel);
        failed = await Assert.ThrowsAsync<MailFailed>(() => sending);
        Assert.Equal("mail: the mail key could not be read: Secret Manager did not answer within 10 s", failed.Message);

        // The caller gives up while the clock stands still: its own cancellation, not the limit.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var (patient, hung) = Sender();
        using var ___ = patient;
        hung.Hang = request => request.Address == ResendMail.Emails;
        sending = patient.SendAsync(Invitation(), stop.Token);
        await Task.WhenAny(hung.HeldAsync(Cancel), sending);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
    }

    /// <summary>A far end that cannot be reached is the kind of failure alone, never the exception's words, which name the address asked.</summary>
    [Fact]
    public async Task AFarEndThatCannotBeReachedIsTheKindOfFailureAlone()
    {
        var (mail, resend) = Sender();
        using var _ = mail;
        resend.Throw = request =>
            request.Address == ResendMail.Emails ? new HttpRequestException(HttpRequestError.NameResolutionError, $"No such host for {Address}: {PlantedResend.Words}") : null;

        var failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));

        Assert.Equal("mail: the message cannot be said to be sent: Resend could not be reached (NameResolutionError)", failed.Message);
        Assert.True(failed.MayHaveBeenSent);
        HoldsNoSecret(failed);

        resend.Throw = request => request.Address == ResendMail.Emails ? new IOException(PlantedResend.Words) : null;
        failed = await Assert.ThrowsAsync<MailFailed>(() => mail.SendAsync(Invitation(), Cancel));
        Assert.Equal("mail: the message cannot be said to be sent: Resend broke off while answering", failed.Message);
        HoldsNoSecret(failed);
    }

    /// <summary>The proof's ask of the domains reads nothing of a 2xx answer and says Resend's refusal as its status and name.</summary>
    [Fact]
    public async Task TheDomainsAreAskedWithTheKeyAndNothingOfTheirListIsRead()
    {
        var (mail, resend) = Sender();
        using var _ = mail;

        Assert.Equal(new ResendMail.Asked(401, "restricted_api_key", null), await mail.AskForDomainsAsync(Cancel));
        resend.SendOnly = false;
        Assert.Equal(new ResendMail.Asked(200, null, null), await mail.AskForDomainsAsync(Cancel));
        resend.Hang = request => request.Address == ResendMail.Domains;
        var asking = mail.AskForDomainsAsync(Cancel);
        await resend.OutwaitAsync(asking, ResendMail.Timeout, Cancel);
        Assert.Equal(new ResendMail.Asked(null, null, "Resend did not answer within 10 s"), await asking);

        var asked = resend.Requests.First(request => request.Address == ResendMail.Domains);
        Assert.Equal((HttpMethod.Get, $"Bearer {PlantedResend.FirstKey}", ""), (asked.Method, asked.Authorization, asked.Body));
        Assert.Equal("https://api.resend.com/domains", ResendMail.Domains);
    }

    /// <summary>The network's handler follows no redirect and keeps and sends no cookie.</summary>
    [Fact]
    public void TheNetworksHandlerFollowsNoRedirectAndHoldsNoCookie()
    {
        using var handler = ResendMail.Handler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseCookies);
        Assert.Equal(DecompressionMethods.None, handler.AutomaticDecompression);
        Assert.Equal(TimeSpan.FromSeconds(10), ResendMail.Timeout);
    }

    /// <summary>Where the key is kept, as a program is told it: a secret's resource name, or nothing.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(PlantedResend.SecretName, PlantedResend.SecretName)]
    [InlineData("projects/abcdef/secrets/a", "projects/abcdef/secrets/a")]
    [InlineData("projects/inferno-racing-prod/secrets/Resend_API-key", "projects/inferno-racing-prod/secrets/Resend_API-key")]
    public void AMailKeySecretIsASecretsNameOrNothing(string? value, string? told) =>
        Assert.Equal(told, MailKeySecret.From(name => name == MailKeySecret.Variable ? value : null)?.Name);

    /// <summary>Anything else stops the program: a mistake in the infrastructure, never "no mail key". It goes into a URL's path, so nothing else passes.</summary>
    [Theory]
    [InlineData("resend-api-key")]
    [InlineData("projects/inferno-racing-staging/secrets/resend-api-key/versions/1")]
    [InlineData("projects/inferno-racing-staging/secrets/resend-api-key/versions/latest:access")]
    [InlineData("projects/inferno-racing-staging/secrets/")]
    [InlineData("projects/abcde/secrets/resend-api-key")]
    [InlineData("projects/Inferno-racing-staging/secrets/resend-api-key")]
    [InlineData("projects/inferno-racing-staging-/secrets/resend-api-key")]
    [InlineData("projects/1inferno-racing/secrets/resend-api-key")]
    [InlineData("projects/inferno-racing-staging/secrets/resend api key")]
    [InlineData("projects/inferno-racing-staging/secrets/resend-api-key?alt=media")]
    [InlineData("projects/inferno-racing-staging/secrets/../keys")]
    [InlineData("projects/inferno-racing-staging/secrets/resend-api-key\n")]
    [InlineData("https://secretmanager.googleapis.com/v1/projects/inferno-racing-staging/secrets/resend-api-key")]
    public void AMailKeySecretThatIsNotASecretsNameStopsTheProgram(string value) =>
        Assert.Equal(
            "MAIL_KEY_SECRET is set and is not a secret's resource name (projects/PROJECT/secrets/SECRET).",
            Assert.Throws<InvalidOperationException>(() => MailKeySecret.From(name => name == MailKeySecret.Variable ? value : null)).Message
        );

    /// <summary>What a failure must never hold: the address, the link, the key and its data, the token, and what the far end wrote.</summary>
    private static readonly string[] Secrets =
    [
        Address,
        Link.Fragment,
        PlantedResend.FirstKey,
        PlantedResend.SecondKey,
        PlantedResend.Data(PlantedResend.FirstKey),
        PlantedResend.Data(PlantedResend.SecondKey),
        "metadata-token",
        PlantedResend.Words,
        "Alpha",
        ResendMail.KeyNotAuthorizedFor.TrimEnd(),
        "restricted to only send",
    ];

    /// <summary>
    /// The failure holds no secret in its message, as text, or in what a host's log writes of it
    /// (every line, the exception's text included).
    /// </summary>
    private static void HoldsNoSecret(MailFailed failed)
    {
        using var log = new EveryLogLine();
        log.CreateLogger("InfernoCloud.SignIn.Mail").LogError(failed, "The mail was not sent: {Why}", failed.Message);

        foreach (var text in log.Lines.Select(line => line.Message).Append(failed.Message).Append(failed.ToString()))
        {
            foreach (var secret in Secrets)
            {
                Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.Null(failed.InnerException);
    }
}
