using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// Revoking an invitation through the sign-in service's route (#434, slice 6): who may revoke
/// which (the owner any but an owner's; an admin any but an admin's they did not make; an
/// engineer their own; nobody else any), what a revocation writes (revoked_at and the team's
/// audit row, the address kept) and what the page is told, and every refusal alike, with the one
/// answer that says nothing of why and nothing written. The passes are planted in the database.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class RevokeInvitationApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private async Task HandAsync(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    /// <summary>A pass planted in the database, the account's or a team's, ending after <paramref name="lasts"/>: the token the page would hold.</summary>
    private async Task<string> PlantedPassAsync(Guid user, Guid? team, string lasts = "5 minutes")
    {
        var pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await HandAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + cast(@lasts as interval))",
            ("user", user),
            ("team", team is { } given ? given : (object)DBNull.Value),
            ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass))),
            ("lasts", lasts)
        );
        return pass;
    }

    private Task<Guid> PersonOfAsync(Guid membership) =>
        Look<Guid>("select person_id from team.membership where id = @membership", ("membership", membership));

    /// <summary>An invitation planted in the team, pending unless told otherwise: its id.</summary>
    private async Task<Guid> InvitationAsync(Guid team, string role, Guid? by, string state = "pending")
    {
        var id = Guid.CreateVersion7();
        await HandAsync(
            $"""
            insert into team.invitation (team_id, id, email, role, invited_by, token_hash, expires_at, accepted_at, revoked_at)
            values (
                @team, @id, {(state == "accepted" ? "null" : "@email")}, @role, @by, @hash,
                now() + {(state == "expired" ? "interval '-1 minute'" : "interval '7 days'")},
                {(state == "accepted" ? "now()" : "null")},
                {(state == "revoked" ? "now()" : "null")}
            )
            """,
            ("team", team),
            ("id", id),
            ("email", $"invited-{id:N}@example.com"),
            ("role", role),
            ("by", by is { } inviter ? inviter : (object)DBNull.Value),
            ("hash", World.MadeUp())
        );
        return id;
    }

    private static string Body(string pass, Guid invitation) => new JsonObject { ["pass"] = pass, ["invitation"] = invitation }.ToJsonString();

    /// <summary>A team with its owner, an admin, a second admin, an engineer, a second engineer, a driver, a viewer and a support membership; and a second team.</summary>
    private sealed record Crew(
        TeamOf Alpha,
        TeamOf Bravo,
        (Guid Membership, Guid User, Guid Person) Admin,
        (Guid Membership, Guid User, Guid Person) OtherAdmin,
        (Guid Membership, Guid User, Guid Person) Engineer,
        (Guid Membership, Guid User, Guid Person) OtherEngineer,
        (Guid Membership, Guid User, Guid Person) Driver,
        (Guid Membership, Guid User, Guid Person) Viewer,
        (Guid Membership, Guid User, Guid Person) Support
    );

    private async Task<Crew> CrewAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        async Task<(Guid, Guid, Guid)> MemberAsync(string name, string role)
        {
            var (membership, user) = await World.AddMemberAsync(cluster, alpha, name, role, Cancel);
            return (membership, user, await PersonOfAsync(membership));
        }

        var support = await MemberAsync("Sam Support", "viewer");
        await HandAsync(
            "update team.membership set support_reason = 'Looking into a report from the team', by_operator = true, ends_at = created_at + interval '24 hours' where id = @id",
            ("id", support.Item1)
        );
        return new Crew(
            alpha,
            bravo,
            await MemberAsync("Ada Admin", "admin"),
            await MemberAsync("Abe Admin", "admin"),
            await MemberAsync("Eve Engineer", "engineer"),
            await MemberAsync("Eli Engineer", "engineer"),
            await MemberAsync("Dan Driver", "driver"),
            await MemberAsync("Val Viewer", "viewer"),
            support
        );
    }

    private Task<long> RevokedRowsAsync(Guid invitation) =>
        Look<long>("select count(*) from team.invitation where id = @id and revoked_at is not null", ("id", invitation));

    private Task<long> AuditRowsAsync(Guid invitation) =>
        Look<long>("select count(*) from team.audit_outbox where action = 'invitation revoked' and target_id = @id", ("id", invitation));

    /// <summary>
    /// The owner revokes a pending invitation another made: the answer says so and nothing more;
    /// the row is revoked and keeps its address, which the day's count needs (0006); the team's
    /// audit row names the owner's person, the invitation and its role, and not the address; the
    /// members page no longer shows it; and a second revocation of it is refused.
    /// </summary>
    [Fact]
    public async Task TheOwnerRevokesAPendingInvitationWhichKeepsItsAddressAndIsAudited()
    {
        var crew = await CrewAsync();
        var invitation = await InvitationAsync(crew.Alpha.Team, "driver", crew.Admin.Person);
        await using var site = new SignInSite(cluster);
        var pass = await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team);

        var revoked = await site.PostAsync(SignInApi.RevokeInvitationPath, Body(pass, invitation));

        Assert.Equal((HttpStatusCode.OK, true, "application/json"), (revoked.Status, revoked.NoStore, revoked.MediaType));
        Assert.Equal("""{"revoked":true}""", revoked.Body);
        Assert.Equal(
            ($"invited-{invitation:N}@example.com", true, false),
            (
                await Look<string>("select email from team.invitation where id = @id", ("id", invitation)),
                await Look<bool>("select revoked_at is not null from team.invitation where id = @id", ("id", invitation)),
                await Look<bool>("select accepted_at is not null from team.invitation where id = @id", ("id", invitation))
            )
        );
        Assert.Equal(
            $"{crew.Alpha.Person} person invitation revoked {invitation} invitation role driver",
            await Look<string>(
                "select concat_ws(' ', actor_id, actor_kind, action, target_id, target_kind, detail) from team.audit_outbox where action = 'invitation revoked' and team_id = @team",
                ("team", crew.Alpha.Team)
            )
        );

        var page = await site.PostAsync(SignInApi.ReadMembersPath, new JsonObject { ["pass"] = pass }.ToJsonString());
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.DoesNotContain(invitation.ToString(), page.Body, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.RevokeInvitationPath, Body(pass, invitation))).Status);
        Assert.Equal(1L, await AuditRowsAsync(invitation));
    }

    /// <summary>
    /// Who may revoke which, through the route, each on an invitation of its own: what is done is
    /// revoked with its audit row, and what is refused is the one 400, still pending, with no
    /// audit row. The members page tells each reader the same, invitation by invitation, as
    /// mayRevoke. Nobody revokes an owner's invitation, which is the operator's.
    /// </summary>
    [Fact]
    public async Task EachRoleRevokesWhatItMayAndNothingElse()
    {
        var crew = await CrewAsync();
        var owner = (crew.Alpha.User, crew.Alpha.Person, "owner");
        var admin = (crew.Admin.User, crew.Admin.Person, "admin");
        var engineer = (crew.Engineer.User, crew.Engineer.Person, "engineer");
        (Guid User, Guid Person, string Name)[] none =
        [
            (crew.Driver.User, crew.Driver.Person, "driver"),
            (crew.Viewer.User, crew.Viewer.Person, "viewer"),
            (crew.Support.User, crew.Support.Person, "support"),
        ];

        // What each invitation is: its role and who made it; and who may revoke it.
        (string Role, Guid? By, string[] May)[] kinds =
        [
            ("owner", null, []),
            ("admin", crew.Alpha.Person, ["owner"]),
            ("admin", crew.Admin.Person, ["owner", "admin"]),
            ("admin", crew.OtherAdmin.Person, ["owner"]),
            ("engineer", crew.OtherAdmin.Person, ["owner", "admin"]),
            ("driver", crew.Alpha.Person, ["owner", "admin"]),
            ("viewer", crew.Engineer.Person, ["owner", "admin", "engineer"]),
            ("driver", crew.OtherEngineer.Person, ["owner", "admin"]),
            ("engineer", Guid.CreateVersion7(), ["owner", "admin"]),
        ];

        await using var site = new SignInSite(cluster);
        foreach (var (user, _, name) in new[] { owner, admin, engineer }.Concat(none))
        {
            var invitations = new List<Guid>();
            foreach (var (role, by, _) in kinds)
            {
                invitations.Add(await InvitationAsync(crew.Alpha.Team, role, by));
            }

            var pass = await PlantedPassAsync(user, crew.Alpha.Team);
            var read = await site.PostAsync(SignInApi.ReadMembersPath, new JsonObject { ["pass"] = pass }.ToJsonString());
            if (read.Status == HttpStatusCode.OK)
            {
                var told = read
                    .Json.GetProperty("invitations")
                    .EnumerateArray()
                    .ToDictionary(each => each.GetProperty("invitation").GetGuid(), each => each.GetProperty("mayRevoke").GetBoolean());
                foreach (var (invitation, index) in invitations.Select((each, index) => (each, index)))
                {
                    // An engineer is shown only the invitations they made, each of which they may revoke.
                    if (told.TryGetValue(invitation, out var may))
                    {
                        Assert.True(kinds[index].May.Contains(name) == may, $"{name} is told mayRevoke {may} of an invitation as {kinds[index].Role}");
                    }
                    else
                    {
                        Assert.Equal("engineer", name);
                        Assert.NotEqual(crew.Engineer.Person, kinds[index].By);
                    }
                }
            }
            else
            {
                Assert.Contains(name, none.Select(each => each.Name));
            }

            foreach (var (invitation, index) in invitations.Select((each, index) => (each, index)))
            {
                var may = kinds[index].May.Contains(name);
                var answer = await site.PostAsync(SignInApi.RevokeInvitationPath, Body(pass, invitation));
                Assert.True(
                    (may ? HttpStatusCode.OK : HttpStatusCode.BadRequest) == answer.Status,
                    $"{name} revoking an invitation as {kinds[index].Role} was answered {answer.Status}"
                );
                Assert.Equal((may ? 1L : 0L, may ? 1L : 0L), (await RevokedRowsAsync(invitation), await AuditRowsAsync(invitation)));
            }
        }
    }

    /// <summary>
    /// Refused alike, with the one answer and nothing written, its reason in the log alone: an
    /// invitation of another team, one accepted, revoked, expired or that does not exist; the
    /// account's pass, an expired pass, another team's pass, a pass of a member removed since; a
    /// body that is not the route's.
    /// </summary>
    [Fact]
    public async Task EveryOtherRevocationIsRefusedAlikeAndWritesNothing()
    {
        var crew = await CrewAsync();
        var pending = await InvitationAsync(crew.Alpha.Team, "driver", crew.Alpha.Person);
        var bravos = await InvitationAsync(crew.Bravo.Team, "driver", crew.Bravo.Person);
        var owners = await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team);
        var removed = await PlantedPassAsync(crew.Driver.User, crew.Alpha.Team);
        await HandAsync("delete from team.membership where id = @id", ("id", crew.Driver.Membership));
        var audited = await Look<long>("select count(*) from team.audit_outbox");

        await using var site = new SignInSite(cluster);
        (string What, string Body, string Why)[] refusals =
        [
            ("another team's invitation", Body(owners, bravos), "no pending invitation of the pass's team has the id"),
            ("an accepted one", Body(owners, await InvitationAsync(crew.Alpha.Team, "driver", crew.Alpha.Person, "accepted")), "no pending invitation"),
            ("a revoked one", Body(owners, await InvitationAsync(crew.Alpha.Team, "driver", crew.Alpha.Person, "revoked")), "no pending invitation"),
            ("an expired one", Body(owners, await InvitationAsync(crew.Alpha.Team, "driver", crew.Alpha.Person, "expired")), "no pending invitation"),
            ("one that does not exist", Body(owners, Guid.CreateVersion7()), "no pending invitation"),
            ("the account's pass", Body(await PlantedPassAsync(crew.Alpha.User, null), pending), "the pass is not an unexpired team's pass"),
            ("an expired pass", Body(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team, "-1 second"), pending), "the pass is not an unexpired team's pass"),
            ("another team's pass", Body(await PlantedPassAsync(crew.Bravo.User, crew.Bravo.Team), pending), "no pending invitation of the pass's team has the id"),
            ("a member removed since the pass", Body(removed, pending), "the pass is not an unexpired team's pass"),
            ("a pass that is no pass", Body("not-a-pass", pending), "the pass is not 32 bytes"),
            ("no invitation", new JsonObject { ["pass"] = owners }.ToJsonString(), "the body is not the route's JSON"),
            ("an invitation that is no id", new JsonObject { ["pass"] = owners, ["invitation"] = "alpha" }.ToJsonString(), "the body is not the route's JSON"),
        ];
        foreach (var (what, body, why) in refusals)
        {
            var mark = site.Log.Lines.Count;
            var answer = await site.PostAsync(SignInApi.RevokeInvitationPath, body);
            Assert.True(answer.Status == HttpStatusCode.BadRequest, $"{what}: {answer.Status}");
            Assert.Equal(Answer.RefusedBody, answer.Body);
            Assert.True(
                site.Log.Since(mark).Any(line => line.Contains("invitation revoke", StringComparison.Ordinal) && line.Contains(why, StringComparison.Ordinal)),
                $"{what}: the log has no refusal for {why}: {string.Join(" | ", site.Log.Since(mark))}"
            );
        }

        Assert.Equal((0L, 0L), (await RevokedRowsAsync(pending), await RevokedRowsAsync(bravos)));
        Assert.Equal(audited, await Look<long>("select count(*) from team.audit_outbox"));
    }
}
