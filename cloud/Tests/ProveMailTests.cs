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

    private static string Production => PlantedResend.Domain(Deployment.Production.SenderAddress);

    private static string Staging => PlantedResend.Domain(Deployment.Staging.SenderAddress);

    private static string StagingOnly => Tied(403, "validation_error");

    /// <summary>(c)'s line where Resend refused production's sender with <paramref name="status"/> and <paramref name="name"/>.</summary>
    private static string Tied(int status, string? name) =>
        $"prove-mail: (c) the key is tied to staging's domain: Resend refused a message from production's sender ({Production}): {status} {name}, as it must. "
        + $"A refusal proves the tie only where the other domain is verified in the same Resend account, as both are: a key tied to the subdomain {Staging} "
        + $"was refused its parent domain {Production}.";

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
        var exit = await ProveMailCommand.RunAsync(
            arguments ?? [Address],
            deployment ?? Deployment.Staging,
            told ? PlantedResend.Secret : null,
            key =>
            {
                made = true;
                return new ResendMail(resend, key, TimeSpan.FromSeconds(1));
            },
            output,
            Cancel
        );
        var said = output.ToString();
        var lines = said.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        foreach (var secret in new[] { Address, PlantedResend.FirstKey, PlantedResend.SecondKey, PlantedResend.Data(PlantedResend.FirstKey), "metadata-token", PlantedResend.Words })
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
        var run = await RunAsync(resend => resend.Verified.Add(Production));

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

    /// <summary>(c) holds for any refusal with an error name but a quota's; anything else is not a proof, and (a) is not tried.</summary>
    [Theory]
    [InlineData(422, "validation_error", true)]
    [InlineData(403, "invalid_permission", true)]
    [InlineData(429, "daily_quota_exceeded", false)]
    [InlineData(500, "application_error", false)]
    [InlineData(403, null, false)]
    public async Task CHoldsForARefusalAndForNothingElse(int status, string? name, bool holds)
    {
        var run = await RunAsync(resend =>
            resend.Plant = request =>
                request.Address != ResendMail.Emails ? null
                : name is null ? PlantedResend.Answer((HttpStatusCode)status, PlantedResend.Words, "text/plain")
                : PlantedResend.Answer((HttpStatusCode)status, $$"""{"statusCode":{{status}},"message":"{{PlantedResend.Words}}","name":"{{name}}"}""")
        );

        Assert.Equal([Header, KeyRead, SendOnly], run.Lines[..3]);
        if (holds)
        {
            Assert.Equal(Tied(status, name), run.Lines[3]);
            // The same answer refuses (a), which then fails.
            Assert.Equal(
                [$"prove-mail: (a) the test message: not sent: mail: the message cannot be said to be sent: Resend answered {status} {name}.", DoesNotWork],
                run.Lines[4..]
            );
            Assert.Equal(2, run.Posted.Length);
        }
        else
        {
            var answered = name is null ? $"Resend answered {status} with no error code" : $"Resend answered {status} {name}";
            Assert.Equal(
                [
                    $"prove-mail: (c) the key is tied to staging's domain: not proved: mail: the message cannot be said to be sent: {answered}.",
                    "prove-mail: (a): not tried, since (c) was not proved.",
                    DoesNotWork,
                ],
                run.Lines[3..]
            );
            Assert.Single(run.Posted);
        }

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
