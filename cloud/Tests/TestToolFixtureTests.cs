using System.Net.Http.Headers;
using System.Text.Json;
using InfernoCloud.Client;
using InfernoCloud.Master;
using InfernoCloud.Service;
using InfernoCloud.TestTool;

namespace InfernoCloud.Tests;

// Staging's test tool (#978) as its commands run it, against the real sign-in service, web app and operator API, each
// at its own address, over a database, as a service account that IAP lets by. Every secret a request or an answer
// carries is noted on its way, and none is in what the tool prints.
[Collection(DatabaseCollection.Name)]
public sealed class TestToolFixtureTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private sealed class StagingSite : HttpMessageHandler, IAsyncDisposable
    {
        private static readonly string[] SecretNames = ["pass", "token", "link", "code", "verifier", "confirmation", "view", "mark"];

        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("test-tool-");
        private readonly SignInSite signIn;
        private readonly WebSite web;
        private readonly MasterSite master;
        private readonly Dictionary<string, HttpMessageInvoker> hosts;
        private readonly HashSet<string> secrets = new(StringComparer.Ordinal);

        public StagingSite(TestCluster cluster)
        {
            Job = new InProcessActionJob(cluster);
            master = new MasterSite(cluster, Job);
            signIn = new SignInSite(cluster);
            web = new WebSite(cluster, WebSite.Calling(signIn));
            hosts = new()
            {
                [Staging.SignInOrigin] = new(signIn.Handler()),
                [Staging.WebOrigin] = new(web.Handler()),
                [Staging.MasterOrigin] = new(new Iap(master.Handler())),
            };
        }

        public string Users => Path.Combine(folder.FullName, "users.json");

        public InProcessActionJob Job { get; }

        /// <summary>Whether the job starts again once the tool itself asks for a start.</summary>
        public bool StartsWhenAsked { get; set; }

        // IAP as far as the tool meets it: the bearer token gives the assertion of the account that signed it. The token
        // here is that assertion.
        private sealed class Iap(HttpMessageHandler inner) : DelegatingHandler(inner)
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                request.Headers.Add(IapAssertion.Header, request.Headers.Authorization!.Parameter);
                return base.SendAsync(request, cancel);
            }
        }

        private Task<Hidden> SignAsync(CancellationToken cancel)
        {
            var token = IapSigner.Shared.Assertion(email: IapSigner.Pipeline, subject: IapSigner.PipelineSubject);
            secrets.Add(token);
            return Task.FromResult(new Hidden(token));
        }

        public async Task<(int Exit, string Said)> RunAsync(params string[] args)
        {
            using var said = new StringWriter();
            var exit = await TestToolProgram.RunAsync(["--file", Users, .. args], this, SignAsync, said, said, TimeProvider.System, Cancel);
            using var kept = File.Exists(Users) ? JsonDocument.Parse(await File.ReadAllBytesAsync(Users, Cancel)) : null;
            foreach (var account in kept?.RootElement.GetProperty("accounts").EnumerateArray() ?? default)
            {
                secrets.Add(account.GetProperty("passkey").GetProperty("privateKey").GetString()!);
            }

            Assert.True(secrets.Count > 1);
            Assert.All(secrets, secret => Assert.DoesNotContain(secret, said.ToString(), StringComparison.Ordinal));
            return (exit, said.ToString());
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            await NoteAsync(request.Content!, request.Headers, "Cookie");
            if (StartsWhenAsked && request.RequestUri!.AbsolutePath == ApiRoutes.PagesPrefix + MasterApi.ActionRunRoute)
            {
                Job.Fails = false;
            }

            var response = await hosts[request.RequestUri!.GetLeftPart(UriPartial.Authority)].SendAsync(request, cancel);
            await NoteAsync(response.Content, response.Headers, "Set-Cookie");
            return response;
        }

        private async Task NoteAsync(HttpContent content, HttpHeaders headers, string cookies)
        {
            await content.LoadIntoBufferAsync(Cancel);
            if (content.Headers.ContentType?.MediaType == "application/json")
            {
                using var body = JsonDocument.Parse(await content.ReadAsByteArrayAsync(Cancel));
                foreach (var property in body.RootElement.EnumerateObject().Where(each => SecretNames.Contains(each.Name)))
                {
                    secrets.Add(property.Value.GetString()!.Split('#')[^1]);
                }
            }

            foreach (var cookie in headers.TryGetValues(cookies, out var values) ? values : [])
            {
                secrets.Add(cookie.Split(';')[0].Split('=', 2)[1]);
            }

            secrets.Remove("");
        }

        public async ValueTask DisposeAsync()
        {
            await web.DisposeAsync();
            await master.DisposeAsync();
            await signIn.DisposeAsync();
            folder.Delete(recursive: true);
        }
    }

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private Task<string> MembersAsync() =>
        Look<string>(
            """
            select string_agg(split_part(t.name, ' ', 2) || ' ' || m.role || ' ' || split_part(u.email, '-', 1), ', ' order by t.id, m.id)
            from team.membership m join operator.team t on t.id = m.team_id join account.user_account u on u.id = m.user_id
            where t.is_test and u.email like '%@inferno.invalid'
            """
        );

    [Fact]
    public async Task OneCommandMakesTheFixtureAndASecondRunSignsInToIt()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new StagingSite(cluster);
        const string Whole = "alpha owner owner, alpha admin admin, alpha engineer engineer, alpha driver driver, alpha viewer viewer, bravo owner viewer";

        var (exit, made) = await site.RunAsync("fixture");
        Assert.True(exit == 0, made);
        Assert.Equal(Whole, await MembersAsync());
        Assert.Equal(5L, await Look<long>("select count(*) from account.user_account"));
        Assert.Equal("6 ended", await Look<string>("select count(*) || ' ended' from account.sign_in where revoked_at is not null"));

        Assert.Equal((0, made), await site.RunAsync("fixture"));
        Assert.Equal(Whole, await MembersAsync());
        Assert.Equal("12 ended", await Look<string>("select count(*) || ' ended' from account.sign_in where revoked_at is not null"));

        // Staging removes a fixture in time; the tool says so, and makes another when asked to: twelve invitations in
        // the day, past the six that staging mails, since none of a test team's counts.
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("delete from account.credential", Cancel);
        }

        var (gone, said) = await site.RunAsync("fixture");
        Assert.Equal(1, gone);
        Assert.Contains("fixture --new makes another", said, StringComparison.Ordinal);
        Assert.Equal(0, (await site.RunAsync("fixture", "--new")).Exit);
        Assert.Equal($"{Whole}, {Whole}", await MembersAsync());
        Assert.Empty(site.Job.Mail.Sent);
    }

    [Fact]
    public async Task AJobThatTheApprovalDidNotStartIsStartedByTheToolAndItsFailureIsSaid()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new StagingSite(cluster);
        site.Job.Fails = true;

        var (exit, said) = await site.RunAsync("make-team", "Alpha", "Ada Owner");
        var alpha = await Look<Guid>("select id from operator.operator_action");
        Assert.Equal((1, $"Action {alpha} is approved, but the job that takes it could not be started.{Environment.NewLine}"), (exit, said));
        Assert.Equal((2, 0L), (site.Job.Starts, await Look<long>("select count(*) from operator.team")));

        // The next run's own start works, and takes the action left waiting with it.
        site.StartsWhenAsked = true;
        (exit, said) = await site.RunAsync("make-team", "Bravo", "Bea Owner");
        Assert.True(exit == 0, said);
        Assert.Equal(4, site.Job.Starts);
        Assert.Equal("Alpha, Bravo", await Look<string>("select string_agg(name, ', ' order by name) from operator.team where is_test"));
    }

    [Fact]
    public async Task EachStepIsACommandAndARecoveredAccountSignsInWithItsNewPasskeyAlone()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new StagingSite(cluster);
        const string Ada = "ada@inferno.invalid";
        const string Bea = "bea@inferno.invalid";

        async Task<string> Done(params string[] args)
        {
            var (exit, said) = await site.RunAsync(args);
            Assert.True(exit == 0, said);
            return said;
        }

        await Done("make-team", "Alpha", "Ada Owner", Ada);
        await Done("enrol", Ada);
        Assert.Equal((1, $"The newest invitation held for {Ada} opens nothing: it was accepted, replaced or revoked.{Environment.NewLine}"), await site.RunAsync("enrol", Ada));
        Assert.Equal((1, $"The operator API holds no invitation link of the last day for {Bea}.{Environment.NewLine}"), await site.RunAsync("enrol", Bea));
        var alpha = await Look<Guid>("select id from operator.team");
        await Done("invite", Ada, alpha.ToString(), "driver", "Bea Driver", Bea);
        Assert.Equal((1, $"The file holds no passkey of {Bea}.{Environment.NewLine}"), await site.RunAsync("accept", Bea));
        await Done("enrol", Bea);
        Assert.Contains($"signed in to team {alpha} as driver, with a pass for a change", await Done("sign-in", Bea), StringComparison.Ordinal);

        await Done("make-team", "Bravo", "Bea Driver", Bea);
        Assert.Equal((1, $"{Bea} has an account, which accepts the invitation.{Environment.NewLine}"), await site.RunAsync("enrol", Bea));
        await Done("accept", Bea);
        var bravo = await Look<Guid>("select id from operator.team where name = 'Bravo'");
        var (unnamed, which) = await site.RunAsync("sign-in", Bea);
        Assert.Equal(1, unnamed);
        Assert.Contains($"{alpha} (driver)", which, StringComparison.Ordinal);
        Assert.Contains($"{bravo} (owner)", which, StringComparison.Ordinal);

        var before = await File.ReadAllBytesAsync(site.Users, Cancel);
        await Done("recover", Bea);
        Assert.Contains("as owner", await Done("sign-in", Bea, bravo.ToString()), StringComparison.Ordinal);
        await File.WriteAllBytesAsync(site.Users, before, Cancel);
        Assert.Equal(
            (1, $"The sign-in service answered 400 (refused), at /api/sign-in/finish.{Environment.NewLine}"),
            await site.RunAsync("sign-in", Bea, bravo.ToString())
        );

        // A test account's recoveries count for it alone, as anybody's do. Past the third the ask is answered the same,
        // and the link still held is the one used above.
        await World.PlantRecoveriesAsync(cluster, await Look<Guid>("select id from account.user_account where email = @email", ("email", Bea)), 2, Cancel);
        var (capped, why) = await site.RunAsync("recover", Bea);
        Assert.Equal(1, capped);
        Assert.StartsWith($"The newest recovery link held for {Bea} opens nothing.", why, StringComparison.Ordinal);
    }
}
