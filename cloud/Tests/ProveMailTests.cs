using System.Net;
using System.Text.Json;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// <c>prove-mail</c>, TEMPORARY (#434, slice 5) against <see cref="PlantedResend"/>: the key read,
/// then (b), (c) and (a) in that order, a line each and a result; a key that can do more than send,
/// or send from another domain, said loudly and sending nothing more; staging's alone; never the
/// address, the key or a token in what it prints.
/// </summary>
public sealed class ProveMailTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Address = "ada@example.com";

    private const string Header = "prove-mail: TEMPORARY (#434, slice 5): what staging's mail key can do, step by step: (b), (c), then (a).";
    private const string KeyRead = "prove-mail: the key: read from Secret Manager, of the form a Resend key has.";
    private const string SendOnly = "prove-mail: (b) the key may only send: Resend refused it the account's domains (401 restricted_api_key), as it must.";
    private const string Works = "prove-mail: result: every step held: staging's key sends, from staging's domain alone, and does nothing else.";
    private const string DoesNotWork = "prove-mail: result: not every step held.";

    /// <summary>
    /// The limit each call of a run is given. The planted clock that times it moves only past a call
    /// that hangs, so no call that is answered can run out of time.
    /// </summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    private static string Production => PlantedResend.Domain(Deployment.Production.SenderAddress);

    private static string Staging => PlantedResend.Domain(Deployment.Staging.SenderAddress);

    /// <summary>(c)'s line where it holds.</summary>
    private static string StagingOnly =>
        $"prove-mail: (c) the key is tied to staging's domain: Resend refused a message from production's sender ({Production}): 403, in the words it has "
        + $"for a key that is not authorized for that domain, as it must. A key tied to the subdomain {Staging} was refused its parent domain {Production}.";

    /// <summary>(c)'s line where it is not proved: Resend's answer as the failure says it.</summary>
    private static string NotTied(string answered) =>
        $"prove-mail: (c) the key is tied to staging's domain: not proved: mail: the message cannot be said to be sent: {answered}, where a key tied to "
        + "staging's domain is refused with 403 in the words Resend has for a key that is not authorized for the sender's domain.";

    private sealed record Run(int Exit, string[] Lines, PlantedResend Resend, bool Made)
    {
        /// <summary>The senders of the messages posted to Resend, in order.</summary>
        public string[] Posted =>
        [
            .. Resend
                .Requests.Where(request => request.Address == ResendMail.Emails)
                .Select(request => JsonDocument.Parse(request.Body).RootElement.GetProperty("from").GetString()!),
        ];
    }

    private static async Task<Run> RunAsync(Action<PlantedResend>? plant = null, Deployment? deployment = null, string[]? arguments = null, bool told = true)
    {
        var resend = new PlantedResend();
        plant?.Invoke(resend);
        var made = false;
        await using var output = new StringWriter();
        var running = ProveMailCommand.RunAsync(
            arguments ?? [Address],
            deployment ?? Deployment.Staging,
            told ? PlantedResend.Secret : null,
            key =>
            {
                made = true;
                return new ResendMail(resend, key, Limit, resend.Clock);
            },
            output,
            Cancel
        );
        await resend.OutwaitAsync(running, Limit, Cancel);
        var exit = await running;
        var said = output.ToString();
        var lines = said.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        // Resend's words ("This API key is …", in every refusal planted) are never printed either.
        foreach (var secret in new[] { Address, PlantedResend.FirstKey, PlantedResend.SecondKey, PlantedResend.Data(PlantedResend.FirstKey), "metadata-token", PlantedResend.Words, "API key" })
        {
            Assert.DoesNotContain(secret, said, StringComparison.OrdinalIgnoreCase);
        }

        return new Run(exit, lines, resend, made);
    }

    /// <summary>
    /// A send-only key restricted to staging's domain: the key is read, Resend refuses it the
    /// domains (b) and a message from production's sender (c), and takes the test message from
    /// staging's (a), whose id is printed. Every step holds and the run ends with 0.
    /// </summary>
    [Fact]
    public async Task AWorkingKeySendsFromStagingAloneAndDoesNothingElse()
    {
        var run = await RunAsync();

        Assert.Equal(
            [
                Header,
                KeyRead,
                SendOnly,
                StagingOnly,
                $"prove-mail: (a) the test message: accepted from staging's sender ({Staging}); Resend's id: 49a3999c-0ce1-4ea6-ab68-afcd6dc2e701.",
                Works,
            ],
            run.Lines
        );
        Assert.Equal(0, run.Exit);
        Assert.Equal(
            [
                $"GET {ResendMail.MetadataToken}",
                $"GET {PlantedResend.SecretAddress}",
                $"GET {ResendMail.Domains}",
                $"POST {ResendMail.Emails}",
                $"POST {ResendMail.Emails}",
            ],
            run.Resend.Requests.Select(request => $"{request.Method} {request.Address}")
        );
        Assert.Equal(
            [$"\"Inferno Racing\" <{Deployment.Production.SenderAddress}>", $"\"Inferno Racing (staging)\" <{Deployment.Staging.SenderAddress}>"],
            run.Posted
        );

        // Both carry the header, as the bytes posted, the refused one too (Resend's log of a refused
        // request does not show it).
        Assert.All(run.Resend.Requests[^2..], request => Assert.EndsWith(""","headers":{"Auto-Submitted":"auto-generated"}}""", request.Body, StringComparison.Ordinal));

        // The test message holds no link, and both are to the address given.
        var test = DecodedMail.Of(run.Resend.Requests[^1].Body);
        Assert.Equal((Address, ProveMailCommand.Subject), (test.To, test.Subject));
        Assert.Equal(ProveMailCommand.Text + "\n", test.Text);
        Assert.DoesNotContain("http", test.Text, StringComparison.Ordinal);
        Assert.Equal(Address, DecodedMail.Of(run.Resend.Requests[^2].Body).To);
    }

    /// <summary>The longest plain address is mailed to as it is.</summary>
    [Fact]
    public async Task TheLongestPlainAddressIsMailedTo()
    {
        var run = await RunAsync(arguments: [MailTests.Longest]);

        Assert.Equal(0, run.Exit);
        Assert.Equal(MailTests.Longest, DecodedMail.Of(run.Resend.Requests[^1].Body).To);
    }

    /// <summary>A key with more than sending access is said loudly at (b), and nothing is sent.</summary>
    [Fact]
    public async Task AKeyThatCanDoMoreThanSendIsSaidLoudlyAndSendsNothing()
    {
        var run = await RunAsync(resend => resend.SendOnly = false);

        Assert.Equal(1, run.Exit);
        Assert.Equal(Header, run.Lines[0]);
        Assert.Equal(KeyRead, run.Lines[1]);
        Assert.StartsWith("prove-mail: (b) !!! this key can do more than send: Resend listed the account's domains with it (200). ", run.Lines[2]);
        Assert.Equal(["prove-mail: (c), (a): not tried, since (b) failed.", DoesNotWork], run.Lines[3..]);
        Assert.Equal(0, run.Resend.To(ResendMail.Emails));
    }

    /// <summary>
    /// Any answer to (b) but the one a send-only key gets is not a proof: another refusal (an
    /// invalid key's), Resend's own failure, a quota, no error name, no answer. Nothing is sent.
    /// </summary>
    [Theory]
    [InlineData(400, "validation_error", "Resend answered 400 validation_error")]
    [InlineData(401, "validation_error", "Resend answered 401 validation_error")]
    [InlineData(403, "restricted_api_key", "Resend answered 403 restricted_api_key")]
    [InlineData(429, "rate_limit_exceeded", "Resend answered 429 rate_limit_exceeded")]
    [InlineData(500, "application_error", "Resend answered 500 application_error")]
    [InlineData(401, null, "Resend answered 401 with no error name")]
    [InlineData(0, null, "Resend did not answer within 1 s")]
    public async Task AnyOtherAnswerToBIsNotAProofAndSendsNothing(int status, string? name, string answered)
    {
        var run = await RunAsync(resend =>
        {
            resend.Hang = request => status == 0 && request.Address == ResendMail.Domains;
            resend.Plant = request =>
                request.Address != ResendMail.Domains ? null
                : name is null ? PlantedResend.Answer((HttpStatusCode)status, "unauthorized", "text/plain")
                : PlantedResend.Answer((HttpStatusCode)status, $$"""{"statusCode":{{status}},"message":"{{PlantedResend.Words}}","name":"{{name}}"}""");
        });

        Assert.Equal(1, run.Exit);
        Assert.Equal(
            [
                Header,
                KeyRead,
                $"prove-mail: (b) the key may only send: not proved: {answered}, where a send-only key is refused with 401 restricted_api_key.",
                "prove-mail: (c), (a): not tried, since (b) was not proved.",
                DoesNotWork,
            ],
            run.Lines
        );
        Assert.Equal(0, run.Resend.To(ResendMail.Emails));
    }

    /// <summary>A key that sends from production's domain is said loudly at (c), and the test message is not sent.</summary>
    [Fact]
    public async Task AKeyThatSendsFromAnotherDomainIsSaidLoudlyAndSendsNothingMore()
    {
        var run = await RunAsync(resend => resend.KeyDomain = null);

        Assert.Equal(1, run.Exit);
        Assert.Equal([Header, KeyRead, SendOnly], run.Lines[..3]);
        Assert.StartsWith($"prove-mail: (c) !!! this key can send from another domain: Resend accepted a message from production's sender ({Production}). ", run.Lines[3]);
        Assert.Equal(["prove-mail: (a): not tried, since (c) failed.", DoesNotWork], run.Lines[4..]);
        Assert.Equal([$"\"Inferno Racing\" <{Deployment.Production.SenderAddress}>"], run.Posted);
    }

    /// <summary>A 2xx to (c) whose body is not the documented one may still have been sent: it is said loudly too.</summary>
    [Fact]
    public async Task A2xxToCWithAnOddAnswerIsSaidLoudlyToo()
    {
        var run = await RunAsync(resend =>
            resend.Plant = request => request.Address == ResendMail.Emails ? PlantedResend.Answer(HttpStatusCode.Accepted, """{"queued":true}""") : null
        );

        Assert.Equal(1, run.Exit);
        Assert.StartsWith($"prove-mail: (c) !!! this key can send from another domain: Resend answered 202 to a message from production's sender ({Production}). ", run.Lines[3]);
        Assert.Equal(["prove-mail: (a): not tried, since (c) failed.", DoesNotWork], run.Lines[4..]);
        Assert.Single(run.Posted);
    }

    /// <summary>The words of the refusal that (c) holds on, for production's sender.</summary>
    private static string NotAuthorizedForProduction => ResendMail.KeyNotAuthorizedFor + Production;

    public static readonly TheoryData<string> TheRefusal = new(
        $$$"""{"statusCode":403,"message":"{{{NotAuthorizedForProduction}}}","added":{"a":[1]}}""",
        $$"""{"name":null,"message":"{{NotAuthorizedForProduction}}"}"""
    );

    /// <summary>
    /// (c) holds on Resend's words for a key not authorized for the sender's domain with no name
    /// (absent or null), whatever members are added beside them; the test message is then sent.
    /// </summary>
    [Theory]
    [MemberData(nameof(TheRefusal))]
    public async Task CHoldsOnTheWordsForAKeyNotAuthorizedWhateverIsAddedBesideThem(string body)
    {
        var run = await RunAsync(resend =>
            resend.Plant = request =>
                request.Address == ResendMail.Emails && request.Body.Contains(Deployment.Production.SenderAddress, StringComparison.Ordinal)
                    ? PlantedResend.Answer(HttpStatusCode.Forbidden, body)
                    : null
        );

        Assert.Equal([Header, KeyRead, SendOnly, StagingOnly], run.Lines[..4]);
        Assert.Equal(0, run.Exit);
        Assert.Equal(2, run.Posted.Length);
    }

    public static readonly TheoryData<int, string, string, string> NotTheRefusal = new()
    {
        // What a domain not verified in the account gets, as Resend's errors page gives it.
        {
            403,
            $$"""{"statusCode":403,"message":"The {{Production}} domain is not verified: {{PlantedResend.Words}}","name":"validation_error"}""",
            "application/json",
            "Resend answered 403 validation_error"
        },
        // A name beside the right words: not the shape measured, which has none.
        { 403, $$"""{"name":"validation_error","message":"{{NotAuthorizedForProduction}}"}""", "application/json", "Resend answered 403 validation_error" },
        { 403, $$"""{"name":"invalid_access","message":"{{NotAuthorizedForProduction}}","statusCode":403}""", "application/json", "Resend answered 403 invalid_access" },
        // A name not of the form Resend's have is no code, and is still a name beside the words.
        { 403, $$"""{"name":"","message":"{{NotAuthorizedForProduction}}"}""", "application/json", "Resend answered 403 with no error code" },
        { 403, $$"""{"name":"Validation_Error","message":"{{NotAuthorizedForProduction}}"}""", "application/json", "Resend answered 403 with no error code" },
        { 403, $$"""{"name":7,"message":"{{NotAuthorizedForProduction}}"}""", "application/json", "Resend answered 403 with no error code" },
        // The words for another domain: staging's own, another, the apex of another.
        { 403, PlantedResend.KeyNotForDomain(Staging), "application/json", "Resend answered 403 with no error code" },
        { 403, PlantedResend.KeyNotForDomain("example.org"), "application/json", "Resend answered 403 with no error code" },
        { 403, PlantedResend.KeyNotForDomain($"x{Production}"), "application/json", "Resend answered 403 with no error code" },
        // The words a character off, or in another case.
        { 403, $$"""{"message":"{{NotAuthorizedForProduction}}."}""", "application/json", "Resend answered 403 with no error code" },
        { 403, $$"""{"message":"{{NotAuthorizedForProduction}} "}""", "application/json", "Resend answered 403 with no error code" },
        { 403, $$"""{"message":"{{NotAuthorizedForProduction.Replace("emails", "email", StringComparison.Ordinal)}}"}""", "application/json", "Resend answered 403 with no error code" },
        { 403, $$"""{"message":"{{NotAuthorizedForProduction.ToLowerInvariant()}}"}""", "application/json", "Resend answered 403 with no error code" },
        { 403, $$"""{"message":"{{ResendMail.KeyNotAuthorizedFor + Production.ToUpperInvariant()}}"}""", "application/json", "Resend answered 403 with no error code" },
        // No words, words not as JSON, the words twice, the words in a list.
        { 403, "", "application/json", "Resend answered 403 with no error code" },
        { 403, "{}", "application/json", "Resend answered 403 with no error code" },
        { 403, """{"message":null}""", "application/json", "Resend answered 403 with no error code" },
        { 403, $$"""{"message":"{{NotAuthorizedForProduction}}"}""", "text/plain", "Resend answered 403 with no error code" },
        { 403, NotAuthorizedForProduction, "text/plain", "Resend answered 403 with no error code" },
        { 403, $$"""{"message":"{{NotAuthorizedForProduction}}","message":"{{NotAuthorizedForProduction}}"}""", "application/json", "Resend answered 403 with no error code" },
        { 403, $$"""[{"message":"{{NotAuthorizedForProduction}}"}]""", "application/json", "Resend answered 403 with no error code" },
        // The right words under another status.
        { 401, $$"""{"message":"{{NotAuthorizedForProduction}}"}""", "application/json", "Resend answered 401 with no error code" },
        { 422, $$"""{"message":"{{NotAuthorizedForProduction}}"}""", "application/json", "Resend answered 422 with no error code" },
        // Any other refusal, a quota, Resend's own failure, no answer.
        { 422, $$"""{"statusCode":422,"message":"{{PlantedResend.Words}}","name":"validation_error"}""", "application/json", "Resend answered 422 validation_error" },
        { 400, $$"""{"statusCode":400,"message":"{{PlantedResend.Words}}","name":"invalid_from_address"}""", "application/json", "Resend answered 400 invalid_from_address" },
        { 429, $$"""{"statusCode":429,"message":"{{PlantedResend.Words}}","name":"daily_quota_exceeded"}""", "application/json", "Resend answered 429 daily_quota_exceeded" },
        { 500, $$"""{"statusCode":500,"message":"{{PlantedResend.Words}}","name":"application_error"}""", "application/json", "Resend answered 500 application_error" },
        { 0, "", "application/json", "Resend did not answer within 1 s" },
    };

    /// <summary>
    /// Any other answer to (c) is not a proof: it is said with Resend's status and name where it
    /// has one, never its words, and (a) is not tried.
    /// </summary>
    [Theory]
    [MemberData(nameof(NotTheRefusal))]
    public async Task CIsNotProvedOnAnyOtherAnswer(int status, string body, string mediaType, string answered)
    {
        var run = await RunAsync(resend =>
        {
            resend.Hang = request => status == 0 && request.Address == ResendMail.Emails;
            resend.Plant = request => request.Address == ResendMail.Emails ? PlantedResend.Answer((HttpStatusCode)status, body, mediaType) : null;
        });

        Assert.Equal(
            [Header, KeyRead, SendOnly, NotTied(answered), "prove-mail: (a): not tried, since (c) was not proved.", DoesNotWork],
            run.Lines
        );
        Assert.Equal(1, run.Exit);
        Assert.Equal([$"\"Inferno Racing\" <{Deployment.Production.SenderAddress}>"], run.Posted);
    }

    /// <summary>A key and a domain as Resend's errors page has them: production's domain not verified in the account is a 403 <c>validation_error</c>, and not a proof.</summary>
    [Fact]
    public async Task ADomainNotVerifiedIsNotAProof()
    {
        var run = await RunAsync(resend => resend.Verified.Remove(Production));

        Assert.Equal(NotTied("Resend answered 403 validation_error"), run.Lines[3]);
        Assert.Equal(1, run.Exit);
    }

    /// <summary>A test message refused at (a) is said, with Resend's status and name, and the run fails.</summary>
    [Fact]
    public async Task ATestMessageRefusedIsSaid()
    {
        var run = await RunAsync(resend =>
            resend.Plant = request =>
                request.Address == ResendMail.Emails && request.Body.Contains(Deployment.Staging.SenderAddress, StringComparison.Ordinal)
                    ? PlantedResend.Answer(HttpStatusCode.TooManyRequests, $$"""{"statusCode":429,"message":"{{PlantedResend.Words}}","name":"daily_quota_exceeded"}""")
                    : null
        );

        Assert.Equal(
            [
                Header,
                KeyRead,
                SendOnly,
                StagingOnly,
                "prove-mail: (a) the test message: not sent: mail: the message cannot be said to be sent: Resend answered 429 daily_quota_exceeded.",
                DoesNotWork,
            ],
            run.Lines
        );
        Assert.Equal(1, run.Exit);
    }

    /// <summary>A key that cannot be read stops the run before Resend is asked anything.</summary>
    [Fact]
    public async Task AKeyThatCannotBeReadStopsTheRunBeforeResendIsAsked()
    {
        var run = await RunAsync(resend =>
            resend.Plant = request =>
                request.Address == PlantedResend.SecretAddress
                    ? PlantedResend.Answer(HttpStatusCode.Forbidden, $$$"""{"error":{"code":403,"message":"{{{PlantedResend.Words}}}","status":"PERMISSION_DENIED"}}""")
                    : null
        );

        Assert.Equal(
            [
                Header,
                "prove-mail: the key: not read: mail: the mail key could not be read: Secret Manager answered 403 PERMISSION_DENIED.",
                "prove-mail: (b), (c), (a): not tried, since the key was not read.",
                DoesNotWork,
            ],
            run.Lines
        );
        Assert.Equal(1, run.Exit);
        Assert.Equal(0, run.Resend.Requests.Count(request => request.Address.StartsWith("https://api.resend.com/", StringComparison.Ordinal)));
    }

    /// <summary>With no secret told, nothing is asked of anyone and no sender is made.</summary>
    [Fact]
    public async Task WithNoKeyToldNothingIsAsked()
    {
        var run = await RunAsync(told: false);

        Assert.Equal(
            [
                Header,
                "prove-mail: the key: not told: this environment has no MAIL_KEY_SECRET.",
                "prove-mail: (b), (c), (a): not tried, since the key was not told.",
                DoesNotWork,
            ],
            run.Lines
        );
        Assert.Equal(1, run.Exit);
        Assert.False(run.Made);
        Assert.Empty(run.Resend.Requests);
    }

    /// <summary>Anywhere but staging, or told no environment, it refuses before making a sender or asking anything.</summary>
    [Fact]
    public async Task OutsideStagingItRefusesBeforeAnything()
    {
        Deployment?[] elsewhere =
        [
            null,
            Deployment.Production,
#if DEBUG
            Deployment.Local,
#endif
        ];
        foreach (var deployment in elsewhere)
        {
            var resend = new PlantedResend();
            var made = false;
            await using var output = new StringWriter();
            var exit = await ProveMailCommand.RunAsync(
                [Address],
                deployment,
                PlantedResend.Secret,
                key =>
                {
                    made = true;
                    return new ResendMail(resend, key, ResendMail.Timeout);
                },
                output,
                Cancel
            );

            Assert.Equal(1, exit);
            Assert.StartsWith(
                "prove-mail: refused: the proof of mail is run in staging only;",
                Assert.Single(output.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'))
            );
            Assert.False(made);
            Assert.Empty(resend.Requests);
        }
    }

    [Theory]
    [InlineData("ada@example.com\r\nBcc: eve@example.com")]
    [InlineData("Ada <ada@example.com>")]
    [InlineData("ada")]
    public async Task AnAddressThatIsNotPlainIsRefusedBeforeAnything(string address)
    {
        var run = await RunAsync(arguments: [address]);

        Assert.Equal(1, run.Exit);
        Assert.StartsWith("prove-mail: refused: the address is not a plain one", Assert.Single(run.Lines));
        Assert.False(run.Made);
    }

    public static readonly TheoryData<string[]> NotItsArguments = new([], [Address, "bo@example.com"], [Address, "--force"]);

    [Theory]
    [MemberData(nameof(NotItsArguments))]
    public async Task AnythingButOneAddressIsTheUsage(string[] arguments)
    {
        var run = await RunAsync(arguments: arguments);

        Assert.Equal(2, run.Exit);
        Assert.Equal(["usage: prove-mail ADDRESS"], run.Lines);
        Assert.False(run.Made);
    }

    /// <summary>The program starts the command by its name.</summary>
    [Fact]
    public void TheProgramRunsTheCommandByItsName()
    {
        // The tests' environment names none, so the command refuses before anything.
        Assert.Null(Deployment.FromEnvironment());
        Assert.Null(MailKeySecret.FromEnvironment());
        Assert.Equal(2, SignInService.Main(["prove-mail"]));
        Assert.Equal(1, SignInService.Main(["prove-mail", Address]));
    }
}
