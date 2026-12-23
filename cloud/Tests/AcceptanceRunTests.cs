using System.Net;
using InfernoCloud.Client;
using InfernoCloud.TestTool;

namespace InfernoCloud.Tests;

// The acceptance run (#979) as its command runs it, against the real services with a stand-in for the storage and
// a software passkey in the browser's place: what it says, and that it leaves nothing but its teams' owners.
[Collection(DatabaseCollection.Name)]
public sealed class AcceptanceRunTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly string[] Steps = ["operator", "fixture", "web-upload", "uploader", "other-team", "roles", "browser", "browser-upload", "clean-up"];

    private static string[] Outcomes(string said) =>
        [.. said.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(':')[0])];

    private static HttpResponseMessage Broken() => new(HttpStatusCode.InternalServerError);

    private async Task<string> LeftAsync()
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select format('%s members, %s others, %s invitations, %s files, %s uploaders',
                (select count(*) from team.membership where role = 'owner'), (select count(*) from team.membership where role <> 'owner'),
                (select count(*) from team.invitation where accepted_at is null and revoked_at is null),
                (select count(*) from team.raw_file where state = 'stored'), (select count(*) from team.device where revoked_at is null))
            """,
            Cancel
        );
    }

    [Fact]
    public async Task ItPassesTwiceAndLeavesTheOwnersAlone()
    {
        await World.DeployAsync(cluster, Cancel);
        foreach (var owners in new[] { 2, 4 })
        {
            await using var site = new StagingSite(cluster, uploads: true);
            var (exit, said) = await site.RunAsync("acceptance");
            Assert.True(exit == 0, said);
            Assert.Equal(Steps.Select(step => $"passed {step}"), Outcomes(said));
            Assert.Contains("purged 3 files, revoked 1 uploaders, removed 5 members", said, StringComparison.Ordinal);
            Assert.Equal($"{owners} members, 0 others, 0 invitations, 0 files, 0 uploaders", await LeftAsync());
            Assert.False(File.Exists(site.Users));
        }
    }

    [Fact]
    public async Task WhereUploadsAreOffTheirStepsAreSkippedAndItPasses()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new StagingSite(cluster);
        var (exit, said) = await site.RunAsync("acceptance");
        Assert.True(exit == 0, said);
        string[] skipped = ["web-upload", "uploader", "other-team", "browser-upload"];
        Assert.Equal(Steps.Select(step => $"{(skipped.Contains(step) ? "skipped" : "passed")} {step}"), Outcomes(said));
        Assert.Equal("2 members, 0 others, 0 invitations, 0 files, 0 uploaders", await LeftAsync());
    }

    // The route whose nth answer is broken, in the step that asks for it, and what that step's failure keeps others from.
    [Fact]
    public async Task AFailureInAnyStepIsSaidAndCleanedUpAfter()
    {
        await World.DeployAsync(cluster, Cancel);
        foreach (
            var (step, route, nth, skipped) in new (string, string, int, string[])[]
            {
                ("fixture", "/api/members/invite", 3, ["web-upload", "uploader", "other-team", "roles", "browser", "browser-upload"]),
                ("web-upload", "/upload/storage/v1/b/inferno-racing-staging-raw/o", 1, []),
                ("uploader", "/api/upload/commit", 2, []),
                ("other-team", "/api/files/restore", 1, []),
                ("roles", "/api/members/remove", 1, []),
                ("browser", "/browser", 1, ["browser-upload"]),
                ("browser-upload", "/browser-upload", 1, []),
            }
        )
        {
            await using var site = new StagingSite(cluster, uploads: true);
            var asked = 0;
            site.Fault = request => request.RequestUri!.AbsolutePath == route && ++asked == nth ? Broken() : null;
            var browse = site.Browse;
            site.Browse = async (link, file, cancel) =>
                route == "/browser" ? new BrowserVisit(false, false, "making the passkey")
                : route == "/browser-upload" ? (await browse(link, null, cancel)) with { Uploaded = false }
                : await browse(link, file, cancel);

            var (exit, said) = await site.RunAsync("acceptance");

            Assert.True(exit == 1, said);
            Assert.Equal(Steps.Select(each => $"{(each == step ? "failed" : skipped.Contains(each) ? "skipped" : "passed")} {each}"), Outcomes(said));
            Assert.EndsWith(" 0 others, 0 invitations, 0 files, 0 uploaders", await LeftAsync(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task WhatCannotBeCleanedUpFailsItAndKeepsItFromNothingElse()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new StagingSite(cluster, uploads: true);
        var purges = 0;
        site.Fault = request => request.RequestUri!.AbsolutePath == "/api/files/purge" && ++purges > 2 ? Broken() : null;

        var (exit, said) = await site.RunAsync("acceptance");

        Assert.True(exit == 1, said);
        Assert.Contains("failed clean-up", Outcomes(said));
        Assert.Contains("answered 500, at /api/files/purge", said, StringComparison.Ordinal);
        Assert.Equal("2 members, 0 others, 0 invitations, 3 files, 0 uploaders", await LeftAsync());
    }

    [Fact]
    public async Task AGrantNotYetInForceIsWaitedForAndSaidWhenItNeverIs()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new StagingSite(cluster);
        foreach (var (refusals, exit) in new[] { (2, 0), (int.MaxValue, 1) })
        {
            var clock = new ManualClock(DateTimeOffset.UtcNow);
            var asked = 0;
            using var said = new StringWriter();
            var run = TestToolProgram.RunAsync(
                ["acceptance"],
                site,
                cancel => asked++ < refusals ? throw new NotAdmitted("The service account could not sign.") : site.SignAsync(cancel),
                site.Browse,
                said,
                said,
                clock,
                Cancel
            );
            while (!run.IsCompleted)
            {
                clock.Advance(asked <= refusals ? TimeSpan.FromSeconds(1) : TimeSpan.Zero);
                await Task.Delay(1, Cancel);
            }

            Assert.True(await run == exit, said.ToString());
            Assert.Equal("waiting operator", Outcomes(said.ToString())[0]);
            Assert.Equal(exit == 1, said.ToString().Contains("Given up after 7 minutes, the time a new grant can take", StringComparison.Ordinal));
            Assert.Equal(exit == 1, Outcomes(said.ToString()).Contains("skipped clean-up"));
        }
    }
}
