using System.Net;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using InfernoCloud.Client;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.TestTool;

namespace InfernoCloud.Tests;

// Staging's test tool (#978) without a service: where it can go, what it waits for, what a failure says, its file,
// and the token it has gcloud sign. What it does with the services is in TestToolFixtureTests.
public sealed class TestToolTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("test-tool-");

    public void Dispose() => folder.Delete(recursive: true);

    private sealed class Planted(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Calls++;
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static Task<Hidden> Signed(CancellationToken cancel) => Task.FromResult(new Hidden("signed"));

    private static Task<BrowserVisit> NoBrowser(Hidden link, string? file, CancellationToken cancel) => throw new InvalidOperationException("no browser is started");

    private async Task<(int Exit, string Output, string Errors)> RunAsync(HttpMessageHandler handler, params string[] args)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        var exit = await TestToolProgram.RunAsync(["--file", Path.Combine(folder.FullName, "users.json"), .. args], handler, Signed, NoBrowser, output, errors, TimeProvider.System, Cancel);
        return (exit, output.ToString(), errors.ToString());
    }

    private static List<string> Literals(Assembly assembly)
    {
        using var image = new PEReader(File.OpenRead(assembly.Location));
        var metadata = image.GetMetadataReader();
        List<string> literals = [];
        for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = metadata.GetNextHandle(handle))
        {
            literals.Add(metadata.GetUserString(handle));
        }

        return literals;
    }

    [Fact]
    public void TheBuildHoldsStagingsAddressesAndNoOther()
    {
        Assert.Equal(
            (Deployment.Staging.WebOrigin, Deployment.Staging.SignInOrigin, Deployment.Staging.MasterOrigin, TestAddresses.Domain),
            (Staging.WebOrigin, Staging.SignInOrigin, Staging.MasterOrigin, Staging.TestDomain)
        );
        Assert.Equal(Staging.WebOrigin, Inferno.Uploader.UploaderEnvironment.AppOrigin);

        var tool = Literals(typeof(Staging).Assembly);
        Assert.Contains(tool, literal => literal.StartsWith(Staging.WebOrigin, StringComparison.Ordinal));
        string[] stagings = [Staging.WebOrigin, Staging.SignInOrigin, Staging.MasterOrigin];
        Assert.DoesNotContain(
            tool.Concat(Literals(typeof(ServiceClient).Assembly)),
            literal => (literal.Contains("://", StringComparison.Ordinal) || literal.Contains("inferno.racing", StringComparison.Ordinal) || literal.Contains(".run.app", StringComparison.Ordinal))
                && !stagings.Any(origin => literal == origin || literal.StartsWith(origin + "/", StringComparison.Ordinal))
        );
    }

    [Theory]
    [InlineData(2, "--web-origin", "https://inferno.racing", "fixture")]
    [InlineData(2, "fixture", "production")]
    [InlineData(1, "enrol", "ada@example.com")]
    [InlineData(1, "recover", "ada@sub.inferno.invalid")]
    [InlineData(1, "make-team", "Alpha", "Ada Owner", "ada@example.com")]
    public async Task NoArgumentTakesItToAnotherPlaceOrAnotherAddress(int exit, params string[] args)
    {
        var handler = new Planted(_ => throw new InvalidOperationException("nothing is sent"));

        Assert.Equal(exit, (await RunAsync(handler, args)).Exit);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData("https://inferno.racing/invited#0193a1b2-0000-7000-8000-000000000001.secret")]
    [InlineData("https://staging.inferno.racing.example/invited#0193a1b2-0000-7000-8000-000000000001.secret")]
    [InlineData("https://auth.staging.inferno.racing/recovery#secret")]
    public async Task ALinkThatIsNotStagingsInvitationIsNotOpened(string link)
    {
        var handler = new Planted(request => Json(HttpStatusCode.OK, request.RequestUri!.AbsolutePath == "/api/held-link" ? $$"""{"link":"{{link}}"}""" : "{}"));

        var (exit, _, errors) = await RunAsync(handler, "enrol", "ada@inferno.invalid");

        Assert.Equal((1, 2), (exit, handler.Calls));
        Assert.DoesNotContain("secret", errors, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnActionThatMadeNoTeamEndsTheRunWithItsOutcome()
    {
        const string Refused = "make-team: refused: this environment has made 6 invitations in the UTC day. Nothing is made.";
        var id = Guid.CreateVersion7();
        var handler = new Planted(request =>
            Json(
                HttpStatusCode.OK,
                request.RequestUri!.AbsolutePath switch
                {
                    "/api/actions/make-team" => $$"""{"action":"{{id}}","sentence":"Make it.","confirmation":"secret"}""",
                    "/api/actions/approve" => """{"approved":true,"started":true}""",
                    "/api/actions" => $$"""{"actions":[{"id":"{{id}}","outcome":"{{Refused}}"}],"supportList":[]}""",
                    _ => "{}",
                }
            )
        );

        Assert.Equal((1, "", $"No team was made by action {id}: {Refused}{Environment.NewLine}"), await RunAsync(handler, "make-team", "Alpha", "Ada Owner"));
    }

    private static async Task<(string? Said, TimeSpan Waited)> BeginAsync(HttpMessageHandler handler)
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var begun = new SignInCalls(new ServiceClient("The service", Staging.SignInOrigin, handler, clock)).BeginSignInAsync(Cancel);
        while (!begun.IsCompleted)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }

        var failed = await Record.ExceptionAsync(() => begun);
        return (failed is null ? null : Assert.IsType<ServiceFailure>(failed).Message, clock.GetUtcNow() - DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public async Task ABusyServiceIsAskedAgainAndGivenUpAfterTheLongestWait()
    {
        var turns = 0;
        var clears = new Planted(_ =>
            turns++ < 2 ? Json(HttpStatusCode.ServiceUnavailable, """{"error":"busy"}""") : Json(HttpStatusCode.OK, $$"""{"ceremony":"{{Guid.Empty}}","options":{} }""")
        );
        var (said, waited) = await BeginAsync(clears);
        Assert.Equal((null, 3), (said, clears.Calls));
        Assert.True(waited >= TimeSpan.FromSeconds(3));

        var never = new Planted(_ => Json(HttpStatusCode.ServiceUnavailable, """{"error":"busy"}"""));
        (said, _) = await BeginAsync(never);
        Assert.Equal("The service answered 503 (busy), and was given up after 31 s of waiting, at /api/sign-in/begin.", said);
        Assert.Equal(6, never.Calls);
    }

    [Fact]
    public async Task TheTimeAnAnswerNamesIsWaited()
    {
        var turns = 0;
        var handler = new Planted(_ =>
        {
            var answer = turns++ == 0 ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) : Json(HttpStatusCode.OK, $$"""{"ceremony":"{{Guid.Empty}}","options":{} }""");
            answer.Headers.TryAddWithoutValidation("Retry-After", "20");
            return answer;
        });

        var (said, waited) = await BeginAsync(handler);

        Assert.Equal((null, 2), (said, handler.Calls));
        Assert.True(waited >= TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":"not-now"}""", "answered 429 (not-now): a limit of the day, the team or the address is reached, or the person cannot be invited now")]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"error":"unavailable"}""", "answered 503 (unavailable)")]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"the-pass-secret"}""", "answered 400")]
    [InlineData(HttpStatusCode.OK, """{"pass":"the-pass-secret"}""", "answered with something else than the route's JSON")]
    public async Task AnyOtherAnswerEndsTheCallAndNothingOfItsTextIsSaid(HttpStatusCode status, string body, string expected)
    {
        var handler = new Planted(_ => Json(status, body));

        Assert.Equal($"The service {expected}, at /api/sign-in/begin.", (await BeginAsync(handler)).Said);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public void ARecordThatHoldsASecretDoesNotSayIt() =>
        Assert.DoesNotContain("secret", new TeamPass(Guid.Empty, Guid.Empty, "owner", new Hidden("secret")).ToString(), StringComparison.Ordinal);

    [Fact]
    public void TheFileIsTheUsersAloneAndOneThatOthersCanReadIsRefused()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const string Address = "ada@inferno.invalid";
        var path = Path.Combine(folder.FullName, "made", "users.json");
        var passkey = new SoftAuthenticator();
        using var options = JsonDocument.Parse("""{"rp":{"id":"localhost"},"challenge":"AAAA","user":{"id":"AAAA"} }""");
        passkey.Register(options.RootElement, Staging.SignInOrigin);

        foreach (var _ in new[] { "made", "replaced" })
        {
            UserFile.Open(path).Keep(Address, passkey);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(path)!));
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
        Assert.Equal(passkey.CoseKey, UserFile.Open(path).PasskeyOf(Address).CoseKey);

        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.GroupRead);
        Assert.Throws<ToolFailure>(() => UserFile.Open(path));
        Assert.True(Path.IsPathFullyQualified(UserFile.DefaultPath));
    }

    // gcloud, stood in for by a script that answers its settings and "signs" by copying the claims. It says a
    // secret on its error stream, which is never repeated.
    private Gcloud Stand(string account, string impersonated = "", int signs = 0)
    {
        var path = Path.Combine(folder.FullName, "gcloud");
        File.WriteAllText(
            path,
            $"""
            #!/bin/sh
            echo secret >&2
            case "$*" in
              "config get-value auth/impersonate_service_account") echo "{impersonated}" ;;
              "config get-value account") echo "{account}" ;;
              "iam service-accounts sign-jwt "*) stat -c %a "$(dirname "$4")" > "{folder.FullName}/mode"; cp "$4" "$5"; exit {signs} ;;
              *) exit 9 ;;
            esac
            """
        );
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return new Gcloud(path, new ManualClock(DateTimeOffset.UnixEpoch));
    }

    [Theory]
    [InlineData("one@staging.iam.gserviceaccount.com", "", "one@staging.iam.gserviceaccount.com")]
    [InlineData("person@example.com", "one@staging.iam.gserviceaccount.com,two@staging.iam.gserviceaccount.com", "two@staging.iam.gserviceaccount.com")]
    public async Task TheServiceAccountSignsForTheOperatorApiInAPrivateFolder(string account, string impersonated, string signer)
    {
        var token = await Stand(account, impersonated).SignAsync(Cancel);

        Assert.Equal($$"""{"iss":"{{signer}}","sub":"{{signer}}","aud":"{{Staging.MasterOrigin}}/*","iat":0,"exp":900}""", token.Text);
        Assert.Equal("700", File.ReadAllText(Path.Combine(folder.FullName, "mode")).Trim());
    }

    [Fact]
    public async Task APersonsAccountOrARefusedSignatureStopsTheToolWithAPlainMessage()
    {
        foreach (var gcloud in new[] { Stand("person@example.com"), Stand("one@staging.iam.gserviceaccount.com", signs: 1), new Gcloud(Path.Combine(folder.FullName, "none"), TimeProvider.System) })
        {
            var failed = await Assert.ThrowsAnyAsync<ToolFailure>(() => gcloud.SignAsync(Cancel));
            Assert.DoesNotContain("secret", failed.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("person@example.com", failed.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheImageTakesNeitherTheToolNorTheLibraryAndTheLibraryReachesNoDatabase()
    {
        var shipped = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "shipped.txt"));
        Assert.DoesNotContain("InfernoCloud.TestTool", shipped, StringComparison.Ordinal);
        Assert.DoesNotContain("InfernoCloud.Client", shipped, StringComparison.Ordinal);
        Assert.All(typeof(ServiceClient).Assembly.GetReferencedAssemblies(), name => Assert.StartsWith("System.", name.Name));
    }
}
