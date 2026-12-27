using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InfernoCloud.Data;
using InfernoCloud.Server;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class SessionViewApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AViewNeedsItsRedeemedCodeAndItsOwnBrowserProofAndCannotWrite()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var data = new SignInDatabase(database);
        var invitationToken = InvitationLink.NewToken();
        const string address = "owner@views.example";
        var made = Assert.IsType<TeamMaking.Made>(
            await data.MakeTeamAsync(
                new NewTeam("Alpha", "Ada Owner", address, InvitationLink.HashOf(invitationToken), DateTimeOffset.UtcNow.AddDays(7)),
                World.Unmailed,
                Cancel
            )
        );
        var other = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var link = new InvitationLink(made.Team, invitationToken);
        var key = new SoftAuthenticator();
        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, opened.Status);
        var account = SoftAuthenticator.UserHandleOf(opened.Options);
        var accepted = await site.AcceptAsync(link, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult);
        Assert.Equal(HttpStatusCode.OK, accepted.Status);
        await World.JoinAsync(cluster, other.Team, account, "Ada Viewer", "viewer", Cancel);
        var picked = await site.TeamAsync(accepted.Json.GetProperty("pass").GetString()!, made.Team);
        Assert.Equal(HttpStatusCode.OK, picked.Status);
        var teamPass = picked.Json.GetProperty("pass").GetString()!;
        var (code, view, verifier) = await IssueAsync(site, teamPass);
        var second = await IssueAsync(site, teamPass);
        var secondToken = await RedeemAsync(site, second.Code, second.Verifier);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(site, SignInApi.AccountViewPath, view, BindingOf(secondToken))).Status);

        var token = await RedeemAsync(site, code, verifier);
        var binding = BindingOf(token);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(site, SignInApi.AccountViewPath, view, BindingOf(secondToken))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(site, SignInApi.AccountViewPath, view, Session.MarkOf(Secret.ThirtyTwoBytes(token)!))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(site, SignInApi.AccountViewPath, view, binding, new { team = other.Team })).Status);
        var before = await LastSeenAsync(token);
        var viewAnswer = await ReadAsync(site, SignInApi.AccountViewPath, view, binding);
        Assert.Equal((HttpStatusCode.OK, true, false), (viewAnswer.Status, viewAnswer.NoStore, viewAnswer.SetsCookie));
        Assert.Equal(address, viewAnswer.Json.GetProperty("address").GetString());
        Assert.Equal(account, viewAnswer.Json.GetProperty("account").GetGuid());
        Assert.Single(viewAnswer.Json.GetProperty("passkeys").EnumerateArray());
        Assert.Empty(viewAnswer.Json.GetProperty("deletingTeams").EnumerateArray());
        Assert.Equal(
            new[] { (made.Team, "owner"), (other.Team, "viewer") }.OrderBy(each => each.Item1),
            viewAnswer.Json.GetProperty("teams").EnumerateArray().Select(each => (each.GetProperty("id").GetGuid(), each.GetProperty("role").GetString()!))
                .OrderBy(each => each.Item1)
        );
        Assert.DoesNotContain(view, viewAnswer.Body);
        Assert.DoesNotContain(binding, viewAnswer.Body);

        var teamAnswer = await ReadAsync(site, SignInApi.TeamViewPath, view, binding);
        Assert.Equal(HttpStatusCode.OK, teamAnswer.Status);
        Assert.Equal(account, teamAnswer.Json.GetProperty("account").GetGuid());
        Assert.Equal(made.Team, teamAnswer.Json.GetProperty("team").GetProperty("id").GetGuid());
        Assert.Equal("owner", teamAnswer.Json.GetProperty("team").GetProperty("role").GetString());
        Assert.Single(teamAnswer.Json.GetProperty("members").EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(site, SignInApi.AuditViewPath, view, binding, new { before = (Guid?)null })).Status);
        Assert.Equal(before, await LastSeenAsync(token));

        foreach (var proof in new[] { view, binding })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await site.TeamAsync(proof, made.Team)).Status);
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await site.PostAsync(SignInApi.RemovePasskeyPath, JsonSerializer.Serialize(new { pass = proof, passkey = Guid.CreateVersion7() }))).Status
            );
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await site.PostAsync(SignInApi.RemoveMemberPath, JsonSerializer.Serialize(new { pass = proof, membership = Guid.CreateVersion7() }))).Status
            );
        }

        var begun = await site.BeginAsync();
        var asserted = await site.FinishAsync(begun.Ceremony, key.Assert(begun.Options, SignInSite.Origin, count: 1));
        Assert.Equal(HttpStatusCode.OK, asserted.Status);
        Assert.Equal(account, asserted.Json.GetProperty("account").GetGuid());
        Assert.False(asserted.Json.TryGetProperty("view", out _));

        var legacyCode = Secret.New();
        var legacyVerifier = Secret.New().Text;
        Assert.IsType<SignInStep<PassOfTeam>.Done>(
            await data.MakeCodeAsync(
                Secret.HashOf(teamPass)!,
                new CodeToMake(legacyCode.Hash, Pkce.ChallengeOf(legacyVerifier)!, DateTimeOffset.UtcNow.AddMinutes(1)),
                Cancel
            )
        );
        var legacyToken = await RedeemAsync(site, legacyCode.Text, legacyVerifier);
        await using var look = cluster.AsSuperuser();
        Assert.True(
            await look.ScalarAsync<bool>(
                "select view_hash is null and view_binding_hash is null from account.sign_in where credential_hash = @hash",
                Cancel,
                ("hash", Secret.HashOf(legacyToken)!)
            )
        );
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(site, SignInApi.AccountViewPath, view, BindingOf(legacyToken))).Status);

        Assert.Equal(HttpStatusCode.OK, (await site.RevokeAsync(token)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(site, SignInApi.AccountViewPath, view, binding)).Status);

        await look.RunAsync(
            """
            update account.sign_in_use set last_seen_at = now() - interval '31 days'
            where sign_in_id = (select id from account.sign_in where credential_hash = @hash)
            """,
            Cancel,
            ("hash", Secret.HashOf(secondToken)!)
        );
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(site, SignInApi.AccountViewPath, second.View, BindingOf(secondToken))).Status);
    }

    [Fact]
    public async Task ATeamViewUsesTheActiveMembershipAndItsCurrentRole()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster, uploadsEnabled: true);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (membership, account) = await World.AddMemberAsync(cluster, team, "Engineer", "engineer", Cancel);
        var pass = Secret.New();
        await World.AsSignInAsync(
            cluster,
            connection => connection.RunAsync(
                "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @pass, now() + interval '5 minutes')",
                Cancel,
                ("user", account),
                ("team", team.Team),
                ("pass", pass.Hash)
            ),
            Cancel
        );
        var (code, view, verifier) = await IssueAsync(site, pass.Text);
        var binding = BindingOf(await RedeemAsync(site, code, verifier));
        var engineer = await ReadAsync(site, SignInApi.TeamViewPath, view, binding);
        Assert.Equal(HttpStatusCode.OK, engineer.Status);
        Assert.Equal(account, engineer.Json.GetProperty("account").GetGuid());
        Assert.Equal("engineer", engineer.Json.GetProperty("role").GetString());
        Assert.Equal(team.Team, engineer.Json.GetProperty("team").GetProperty("id").GetGuid());
        Assert.Equal(
            new[] { "account", "clis", "devicesEnabled", "invitations", "role", "scoped", "team" },
            engineer.Json.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
        );
        Assert.True(engineer.Json.GetProperty("devicesEnabled").GetBoolean());
        await using (var disabled = new SignInSite(cluster))
        {
            var answer = await ReadAsync(disabled, SignInApi.TeamViewPath, view, binding);
            Assert.Equal(HttpStatusCode.OK, answer.Status);
            Assert.False(answer.Json.TryGetProperty("devicesEnabled", out _));
            Assert.Equal(HttpStatusCode.NotFound, (await ReadAsync(disabled, SignInApi.DeviceViewPath, view, binding)).Status);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await ReadAsync(site, SignInApi.AuditViewPath, view, binding, new { before = (Guid?)null })).Status);

        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            "update team.membership set role = 'viewer' where team_id = @team and id = @id",
            Cancel,
            ("team", team.Team),
            ("id", membership)
        );
        Assert.Equal(HttpStatusCode.Forbidden, (await ReadAsync(site, SignInApi.TeamViewPath, view, binding)).Status);
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(site, SignInApi.AccountViewPath, view, binding)).Status);
        await look.RunAsync(
            "update team.membership set ends_at = now() where team_id = @team and id = @id",
            Cancel,
            ("team", team.Team),
            ("id", membership)
        );
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(site, SignInApi.AccountViewPath, view, binding)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(site, SignInApi.TeamViewPath, view, binding)).Status);
    }

    // Groups of 40 events of one time straddle the ends of the pages (50 and 100), and another account has as many at the same times.
    [Fact]
    public async Task AnAccountReadsAllItsOwnHistoryAPageAtATimeAndNoOtherAccounts()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            """
            insert into account.user_security_event (user_id, kind, at, detail)
            select u, 'planted', now() - interval '1 day' - n / 40 * interval '1 minute', null
            from generate_series(1, 130) n, unnest(array[@alpha, @bravo]) u
            """,
            Cancel,
            ("alpha", alpha.User),
            ("bravo", bravo.User)
        );
        var teamPass = await TeamPassAsync(alpha.Team, alpha.User);
        var (code, view, verifier) = await IssueAsync(site, teamPass);
        var token = await RedeemAsync(site, code, verifier);
        var binding = BindingOf(token);
        var pass = Secret.New();
        await look.RunAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, null, @pass, now() + interval '5 minutes')",
            Cancel,
            ("user", alpha.User),
            ("pass", pass.Hash)
        );
        const string newestFirst = "select array_agg(id order by at desc, id desc) from account.user_security_event where user_id = @user";
        var all = await look.ScalarAsync<Guid[]>(newestFirst, Cancel, ("user", alpha.User));
        var bravos = await look.ScalarAsync<Guid[]>(newestFirst, Cancel, ("user", bravo.User));

        Task<Answer> EventsByViewAsync(Guid? before) => ReadAsync(site, SignInApi.AccountEventsViewPath, view, binding, new { before });
        Task<Answer> EventsByPassAsync(Guid? before) => site.PostAsync(SignInApi.ReadAccountEventsPath, JsonSerializer.Serialize(new { pass = pass.Text, before }));
        static Guid[] IdsOf(Answer answer, string list) => [.. answer.Json.GetProperty(list).EnumerateArray().Select(each => each.GetProperty("id").GetGuid())];

        foreach (var (account, events) in new (Answer, Func<Guid?, Task<Answer>>)[]
        {
            (await ReadAsync(site, SignInApi.AccountViewPath, view, binding), EventsByViewAsync),
            (await site.PostAsync(SignInApi.ReadAccountPath, JsonSerializer.Serialize(new { pass = pass.Text })), EventsByPassAsync),
        })
        {
            Assert.Equal(HttpStatusCode.OK, account.Status);
            Assert.Equal(all.Take(5), IdsOf(account, "events"));
            Assert.True(account.Json.GetProperty("moreEvents").GetBoolean());
            var seen = new List<Guid>();
            for (var more = true; more;)
            {
                var next = await events(seen.Count == 0 ? null : seen[^1]);
                Assert.Equal((HttpStatusCode.OK, true), (next.Status, next.NoStore));
                var ids = IdsOf(next, "entries");
                Assert.InRange(ids.Length, 1, SignInApi.EventsAtATime);
                seen.AddRange(ids);
                more = next.Json.GetProperty("more").GetBoolean();
            }

            Assert.Equal(all, seen);
            foreach (var cursor in new[] { all[^1], bravos[0], Guid.CreateVersion7() })
            {
                Assert.Equal("""{"entries":[],"more":false}""", (await events(cursor)).Body);
            }
        }

        var before = all[0];
        Assert.All(
            new[]
            {
                await ReadAsync(site, SignInApi.AccountEventsViewPath, view, Secret.New().Text, new { before }),
                await ReadAsync(site, SignInApi.AccountEventsViewPath, view, binding),
                await ReadAsync(site, SignInApi.AccountEventsViewPath, view, binding, new { before, user = bravo.User }),
                await site.PostAsync(SignInApi.ReadAccountEventsPath, JsonSerializer.Serialize(new { pass = teamPass, before })),
                await site.PostAsync(SignInApi.ReadAccountEventsPath, JsonSerializer.Serialize(new { pass = pass.Text, before, user = bravo.User })),
            },
            refused => Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (refused.Status, refused.Body))
        );
        Assert.Equal(HttpStatusCode.OK, (await site.RevokeAsync(token)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await EventsByViewAsync(before)).Status);
    }

    [Fact]
    public async Task AnUploaderApprovalRequiresFreshUnscopedTeamAuthorityAndCanBeRevokedByAnEngineer()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster, uploadsEnabled: true);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (membership, engineer) = await World.AddMemberAsync(cluster, alpha, "Engineer", "engineer", Cancel);
        var (_, viewer) = await World.AddMemberAsync(cluster, alpha, "Viewer", "viewer", Cancel);
        var ownerPass = await TeamPassAsync(alpha.Team, alpha.User);
        var bravoPass = await TeamPassAsync(bravo.Team, bravo.User);
        var engineerPass = await TeamPassAsync(alpha.Team, engineer);
        var viewerPass = await TeamPassAsync(alpha.Team, viewer);
        var stalePass = await TeamPassAsync(alpha.Team, alpha.User, fresh: false);
        var digest = Secret.New().Hash;
        var pairing = Base64Url.EncodeToString(digest);
        async Task<Answer> Approve(string pass, string code) =>
            await site.PostAsync(SignInApi.ApproveDevicePath, JsonSerializer.Serialize(new { pass, code, name = "Track laptop" }));
        async Task<Answer> Revoke(string pass, Guid id) =>
            await site.PostAsync(SignInApi.RevokeDevicePath, JsonSerializer.Serialize(new { pass, id }));

        Assert.Equal(HttpStatusCode.Forbidden, (await Approve(viewerPass, pairing)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Approve(stalePass, pairing)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Approve(engineerPass, pairing + "=")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Approve(engineerPass, pairing[..^1] + "B")).Status);
        Assert.Equal(HttpStatusCode.OK, (await Approve(engineerPass, pairing)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Approve(ownerPass, pairing)).Status);
        await using var look = cluster.AsSuperuser();
        var id = await look.ScalarAsync<Guid>(
            "select id from team.device where team_id = @team and membership_id = @membership and token_hash = @hash",
            Cancel, ("team", alpha.Team), ("membership", membership), ("hash", digest)
        );

        var (code, view, verifier) = await IssueAsync(site, engineerPass);
        var binding = BindingOf(await RedeemAsync(site, code, verifier));
        var answered = await ReadAsync(site, SignInApi.DeviceViewPath, view, binding);
        Assert.Equal(HttpStatusCode.OK, answered.Status);
        var device = Assert.Single(answered.Json.GetProperty("devices").EnumerateArray());
        Assert.Equal(id, device.GetProperty("id").GetGuid());
        Assert.Equal("Track laptop", device.GetProperty("name").GetString());
        Assert.Equal(new[] { "createdAt", "id", "lastSeenAt", "name" }, device.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(HttpStatusCode.BadRequest, (await Revoke(bravoPass, id)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Revoke(viewerPass, id)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Revoke(engineerPass, id)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Approve(ownerPass, pairing)).Status);
        Assert.Empty((await ReadAsync(site, SignInApi.DeviceViewPath, view, binding)).Json.GetProperty("devices").EnumerateArray());
        Assert.Equal(2L, await look.ScalarAsync<long>(
            "select count(*) from team.audit_outbox where team_id = @team and target_kind = 'device' and target_id = @id",
            Cancel, ("team", alpha.Team), ("id", id)
        ));

        var another = Base64Url.EncodeToString(Secret.New().Hash);
        Assert.Equal(HttpStatusCode.OK, (await Approve(engineerPass, another)).Status);
        await look.RunAsync("update team.membership set scoped = true where team_id = @team and id = @id",
            Cancel, ("team", alpha.Team), ("id", membership));
        Assert.Equal(HttpStatusCode.Forbidden, (await ReadAsync(site, SignInApi.DeviceViewPath, view, binding)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Approve(engineerPass, Base64Url.EncodeToString(Secret.New().Hash))).Status);

        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        Assert.IsType<SignInStep<MemberRemoved>.Done>(
            await new SignInDatabase(database).RemoveMemberAsync(Permissions.MembersRemove, Secret.HashOf(ownerPass)!, membership, Cancel));
        await World.JoinAsync(cluster, alpha.Team, engineer, "Returned engineer", "engineer", Cancel);
        Assert.Equal(0L, await look.ScalarAsync<long>(
            "select count(*) from team.device where team_id = @team and token_hash = @hash",
            Cancel, ("team", alpha.Team), ("hash", Secret.ThirtyTwoBytes(another)!)
        ));
    }

    [Fact]
    public async Task AClientIsLinkedByAFreshTouchAndIsNeverABrowser()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var production = new SignInSite(cluster, Deployment.Production);
        await using var look = cluster.AsSuperuser();
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (_, driver) = await World.AddMemberAsync(cluster, alpha, "Driver", "driver", Cancel);
        var (support, supporter) = await World.AddMemberAsync(cluster, alpha, "Support", "viewer", Cancel);
        await look.RunAsync(
            "update team.membership set support_reason = 'Looking into a report', by_operator = true, ends_at = created_at + interval '24 hours' where id = @id",
            Cancel, ("id", support));
        var pass = await TeamPassAsync(alpha.Team, driver);
        var verifier = Secret.New().Text;
        var challenge = Base64Url.EncodeToString(Pkce.ChallengeOf(verifier)!);
        Task<Answer> Link(SignInSite at, string by, string origin = SignInSite.Origin) =>
            at.PostAsync(SignInApi.LinkClientPath, JsonSerializer.Serialize(new { pass = by, challenge, name = " Laptop ", readOnly = true }), origin);
        Task<Answer> Redeem(string code, bool client) =>
            site.PostAsync(ApiRoutes.TokenPath, JsonSerializer.Serialize(new { code, verifier, cli = client }), origin: null, header: null);

        Assert.Equal(Answer.RefusedBody, (await Link(site, await TeamPassAsync(alpha.Team, driver, fresh: false))).Body);
        Assert.Equal(Answer.RefusedBody, (await Link(site, await TeamPassAsync(alpha.Team, supporter))).Body);
        Assert.Equal(Answer.RefusedBody, (await Link(production, pass, Deployment.Production.SignInOrigin)).Body);
        Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from account.auth_code where client = 'cli'", Cancel));

        var paste = (await Link(site, pass)).Json.GetProperty("paste").GetString()!.Split('.');
        var web = (await site.CodeAsync(pass, challenge)).Json.GetProperty("code").GetString()!;
        Assert.Equal(Answer.RefusedBody, (await Redeem(paste[0], client: false)).Body);
        Assert.Equal(Answer.RefusedBody, (await Redeem(web, client: true)).Body);
        Assert.Equal(["token"], (await Redeem(web, client: false)).Json.EnumerateObject().Select(each => each.Name));
        var linked = (await Redeem(paste[0], client: true)).Json;
        Assert.Equal((alpha.Team, "alpha"), (linked.GetProperty("team").GetGuid(), linked.GetProperty("teamName").GetString()));
        var token = linked.GetProperty("token").GetString()!;
        var hash = Secret.HashOf(token)!;

        Task<Guid> Enter(string entry) => World.AsServerAsync(cluster, hash, each => each.ScalarAsync<Guid>("select guard.cli_team_id(false)", Cancel), Cancel, entry);
        Assert.Equal(alpha.Team, await Enter("enter_cli"));
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Enter("enter"));
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(site, SignInApi.AccountViewPath, paste[1], BindingOf(token))).Status);
        Assert.Equal(HttpStatusCode.OK, (await site.RevokeAsync(token)).Status);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Enter("enter_cli"));
        Assert.Equal(
            $"cli linked: to team {alpha.Team}, read-only: Laptop; signed in / cli linked by person: read-only: Laptop",
            await look.ScalarAsync<string>(
                "select string_agg(case kind when 'signed in' then kind else kind || ': ' || detail end, '; ' order by kind) || (select ' / ' || action || ' by ' || actor_kind || ': ' || detail from team.audit_outbox where target_kind = 'cli') from account.user_security_event where user_id = @user",
                Cancel, ("user", driver)));
        Assert.DoesNotContain(site.Log.Lines, line => paste.Append(token).Append(verifier).Append(pass).Any(line.Contains));
    }

    [Fact]
    public async Task AnUploaderIsLinkedByAMemberWhoMayUploadAndHasNoFixedEnd()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var look = cluster.AsSuperuser();
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (membership, driver) = await World.AddMemberAsync(cluster, alpha, "Driver", "driver", Cancel);
        var pass = await TeamPassAsync(alpha.Team, driver);
        var verifier = Secret.New().Text;
        var challenge = Base64Url.EncodeToString(Pkce.ChallengeOf(verifier)!);
        Task<Answer> Link(bool readOnly = false, string kind = "uploader") =>
            site.PostAsync(SignInApi.LinkClientPath, JsonSerializer.Serialize(new { pass, challenge, name = "Garage PC", readOnly, kind }));

        Assert.Equal(Answer.RefusedBody, (await Link(readOnly: true)).Body);
        Assert.Equal(Answer.RefusedBody, (await Link(kind: "browser")).Body);
        foreach (var (member, may) in new[] { ("role = 'viewer'", false), ("role = 'driver', scoped = true", false), ("scoped = false", true) })
        {
            await look.RunAsync($"update team.membership set {member} where id = @id", Cancel, ("id", membership));
            Assert.Equal(may ? HttpStatusCode.OK : HttpStatusCode.BadRequest, (await Link()).Status);
        }

        var paste = (await Link()).Json.GetProperty("paste").GetString()!.Split('.');
        var made = (await site.PostAsync(ApiRoutes.TokenPath, JsonSerializer.Serialize(new { code = paste[0], verifier, cli = true }), origin: null, header: null)).Json;
        var token = made.GetProperty("token").GetString()!;
        Assert.Equal((alpha.Team, "alpha"), (made.GetProperty("team").GetGuid(), made.GetProperty("teamName").GetString()));
        Assert.Equal(alpha.Team, await World.AsServerAsync(cluster, Secret.HashOf(token)!, each => each.ScalarAsync<Guid>("select guard.uploader_team_id()", Cancel), Cancel, "enter_uploader"));
        Assert.Equal(HttpStatusCode.BadRequest, (await ReadAsync(site, SignInApi.AccountViewPath, paste[1], BindingOf(token))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.TeamViewPath, JsonSerializer.Serialize(new { view = paste[1], binding = BindingOf(token) }),
            origin: null, header: null, dress: request => request.Headers.Add("Authorization", "Bearer " + token))).Status);
        Assert.Equal(
            $"uploader, Garage PC, infinity; uploader linked: to team {alpha.Team}, uploads only: Garage PC; uploader linked by person: uploads only: Garage PC",
            await look.ScalarAsync<string>(
                """
                select concat_ws('; ', (select concat_ws(', ', kind, device_name, expires_at) from account.sign_in where user_id = @user),
                    (select kind || ': ' || detail from account.user_security_event where user_id = @user),
                    (select action || ' by ' || actor_kind || ': ' || detail from team.audit_outbox where target_kind = 'uploader'))
                """, Cancel, ("user", driver)));
    }

    // The owner's own link, so that its kind alone refuses it: the same row is answered as a client's or a browser's.
    [Fact]
    public async Task AnUploadersTokenOpensNoView()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var look = cluster.AsSuperuser();
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (pass, verifier) = (await TeamPassAsync(alpha.Team, alpha.User), Secret.New().Text);
        var challenge = Base64Url.EncodeToString(Pkce.ChallengeOf(verifier)!);
        var link = await site.PostAsync(SignInApi.LinkClientPath, JsonSerializer.Serialize(new { pass, challenge, name = "Garage PC", readOnly = false, kind = "uploader" }));
        var paste = link.Json.GetProperty("paste").GetString()!.Split('.');
        var token = (await site.PostAsync(ApiRoutes.TokenPath, JsonSerializer.Serialize(new { code = paste[0], verifier, cli = true }), origin: null, header: null)).Json.GetProperty("token").GetString()!;
        async Task Answers(string kind, HttpStatusCode program, HttpStatusCode page)
        {
            await look.RunAsync("update account.sign_in set kind = @kind where credential_hash = @hash", Cancel, ("kind", kind), ("hash", Secret.HashOf(token)!));
            foreach (var path in new[] { SignInApi.TeamViewPath, SignInApi.AuditViewPath, SignInApi.AccountViewPath, SignInApi.AccountEventsViewPath })
            {
                var paged = path == SignInApi.AuditViewPath || path == SignInApi.AccountEventsViewPath;
                var body = new { view = paste[1], binding = BindingOf(token) };
                var own = await site.PostAsync(path, paged ? JsonSerializer.Serialize(new { body.view, body.binding, before = (Guid?)null }) : JsonSerializer.Serialize(body),
                    origin: null, header: null, dress: request => request.Headers.Add("Authorization", "Bearer " + token));
                var asPage = await ReadAsync(site, path, body.view, body.binding, paged ? new { before = (Guid?)null } : null);
                // The account's two are the browser's alone, whatever program asks.
                var expected = path == SignInApi.TeamViewPath || path == SignInApi.AuditViewPath ? program : HttpStatusCode.Forbidden;
                Assert.Equal((path, expected, page), (path, own.Status, asPage.Status));
                Assert.All(new[] { own, asPage }.Where(each => each.Status != HttpStatusCode.OK), each =>
                    Assert.Equal(each.Status == HttpStatusCode.Forbidden ? """{"error":"forbidden"}""" : Answer.RefusedBody, each.Body));
            }
        }

        await Answers("uploader", HttpStatusCode.BadRequest, HttpStatusCode.BadRequest);
        await Answers("cli", HttpStatusCode.OK, HttpStatusCode.BadRequest);
        await Answers("browser", HttpStatusCode.BadRequest, HttpStatusCode.OK);
    }

    [Fact]
    public async Task AClientReadsTheTeamsViewsAsItsMembersBrowserAndOnlyWithItsOwnToken()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster, uploadsEnabled: true);
        await using var look = cluster.AsSuperuser();
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (membership, admin) = await World.AddMemberAsync(cluster, alpha, "Admin", "admin", Cancel);
        async Task<(string View, string Token)> Linked(Guid team, Guid user, bool readOnly)
        {
            var verifier = Secret.New().Text;
            var challenge = Base64Url.EncodeToString(Pkce.ChallengeOf(verifier)!);
            var pass = await TeamPassAsync(team, user);
            var paste = (await site.PostAsync(SignInApi.LinkClientPath, JsonSerializer.Serialize(new { pass, challenge, name = "Laptop", readOnly }))).Json.GetProperty("paste").GetString()!.Split('.');
            var made = await site.PostAsync(ApiRoutes.TokenPath, JsonSerializer.Serialize(new { code = paste[0], verifier, cli = true }), origin: null, header: null);
            return (paste[1], made.Json.GetProperty("token").GetString()!);
        }

        Task<Answer> Client(string path, string view, string binding, string bearer) =>
            site.PostAsync(
                path,
                path == SignInApi.AuditViewPath ? JsonSerializer.Serialize(new { view, binding, before = (Guid?)null }) : JsonSerializer.Serialize(new { view, binding }),
                origin: null, header: null, dress: request => request.Headers.Add("Authorization", "Bearer " + bearer));

        var (code, view, verifier) = await IssueAsync(site, await TeamPassAsync(alpha.Team, admin));
        var token = await RedeemAsync(site, code, verifier);
        var (client, reader) = (await Linked(alpha.Team, admin, false), await Linked(alpha.Team, admin, true));
        var foreign = await Linked(bravo.Team, bravo.User, false);
        string[] paths = [SignInApi.TeamViewPath, SignInApi.AuditViewPath, SignInApi.DeviceViewPath];
        async Task<HttpStatusCode[]> Alike()
        {
            var answers = new List<HttpStatusCode>();
            foreach (var path in paths)
            {
                var browser = await ReadAsync(site, path, view, BindingOf(token), path == SignInApi.AuditViewPath ? new { before = (Guid?)null } : null);
                foreach (var own in new[] { client, reader })
                {
                    Assert.Equal(browser, await Client(path, own.View, BindingOf(own.Token), own.Token));
                }

                answers.Add(browser.Status);
            }

            return [.. answers];
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK], await Alike());
        foreach (var path in paths)
        {
            foreach (var refused in new[]
            {
                await Client(path, client.View, client.View, client.Token), // the pasted text and no proof
                await Client(path, client.View, BindingOf(reader.Token), reader.Token), // another client's proof and token
                await Client(path, client.View, BindingOf(client.Token), foreign.Token),
                await Client(path, client.View, BindingOf(client.Token), "no-token"),
                await Client(path, view, BindingOf(token), token), // a browser in a client's form
                await ReadAsync(site, path, client.View, BindingOf(client.Token), path == SignInApi.AuditViewPath ? new { before = (Guid?)null } : null), // and the reverse
            })
            {
                Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (refused.Status, refused.Body));
            }
        }

        Assert.Equal(bravo.Team, (await Client(SignInApi.TeamViewPath, foreign.View, BindingOf(foreign.Token), foreign.Token)).Json.GetProperty("team").GetProperty("id").GetGuid());
        await look.RunAsync("update team.membership set role = 'engineer' where id = @id", Cancel, ("id", membership));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.OK], await Alike());
        Assert.DoesNotContain(site.Log.Lines, line => new[] { client.Token, client.View, reader.Token }.Any(line.Contains));
    }

    [Fact]
    public async Task ClientsAreListedAndEndedByTheirPersonAndTheTeamsOwnerOrAdmin()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        await using var look = cluster.AsSuperuser();
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (membership, engineer) = await World.AddMemberAsync(cluster, alpha, "Engineer", "engineer", Cancel);
        await World.JoinAsync(cluster, bravo.Team, engineer, "Engineer", "viewer", Cancel);
        var (_, admin) = await World.AddMemberAsync(cluster, alpha, "Admin", "admin", Cancel);
        async Task<Guid> SignedIn(Guid team, Guid user, string kind = "cli") =>
            await look.ScalarAsync<Guid>("select id from account.sign_in where credential_hash = @hash", Cancel, ("hash", await World.SignInAsync(cluster, team, user, Cancel, kind)));
        var owners = await SignedIn(alpha.Team, alpha.User);
        var (inAlpha, inBravo, browser) = (await SignedIn(alpha.Team, engineer), await SignedIn(bravo.Team, engineer, "uploader"), await SignedIn(alpha.Team, engineer, "browser"));
        await look.RunAsync("delete from account.sign_in_use where sign_in_id = @id", Cancel, ("id", browser));
        // An uploader is listed through its longer idle time, and a client is not.
        await look.RunAsync("update account.sign_in_use set last_seen_at = now() - interval '100 days' where sign_in_id in (@uploader, @idle)", Cancel,
            ("uploader", inBravo), ("idle", await SignedIn(alpha.Team, engineer)));
        var (ownersPass, engineersPass) = (await TeamPassAsync(alpha.Team, alpha.User), await TeamPassAsync(alpha.Team, engineer));
        async Task<JsonElement> Seen(string pass, string path)
        {
            var (code, view, verifier) = await IssueAsync(site, pass);
            return (await ReadAsync(site, path, view, BindingOf(await RedeemAsync(site, code, verifier)))).Json;
        }
        static IEnumerable<Guid> Ids(JsonElement page) => page.GetProperty("clis").EnumerateArray().Select(each => each.GetProperty("id").GetGuid());
        async Task<HttpStatusCode> End(string pass, Guid id) =>
            (await site.PostAsync(SignInApi.EndClientPath, JsonSerializer.Serialize(new { pass, id }))).Status;

        var whole = await Seen(ownersPass, SignInApi.TeamViewPath);
        Assert.Equal([owners, inAlpha], Ids(whole));
        Assert.Equal("Engineer", whole.GetProperty("clis")[1].GetProperty("person").GetString());
        Assert.Equal(JsonValueKind.Null, whole.GetProperty("members").EnumerateArray().Single(each => each.GetProperty("membership").GetGuid() == membership).GetProperty("lastActive").ValueKind);
        Assert.Equal([inAlpha], Ids(await Seen(engineersPass, SignInApi.TeamViewPath)));
        var own = await Seen(engineersPass, SignInApi.AccountViewPath);
        Assert.Equal([inAlpha, inBravo], Ids(own));
        Assert.Equal(["cli", "uploader"], own.GetProperty("clis").EnumerateArray().Select(each => each.GetProperty("kind").GetString()));

        Assert.Equal(HttpStatusCode.BadRequest, await End(engineersPass, owners));
        Assert.Equal(HttpStatusCode.BadRequest, await End(engineersPass, browser));
        Assert.Equal(HttpStatusCode.BadRequest, await End(ownersPass, inBravo));
        Assert.Equal(HttpStatusCode.OK, await End(await TeamPassAsync(alpha.Team, admin), inAlpha));
        Assert.Equal(HttpStatusCode.OK, await End(await TeamPassAsync(null, engineer), inBravo));
        Assert.Empty(Ids(await Seen(engineersPass, SignInApi.AccountViewPath)));
        Assert.Equal(
            $"cli unlinked {inAlpha} linked by {engineer}: A laptop; uploader unlinked {inBravo} linked by {engineer}: A laptop",
            await look.ScalarAsync<string>("select string_agg(concat_ws(' ', action, target_id, detail), '; ' order by at) from team.audit_outbox where action like '% unlinked'", Cancel));
    }

    private async Task<string> TeamPassAsync(Guid? team, Guid user, bool fresh = true)
    {
        var pass = Secret.New();
        await World.AsSignInAsync(
            cluster,
            connection => connection.RunAsync(
                "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @pass, @ends)",
                Cancel, ("user", user), ("team", (object?)team ?? DBNull.Value), ("pass", pass.Hash),
                ("ends", DateTimeOffset.UtcNow.AddMinutes(fresh ? 5 : 1))
            ),
            Cancel
        );
        return pass.Text;
    }

    private static Task<Answer> ReadAsync(SignInSite site, string route, string view, string binding, object? arguments = null)
    {
        var body = new Dictionary<string, object?> { ["view"] = view, ["binding"] = binding };
        if (arguments is not null)
        {
            foreach (var property in JsonSerializer.SerializeToElement(arguments).EnumerateObject())
            {
                body.Add(property.Name, property.Value);
            }
        }

        return site.PostAsync(route, JsonSerializer.Serialize(body));
    }

    private static async Task<(string Code, string View, string Verifier)> IssueAsync(SignInSite site, string pass)
    {
        var verifier = Secret.New().Text;
        var issued = await site.CodeAsync(pass, Base64Url.EncodeToString(Pkce.ChallengeOf(verifier)!));
        Assert.Equal(HttpStatusCode.OK, issued.Status);
        var code = issued.Json.GetProperty("code").GetString()!;
        var view = issued.Json.GetProperty("view").GetString()!;
        Assert.NotEqual(code, view);
        Assert.DoesNotContain(view, issued.Json.GetProperty("returnTo").GetString()!);
        return (code, view, verifier);
    }

    private static async Task<string> RedeemAsync(SignInSite site, string code, string verifier)
    {
        var redeemed = await site.TokenAsync(code, verifier);
        Assert.Equal(HttpStatusCode.OK, redeemed.Status);
        Assert.Equal("token", Assert.Single(redeemed.Json.EnumerateObject()).Name);
        return redeemed.Json.GetProperty("token").GetString()!;
    }

    private static string BindingOf(string token) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes("inferno-view-browser-v1\n" + Session.MarkOf(Secret.ThirtyTwoBytes(token)!))));

    private async Task<DateTime> LastSeenAsync(string token)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<DateTime>(
            "select u.last_seen_at from account.sign_in_use u join account.sign_in s on s.id = u.sign_in_id where s.credential_hash = @hash",
            Cancel,
            ("hash", Secret.HashOf(token)!)
        );
    }
}
