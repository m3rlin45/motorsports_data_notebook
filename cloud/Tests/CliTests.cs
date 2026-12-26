using System.Net;
using System.Text;
using Inferno.Client;
using InfernoCloud.Cli;

namespace InfernoCloud.Tests;

// What the CLI does with an answer (#974), without a service: TestToolTests runs its commands against the real ones.
public sealed class CliTests : HttpMessageHandler
{
    private static readonly string Secret = new('A', 43);

    private readonly string folder = Directory.CreateTempSubdirectory("cli-").FullName;
    private readonly Queue<Func<HttpResponseMessage>> answers = [];
    private readonly List<(string Path, string? Range, string? Bearer)> asked = [];
    private string said = "";

    private TokenStore Store => new(folder, Hosts.Staging);

    protected override void Dispose(bool disposing)
    {
        Directory.Delete(folder, recursive: true);
        base.Dispose(disposing);
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        asked.Add((request.RequestUri!.AbsolutePath, request.Content?.Headers.ContentRange?.ToString(), request.Headers.Authorization?.ToString()));
        return Task.FromResult(answers.Dequeue()());
    }

    private void Answers(int status, string body, string? range = null) => answers.Enqueue(() =>
    {
        var answer = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
        _ = range is null || answer.Headers.TryAddWithoutValidation("Range", range);
        return answer;
    });

    private async Task<(Exit Exit, string Output)> RunAsync(params string[] args)
    {
        using var output = new MemoryStream();
        await using var error = new StringWriter();
        var exit = await new CommandLine(Hosts.Staging, this, Store, () => Task.FromResult<string?>(null), output, error).RunAsync(args);
        said = error.ToString();
        return ((Exit)exit, Encoding.UTF8.GetString(output.ToArray()));
    }

    [Fact]
    public async Task AnAnswerIsPrintedAsItWasSentOrAsText()
    {
        Store.Save(new(Secret, Secret, Hosts.Staging.Web));
        const string sent = """{ "team" :{"name":"A\u001b[2J"}, "new":[1,{"b":null}],"none":[] }""";
        Answers(200, sent);
        Assert.Equal((Exit.Done, sent), await RunAsync("whoami", "--json"));
        Answers(200, sent);
        Assert.Equal((Exit.Done, "team:\n  name: A?[2J\nnew:\n  - 1\n  -\n    b: none\nnone: none\n"), await RunAsync("whoami"));
        Answers(200, "{}");
        Assert.Equal((Exit.Done, "done\n"), await RunAsync("files", "delete", $"{Guid.NewGuid()}"));
    }

    [Theory]
    [InlineData(400, Exit.Refused)]
    [InlineData(401, Exit.SignedOut)]
    [InlineData(302, Exit.Unavailable)]
    [InlineData(503, Exit.Unavailable)]
    public async Task AFailureSaysTheServicesErrorAndEndsWithItsCode(int status, Exit exit)
    {
        Store.Save(new(Secret, Secret, Hosts.Staging.Web));
        Answers(status, """{"error":"the-error"}""");
        Assert.Equal((exit, ""), await RunAsync("whoami", "--json"));
        Assert.Equal($"inferno: the-error (HTTP {status})", said.TrimEnd());
    }

    [Fact]
    public async Task WhatTheCliRefusesItselfIsNotSentOrRepeated()
    {
        Assert.Equal(Exit.SignedOut, (await RunAsync("whoami")).Exit);
        foreach (string[] wrong in new string[][] { [], ["no"], ["files"], ["whoami", Secret], ["files", "delete"], ["link", Secret], ["audit", "--before"], ["link"] })
        {
            Assert.Equal(Exit.Usage, (await RunAsync(wrong)).Exit);
            Assert.DoesNotContain(Secret, said, StringComparison.Ordinal);
        }

        Assert.Empty(asked);
    }

    [Fact]
    public async Task AnUploadGoesOnFromWhatStorageHasAndPrintsNoAddress()
    {
        Store.Save(new(Secret, Secret, Hosts.Staging.Web));
        var log = Path.Combine(folder, "one.xrk");
        await File.WriteAllBytesAsync(log, new byte[(8 << 20) + 100], TestContext.Current.CancellationToken);
        var id = Guid.NewGuid();
        var begun = $$"""{"id":"{{id}}","status":"uploading","url":"https://storage.googleapis.com/upload/storage/v1/b/inferno-racing-staging-raw/o?uploadType=resumable&name=incoming/{{Guid.NewGuid()}}/{{id}}&upload_id=a-secret","later":1}""";
        foreach (var wrong in new[] { begun.Replace("googleapis", "example", StringComparison.Ordinal), begun.Replace($"/{id}&", $"/{Guid.NewGuid()}&", StringComparison.Ordinal) })
        {
            Answers(200, wrong);
            Assert.Equal((Exit.Unavailable, ""), await RunAsync("upload", log));
        }

        Assert.All(asked, each => Assert.Equal("/api/upload/init", each.Path));

        Answers(200, begun);
        Answers(308, "");
        answers.Enqueue(() => throw new HttpRequestException("a-secret"));
        Assert.Equal((Exit.Unavailable, ""), await RunAsync("upload", log));
        Assert.DoesNotContain("a-secret", said, StringComparison.Ordinal);

        Answers(200, begun);
        Answers(308, "", "bytes=0-9");
        Answers(308, "", "bytes=0-8388617");
        Answers(200, "");
        Answers(200, begun.Replace("uploading", "stored", StringComparison.Ordinal));
        var (exit, output) = await RunAsync("upload", log, "--json");
        Assert.Equal(Exit.Done, exit);
        Assert.Matches("^{\"id\":\"[^\"]+\",\"status\":\"stored\"}$", output);
        Assert.Equal(
            ["bytes */8388708", "bytes 0-8388607/8388708", "bytes */8388708", "bytes 10-8388617/8388708", "bytes 8388618-8388707/8388708"],
            asked.Where(each => each.Path.StartsWith("/upload/", StringComparison.Ordinal)).Select(each => each.Range));
        Assert.All(asked, each => Assert.Equal(each.Range is null ? $"Bearer {Secret}" : null, each.Bearer));
    }

    [Fact]
    public void TheTokenIsKeptForItsHostInAFileOnlyItsUserCanRead()
    {
        Store.Save(new(Secret, "old", Hosts.Staging.Web));
        var file = Assert.Single(Directory.GetFiles(folder));
        File.Delete(file);
        File.WriteAllText(file, "{}"); // with the usual mode, which others can read
        Assert.Null(Store.Load());
        File.WriteAllText(file, $$"""{"Token":"{{Secret}}","View":"old","Host":"{{Hosts.Staging.Web}}"}"""); // as inferno wrote it before a link had a team
        Assert.Equal(new(Secret, "old", Hosts.Staging.Web), Store.Load());
        var linked = new Linked(Secret, Secret, Hosts.Staging.Web, Guid.NewGuid(), "A team");
        Store.Save(linked);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, new FileInfo(Assert.Single(Directory.GetFiles(folder))).UnixFileMode);
        Assert.Equal(linked, Store.Load());
        Assert.Null(new TokenStore(folder, new Hosts("https://staging.inferno.racing:444", "")).Load());
        Store.Forget();
        Assert.Null(Store.Load());
    }
}
