using System.Net;
using System.Text;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace InfernoCloud.Tests;

// A linked client on the data routes (#972): the same handlers, a form of its own.
public sealed partial class WebApiTests
{
    // A linked client's request: its bearer, and none of the headers a browser sends.
    private static Task<WebAnswer> ClientPostAsync(WebSite web, string token, string path, string body = "{}", (string Name, string Value)? also = null) =>
        web.PostAsync(path, body, origin: null, header: null, dress: request =>
        {
            request.Headers.Add("Authorization", "Bearer " + token);
            if (also is { } header)
            {
                request.Headers.TryAddWithoutValidation(header.Name, header.Value);
            }
        });

    private async Task<string> LinkedAsync(Enrolled who, bool readOnly = false, string kind = "cli")
    {
        var token = Secret.New();
        var user = await Look<Guid>("select user_id from team.membership where team_id = @team and person_id = @person", ("team", who.Team), ("person", who.Person));
        await World.SignInAsync(cluster, who.Team, user, Cancel, kind, readOnly, token.Hash);
        return token.Text;
    }

    [Fact]
    public async Task AClientIsAnsweredAsItsMembersSessionAndOneThatOnlyReadsChangesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var (storage, imports) = (new TestStorage(), new TestQueue());
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage).AddSingleton<IImportQueue>(imports));
        var owner = await EnrolAsync(site);
        var session = await SignInAsync(web, site, owner);
        var (client, reader) = (await LinkedAsync(owner), await LinkedAsync(owner, readOnly: true));
        var foreign = await LinkedAsync(await EnrolAsync(site, "Beta", "beta@example.com"));
        Task<WebAnswer> Browser(string path, string body) => web.PostAsync(path, body, cookie: session.Cookie, mark: session.Mark);
        async Task<WebAnswer> Same(string path, string body, params string[] clients)
        {
            var answer = await Browser(path, body);
            foreach (var token in clients)
            {
                var own = await ClientPostAsync(web, token, path, body);
                Assert.Equal((answer.Status, answer.Body, answer.CacheControl, 0), (own.Status, own.Body, own.CacheControl, own.SetCookies.Length));
            }

            return answer;
        }

        async Task ReadsAlike()
        {
            Assert.True((await Same("/api/session/read", "{}", client, reader)).Json.GetProperty("uploadsEnabled").GetBoolean());
            foreach (var list in new[] { FirstPage, """{"before":null,"deleted":true}""" })
            {
                Assert.Equal(HttpStatusCode.OK, (await Same(ListFiles, list, client, reader)).Status);
                Assert.Equal("""{"files":[],"next":null}""", (await ClientPostAsync(web, foreign, ListFiles, list)).Body);
            }
        }

        // Refused by the route, before the storage or the queue is asked anything.
        async Task ReaderRefused(string path, string body)
        {
            var before = (storage.Starts.Count, storage.Commits.Count, imports.Added.Count);
            var answer = await ClientPostAsync(web, reader, path, body);
            Assert.Equal((HttpStatusCode.Forbidden, Refused, 0), (answer.Status, answer.Body, answer.SetCookies.Length));
            Assert.Equal(before, (storage.Starts.Count, storage.Commits.Count, imports.Added.Count));
        }

        var file = FileBody("one.xrk");
        await ReaderRefused(Init, file);
        var started = await ClientPostAsync(web, client, Init, file);
        Assert.Equal("uploading", started.Json.GetProperty("status").GetString());
        Assert.Equal(started.Body, (await Same(Init, file, client)).Body);
        await ReadsAlike();
        var body = JsonSerializer.Serialize(new { id = started.Json.GetProperty("id").GetGuid() });
        Assert.Equal(HttpStatusCode.Conflict, (await ClientPostAsync(web, foreign, Commit, body)).Status);
        await ReaderRefused(Commit, body);
        Assert.Equal("stored", (await ClientPostAsync(web, client, Commit, body)).Json.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Same(Commit, body, client)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await ClientPostAsync(web, client, Init, file[..^1] + ",\"reimport\":true}")).Status);

        await Hand("update team.raw_file set import_state = 'failed', import_reason = 'stopped', import_at = now()");
        Assert.Equal(HttpStatusCode.OK, (await Same("/api/files/retry", body, client)).Status);
        foreach (var action in new[] { "retry", "delete", "restore" })
        {
            var path = "/api/files/" + action;
            Assert.Equal(HttpStatusCode.NotFound, (await ClientPostAsync(web, foreign, path, body)).Status);
            await ReaderRefused(path, body);
            Assert.Equal(HttpStatusCode.OK, (await ClientPostAsync(web, client, path, body)).Status);
            await ReadsAlike();
        }

        Assert.Equal(HttpStatusCode.OK, (await Browser("/api/files/delete", body)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Same("/api/files/delete", body, client)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Browser("/api/files/restore", body)).Status);
        Assert.Equal(
            "file deleted, by cli A laptop: file one.xrk; file restored, by cli A laptop: file one.xrk; file deleted, file one.xrk; file restored, file one.xrk",
            await Look<string>(
                "select string_agg(action || ', ' || detail, '; ' order by id) from team.audit_outbox where team_id = @team and actor_kind = 'person' and actor_id = @person and target_kind = 'file' and target_id = (select id from team.raw_file)",
                ("team", owner.Team), ("person", owner.Person)));
        Assert.DoesNotContain(web.Log.Lines, line => new[] { client, reader, foreign }.Any(token => line.Message.Contains(token, StringComparison.Ordinal)));
    }

    // A support person's browser in a team being deleted meets the error a client that only reads does. Its 403
    // would tell the race page that access ended.
    [Fact]
    public async Task ABrowsersChangeInAReadOnlyTransactionIsUnavailableAndNotForbidden()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(new TestStorage()).AddSingleton<IImportQueue>(new TestQueue()));
        var owner = await EnrolAsync(site);
        var support = await EnrolDriverAsync(site, owner);
        var session = await SignInAsync(web, site, support);
        await Hand(
            "update team.membership set role = 'viewer', support_reason = 'Looking into a report', ends_at = created_at + interval '24 hours' where person_id = @person",
            ("person", support.Person));
        await TeamDeletionTests.MarkAsync(cluster, owner.Team, await Look<Guid>("select user_id from team.membership where person_id = @person", ("person", owner.Person)), Cancel);

        async Task IsUnavailable(string path, string body)
        {
            var answer = await web.PostAsync(path, body, cookie: session.Cookie, mark: session.Mark);
            Assert.True((HttpStatusCode.ServiceUnavailable, Unavailable) == (answer.Status, answer.Body), $"{path} answered {answer.Status} {answer.Body}.");
        }

        await IsUnavailable("/api/race/read", "{}");

        // The routes a client may also use, each with the error planted at its entry.
        await Hand(
            """
            create or replace function guard.enter(hash bytea, out person_id uuid, out role text, out scoped boolean, out fresh boolean)
            language plpgsql security definer as $$
            begin
                raise exception 'read-only' using errcode = '25006';
            end
            $$
            """
        );
        var file = JsonSerializer.Serialize(new { id = Guid.CreateVersion7() });
        foreach (var (path, body) in new[] { ("/api/session/read", "{}"), (ListFiles, FirstPage), ("/api/files/delete", file), (Init, FileBody("one.xrk")), (Commit, file) })
        {
            await IsUnavailable(path, body);
        }
    }

    [Fact]
    public async Task EachFormAdmitsItsOwnCredentialAlone()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(storage));
        var owner = await EnrolAsync(site);
        var session = await SignInAsync(web, site, owner);
        var client = await LinkedAsync(owner);
        var file = FileBody("one.xrk");

        // The database's answer to a kind of sign-in in the other's form, which clears a cookie only where a page sent one.
        var posing = new WebSession(client, Server.Session.MarkOf(Secret.ThirtyTwoBytes(client)!));
        foreach (var (path, body) in new[] { ("/api/session/read", "{}"), (ListFiles, FirstPage), (Init, file) })
        {
            var asPage = await web.PostAsync(path, body, cookie: posing.Cookie, mark: posing.Mark);
            Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), (asPage.Status, asPage.Body));
            foreach (var token in new[] { session.Token, Secret.New().Text, "no-token" })
            {
                var asClient = await ClientPostAsync(web, token, path, body);
                Assert.Equal((HttpStatusCode.Unauthorized, SignedOut, 0), (asClient.Status, asClient.Body, asClient.SetCookies.Length));
            }

            foreach (var header in new[]
            {
                ("Origin", WebSite.Origin), ("Cookie", session.Cookie), ("Sec-Fetch-Site", "same-origin"), (ApiRoutes.WriteHeader, "1"),
                (Server.Session.MarkHeader, session.Mark), ("Authorization", "Bearer " + client),
            })
            {
                var mixed = await ClientPostAsync(web, client, path, body, header);
                Assert.Equal((HttpStatusCode.Forbidden, Forbidden), (mixed.Status, mixed.Body));
            }
        }

        // On a route for the browser alone, a client's bearer beside a page's headers is no way in.
        var purge = await web.PostAsync("/api/files/purge", JsonSerializer.Serialize(new { id = Guid.CreateVersion7() }), dress: request => request.Headers.Add("Authorization", "Bearer " + client));
        Assert.Equal((HttpStatusCode.Unauthorized, SignedOut), (purge.Status, purge.Body));
        Assert.Empty(storage.Starts);
        Assert.Equal(HttpStatusCode.OK, (await ClientPostAsync(web, client, "/api/session/read")).Status);
    }

    // An uploader never updated sends its grant's secret beside a header of its own, which nothing reads. It takes either
    // refusal as its access ended and pauses its queue.
    [Theory]
    [InlineData(true, HttpStatusCode.Unauthorized, SignedOut)]
    [InlineData(false, HttpStatusCode.Forbidden, Forbidden)]
    public async Task TheOlderUploadersFormIsRefused(bool links, HttpStatusCode status, string said)
    {
        await World.DeployAsync(cluster, Cancel);
        var storage = new TestStorage();
        await using var web = new WebSite(cluster, PlantedSignIn.Down(), services => services.AddSingleton<IUploadStorage>(storage), here: links ? Deployment.Staging : Deployment.Production);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (secret, grant) = (Secret.New(), Guid.CreateVersion7());
        await Hand("insert into team.device (team_id, id, membership_id, token_hash, name) values (@team, @id, @membership, @hash, 'Track laptop')",
            ("team", team.Team), ("id", grant), ("membership", team.Membership), ("hash", secret.Hash));

        foreach (var (path, body) in new[] { (Init, FileBody("one.xrk")), (Commit, JsonSerializer.Serialize(new { id = Guid.CreateVersion7() })) })
        {
            var answer = await ClientPostAsync(web, secret.Text, path, body, ("X-Inferno-Device", grant.ToString("D")));
            Assert.Equal((status, said, 0), (answer.Status, answer.Body, answer.SetCookies.Length));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await ClientPostAsync(web, secret.Text, "/api/upload/device")).Status);
        Assert.Empty(storage.Starts);
    }

    // An uploader asks in the client's form, and its sign-in opens the two upload routes and nothing else.
    [Fact]
    public async Task ALinkedUploaderUploadsAndEveryOtherRouteAnswersItAsSignedOut()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, WebSite.Calling(site), services => services.AddSingleton<IUploadStorage>(new TestStorage()).AddSingleton<IImportQueue>(new TestQueue()));
        var driver = await EnrolDriverAsync(site, await EnrolAsync(site));
        var uploader = await LinkedAsync(driver, kind: "uploader");
        async Task Answers(HttpStatusCode status, string path, string body) => Assert.Equal((path, status), (path, (await ClientPostAsync(web, uploader, path, body)).Status));

        var started = await ClientPostAsync(web, uploader, Init, FileBody("one.xrk"));
        Assert.Equal(HttpStatusCode.OK, started.Status);
        var file = JsonSerializer.Serialize(new { id = started.Json.GetProperty("id").GetGuid() });
        await Answers(HttpStatusCode.OK, Commit, file);
        foreach (var (path, body) in new[]
        {
            ("/api/session/read", "{}"), (ListFiles, FirstPage), ("/api/files/delete", file), ("/api/files/restore", file), ("/api/files/retry", file),
        })
        {
            await Answers(HttpStatusCode.Unauthorized, path, body);
        }

        var posing = new WebSession(uploader, Server.Session.MarkOf(Secret.ThirtyTwoBytes(uploader)!));
        Assert.Equal(HttpStatusCode.Unauthorized, (await web.PostAsync(Init, FileBody("two.xrk"), cookie: posing.Cookie, mark: posing.Mark)).Status);

        await Hand("update team.membership set scoped = true where person_id = @person", ("person", driver.Person));
        await Answers(HttpStatusCode.Forbidden, Init, FileBody("two.xrk"));
        await Hand("update team.membership set scoped = false where person_id = @person", ("person", driver.Person));
        await Answers(HttpStatusCode.OK, Init, FileBody("one.xrk"));
        Assert.Equal(HttpStatusCode.OK, (await site.RevokeAsync(uploader)).Status);
        await Answers(HttpStatusCode.Unauthorized, Init, FileBody("one.xrk"));
    }

    // Over whatever the two services map, so that a route added later is held to it too.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AClientIsAdmittedExactlyWhereARouteHasACommandAndTheEnvironmentLinksClients(bool links)
    {
        await World.DeployAsync(cluster, Cancel);
        var here = links ? Deployment.Staging : Deployment.Production;
        await using var site = new SignInSite(cluster, here, uploadsEnabled: true);
        await using var web = new WebSite(cluster, PlantedSignIn.Down(), services => services.AddSingleton<IUploadStorage>(new TestStorage()), here: here);
        var token = Secret.New();
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.SignInAsync(cluster, team.Team, team.User, Cancel, "cli", known: token.Hash);

        async Task Walk(IEnumerable<RouteEndpoint> routes, HttpClient service)
        {
            var admitted = new List<string>();
            foreach (var route in routes.Where(route => route.Metadata.GetMetadata<ApiRoutes.PageChecked>() is not null))
            {
                var (path, mark) = (route.RoutePattern.RawText!, route.Metadata.GetMetadata<Permission>()!);
                using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
                request.Headers.Add("Authorization", "Bearer " + token.Text);
                using var answer = await service.SendAsync(request, Cancel);
                var (status, body) = (answer.StatusCode, await answer.Content.ReadAsStringAsync(Cancel));
                if (links && mark is { Why: null, Issue: null })
                {
                    // Past the check, to the route's own reading of the body.
                    Assert.True(status is HttpStatusCode.OK or HttpStatusCode.BadRequest, $"{path} answered a client {status}.");
                    admitted.Add(path);
                }
                else
                {
                    Assert.True((HttpStatusCode.Forbidden, Forbidden) == (status, body), $"{path} answered a client {status} {body}.");
                }
            }

            Assert.Equal(links, admitted.Count > 0);
        }

        await Walk(web.Routes, web.Client);
        await Walk(site.Routes, site.Client);
        Assert.False(await Look<bool>("select revoked_at is not null from account.sign_in where credential_hash = @hash", ("hash", token.Hash)));
    }
}
