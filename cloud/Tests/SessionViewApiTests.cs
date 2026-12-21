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
        await using var site = new SignInSite(cluster);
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
            new[] { "account", "invitations", "role", "scoped", "team" },
            engineer.Json.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
        );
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
