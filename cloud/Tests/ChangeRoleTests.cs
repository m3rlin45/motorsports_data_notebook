using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Server;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// A member's role changed on the members page (#434 B4; #433, rulings 90, 91, 103 and 104; slice
/// 6), through the sign-in service's route: who may change whose role and to what, the one refusal
/// for all else, what each change leaves (the membership's audit row naming the acting person, the
/// member's account told, the scoped mark cleared on an admin, and the invitations a lowered role
/// could not have made revoked), the statement's own rules, and the whole path after: the member's
/// next request reads the new role, and nothing of theirs is ended.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ChangeRoleTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Body(string pass, Guid membership, string role) =>
        new JsonObject { ["pass"] = pass, ["membership"] = membership.ToString("D"), ["role"] = role }.ToJsonString();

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

    /// <summary>
    /// A membership as a change of its role leaves it: its role and whether it is scoped; each of its
    /// audit rows of a change by the sign-in service (the crew's changes by hand are the superuser's),
    /// as who acted, their id and the role it records; and each of its account's events of a role
    /// changed, with its detail.
    /// </summary>
    private Task<string> StateOfAsync((Guid Membership, Guid User) member) =>
        Look<string>(
            """
            select m.role || case when m.scoped then ' scoped' else '' end
                || '; audited: ' || coalesce((
                    select string_agg(a.actor_kind || ' ' || coalesce(a.actor_id::text, '-') || ' ' || substring(a.detail from 'role ([a-z]+)'), ', ' order by a.at)
                    from team.audit_outbox a
                    where a.target_id = m.id and a.action = 'membership changed' and a.actor_kind <> ('database role ' || current_user)), 'none')
                || '; told: ' || coalesce((
                    select string_agg(e.detail, ', ' order by e.at)
                    from account.user_security_event e where e.user_id = m.user_id and e.kind = 'role changed'), 'none')
            from team.membership m where m.id = @id
            """,
            ("id", member.Membership)
        );

    /// <summary>
    /// Alpha's owner and a member of every other role (two admins), a support membership, a member
    /// whose person is removed and one whose membership ended; and bravo, of which the driver is a
    /// member too.
    /// </summary>
    private sealed record Crew(
        TeamOf Alpha,
        TeamOf Bravo,
        (Guid Membership, Guid User) Admin,
        (Guid Membership, Guid User) OtherAdmin,
        (Guid Membership, Guid User) Engineer,
        (Guid Membership, Guid User) Driver,
        (Guid Membership, Guid User) Viewer,
        (Guid Membership, Guid User) Support,
        (Guid Membership, Guid User) Removed,
        (Guid Membership, Guid User) Ended,
        Guid DriverInBravo
    );

    private async Task<Crew> CrewAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var otherAdmin = await World.AddMemberAsync(cluster, alpha, "Abe Admin", "admin", Cancel);
        var engineer = await World.AddMemberAsync(cluster, alpha, "Eve Engineer", "engineer", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        var viewer = await World.AddMemberAsync(cluster, alpha, "Val Viewer", "viewer", Cancel);
        var support = await World.AddMemberAsync(cluster, alpha, "Sam Support", "viewer", Cancel);
        var removed = await World.AddMemberAsync(cluster, alpha, "Rob Removed", "driver", Cancel);
        var ended = await World.AddMemberAsync(cluster, alpha, "Ed Ended", "viewer", Cancel);
        await HandAsync(
            "update team.membership set support_reason = 'Looking into a report from the team', by_operator = true, ends_at = created_at + interval '24 hours' where id = @id",
            ("id", support.Membership)
        );
        await HandAsync("update team.person set removed_at = now() where id = @person", ("person", await PersonOfAsync(removed.Membership)));
        await HandAsync("update team.membership set ends_at = now() - interval '1 hour' where id = @id", ("id", ended.Membership));
        var driverInBravo = await World.JoinAsync(cluster, bravo.Team, driver.User, "Dan Driver", "driver", Cancel);
        return new Crew(alpha, bravo, admin, otherAdmin, engineer, driver, viewer, support, removed, ended, driverInBravo);
    }

    /// <summary>
    /// The owner changes an admin's, an engineer's and a driver's role, scoped members' too. A
    /// scoped engineer made an admin is no longer scoped, and stays so made a driver again (#433,
    /// ruling 103); a scoped driver made a viewer stays scoped. Each change is one audit row of the
    /// membership, naming the owner's person as who acted, and one event of the member's account,
    /// naming the team by its name, both roles and the scoped mark taken away.
    /// </summary>
    [Fact]
    public async Task TheOwnerChangesTheRoleOfEveryMemberButTheOwnerAndASupportMembership()
    {
        var crew = await CrewAsync();
        await HandAsync("update team.membership set scoped = true where id in (@driver, @engineer)", ("driver", crew.Driver.Membership), ("engineer", crew.Engineer.Membership));
        await using var site = new SignInSite(cluster);
        var owners = await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team);

        foreach (var (member, role) in new[] { (crew.Admin, "engineer"), (crew.Engineer, "admin"), (crew.Driver, "viewer"), (crew.Engineer, "driver") })
        {
            var answer = await site.PostAsync(SignInApi.ChangeRolePath, Body(owners, member.Membership, role));
            Assert.Equal((HttpStatusCode.OK, """{"changed":true}""", true), (answer.Status, answer.Body, answer.NoStore));
        }

        var owner = $"person {crew.Alpha.Person}";
        Assert.Equal($"engineer; audited: {owner} engineer; told: in the team alpha, from admin to engineer", await StateOfAsync(crew.Admin));
        Assert.Equal(
            $"driver; audited: {owner} admin, {owner} driver; told: in the team alpha, from engineer to admin, no longer scoped, in the team alpha, from admin to driver",
            await StateOfAsync(crew.Engineer)
        );
        Assert.Equal($"viewer scoped; audited: {owner} viewer; told: in the team alpha, from driver to viewer", await StateOfAsync(crew.Driver));
        Assert.Equal(
            "driver, audited 0",
            await Look<string>(
                "select m.role || ', audited ' || (select count(*) from team.audit_outbox a where a.target_id = m.id and a.action = 'membership changed') from team.membership m where m.team_id = @team and m.id = @id",
                ("team", crew.Bravo.Team),
                ("id", crew.DriverInBravo)
            )
        );
        Assert.Contains(
            site.Log.Lines,
            line =>
                line
                == $"Information: The role of membership {crew.Driver.Membership} of team {crew.Alpha.Team} was changed from driver to viewer, and 0 pending invitations it made were revoked."
        );
        Assert.Contains(
            site.Log.Lines,
            line =>
                line
                == $"Information: The role of membership {crew.Engineer.Membership} of team {crew.Alpha.Team} was changed from engineer to admin, no longer scoped, and 0 pending invitations it made were revoked."
        );
    }

    /// <summary>
    /// A member's pending invitations (one of each role the step could revoke) as a change of their
    /// role leaves them, with another member's, which no change of theirs touches: each as its role
    /// and whether it is still pending, and the team's audit rows of the revoked, as who revoked it
    /// and the role it records.
    /// </summary>
    private async Task<string> InvitationsAfterAsync(Crew crew, (Guid Membership, Guid User) member, string role)
    {
        var person = await PersonOfAsync(member.Membership);
        var made = new List<Guid>();
        foreach (var (by, invited) in new[] { (person, "admin"), (person, "engineer"), (person, "driver"), (person, "viewer"), (crew.Alpha.Person, "engineer") })
        {
            var id = Guid.CreateVersion7();
            await HandAsync(
                "insert into team.invitation (team_id, id, email, role, invited_by, token_hash, expires_at) values (@team, @id, @email, @role, @by, @hash, now() + interval '7 days')",
                ("team", crew.Alpha.Team),
                ("id", id),
                ("email", $"{invited}-{id}@example.com"),
                ("role", invited),
                ("by", by),
                ("hash", World.MadeUp())
            );
            made.Add(id);
        }

        await using var site = new SignInSite(cluster);
        var owners = await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.ChangeRolePath, Body(owners, member.Membership, role))).Status);

        var states = new List<string>();
        foreach (var id in made)
        {
            states.Add(
                await Look<string>(
                    """
                    select case when i.invited_by = @owner then 'another''s ' else '' end || i.role
                        || case when i.revoked_at is null then ' pending' else ' revoked' end
                        || coalesce((select ' by ' || a.actor_kind || ' ' || a.actor_id || ', ' || a.detail
                            from team.audit_outbox a where a.target_id = i.id and a.action = 'invitation revoked'), '')
                    from team.invitation i where i.id = @id
                    """,
                    ("owner", crew.Alpha.Person),
                    ("id", id)
                )
            );
        }

        return string.Join("; ", states);
    }

    /// <summary>
    /// A member whose role is lowered loses the pending invitations they made that the new role
    /// could not have made (#433, ruling 104; an engineer invites drivers and viewers, a driver and
    /// a viewer nobody), each with the team's audit row naming the owner's person, who acted, and
    /// its role; the invitations another member made stay. Made an admin, who may invite any role
    /// but the owner's, they lose none.
    /// </summary>
    [Theory]
    [InlineData("admin", "engineer", "admin engineer")]
    [InlineData("admin", "driver", "admin engineer driver viewer")]
    [InlineData("admin", "viewer", "admin engineer driver viewer")]
    [InlineData("engineer", "driver", "admin engineer driver viewer")]
    [InlineData("engineer", "viewer", "admin engineer driver viewer")]
    [InlineData("engineer", "admin", "")]
    [InlineData("driver", "admin", "")]
    public async Task AChangeOfRoleRevokesThePendingInvitationsTheNewRoleCouldNotHaveMade(string from, string to, string revoked)
    {
        var crew = await CrewAsync();
        var member = from switch
        {
            "admin" => crew.Admin,
            "engineer" => crew.Engineer,
            _ => crew.Driver,
        };

        var after = await InvitationsAfterAsync(crew, member, to);

        var by = $"by person {crew.Alpha.Person}";
        var expected = new[] { "admin", "engineer", "driver", "viewer" }
            .Select(role => revoked.Split(' ').Contains(role) ? $"{role} revoked {by}, role {role}" : $"{role} pending")
            .Append("another's engineer pending");
        Assert.Equal(string.Join("; ", expected), after);
    }

    /// <summary>
    /// An admin changes an engineer's, a driver's and a viewer's role, and may make one of them an
    /// admin (the owner's ruling of 2026-12-16), which they cannot take back after: another admin's
    /// role is the owner's alone to change (#433, ruling 91).
    /// </summary>
    [Fact]
    public async Task AnAdminChangesAnEngineersADriversAndAViewersRoleAndMayMakeOneAnAdmin()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);
        var admins = await PlantedPassAsync(crew.Admin.User, crew.Alpha.Team);

        foreach (var (member, role) in new[] { (crew.Engineer, "driver"), (crew.Viewer, "engineer"), (crew.Driver, "admin") })
        {
            Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.ChangeRolePath, Body(admins, member.Membership, role))).Status);
        }

        var admin = $"person {await PersonOfAsync(crew.Admin.Membership)}";
        Assert.Equal($"driver; audited: {admin} driver; told: in the team alpha, from engineer to driver", await StateOfAsync(crew.Engineer));
        Assert.Equal($"engineer; audited: {admin} engineer; told: in the team alpha, from viewer to engineer", await StateOfAsync(crew.Viewer));
        Assert.Equal($"admin; audited: {admin} admin; told: in the team alpha, from driver to admin", await StateOfAsync(crew.Driver));

        var back = await site.PostAsync(SignInApi.ChangeRolePath, Body(admins, crew.Driver.Membership, "driver"));
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (back.Status, back.Body));
        Assert.Equal($"admin; audited: {admin} admin; told: in the team alpha, from driver to admin", await StateOfAsync(crew.Driver));
    }

    /// <summary>
    /// Every other change is refused alike, with the one answer that says nothing of why and its
    /// reason in the log, and leaves nothing: no role changed, no audit row of a change, no event.
    /// </summary>
    [Fact]
    public async Task EveryOtherChangeIsRefusedAlikeAndLeavesNothing()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);
        var (owners, admins, engineers, drivers, viewers, supports) = (
            await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Admin.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Engineer.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Driver.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Viewer.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Support.User, crew.Alpha.Team)
        );
        var (account, expired, bravos) = (
            await PlantedPassAsync(crew.Alpha.User, null),
            await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team, "-1 second"),
            await PlantedPassAsync(crew.Bravo.User, crew.Bravo.Team)
        );
        var gone = await World.AddMemberAsync(cluster, crew.Alpha, "Gil Gone", "driver", Cancel);
        await HandAsync("delete from account.user_account where id = @user", ("user", gone.User));

        const string Changes =
            "select (select count(*) from team.audit_outbox where action = 'membership changed') || ' audited, ' || (select count(*) from account.user_security_event where kind = 'role changed') || ' told'";
        var before = await Look<string>(Changes);

        async Task<Answer> RefusedAsync(string body, string why)
        {
            var mark = site.Log.Lines.Count;
            var answer = await site.PostAsync(SignInApi.ChangeRolePath, body);
            Assert.Equal([$"Warning: A sign-in step was refused at role change: {why}."], site.Log.Since(mark));
            return answer;
        }

        static string Is(string role) => $"the account is {role} in the pass's team, who changes no role";
        const string NoMember = "no live membership of the pass's team has the id";
        const string NotGiven = "the role is not one a member is given here";
        List<Answer> refused =
        [
            await RefusedAsync(Body(owners, crew.Alpha.Membership, "admin"), "the membership is the pass's account's own"),
            await RefusedAsync(Body(owners, crew.Support.Membership, "driver"), "the membership is a support membership, whose role is not changed"),
            await RefusedAsync(Body(owners, crew.Removed.Membership, "viewer"), NoMember),
            await RefusedAsync(Body(owners, crew.Ended.Membership, "driver"), NoMember),
            await RefusedAsync(Body(owners, crew.DriverInBravo, "viewer"), NoMember),
            await RefusedAsync(Body(owners, Guid.CreateVersion7(), "viewer"), NoMember),
            await RefusedAsync(Body(owners, crew.Viewer.Membership, "viewer"), "the membership has that role already"),
            await RefusedAsync(Body(owners, crew.Driver.Membership, "owner"), NotGiven),
            await RefusedAsync(Body(owners, crew.Driver.Membership, "Admin"), NotGiven),
            await RefusedAsync(Body(owners, gone.Membership, "viewer"), "the locks found no live team pass, an account gone, or no live membership of the account"),
            await RefusedAsync(Body(admins, crew.OtherAdmin.Membership, "engineer"), "an admin's role is changed by the owner alone"),
            await RefusedAsync(Body(admins, crew.Alpha.Membership, "admin"), "the membership is the owner's, which a hand-over alone changes"),
            await RefusedAsync(Body(admins, crew.Admin.Membership, "engineer"), "the membership is the pass's account's own"),
            await RefusedAsync(Body(engineers, crew.Driver.Membership, "viewer"), Is("engineer")),
            await RefusedAsync(Body(drivers, crew.Viewer.Membership, "driver"), Is("driver")),
            await RefusedAsync(Body(viewers, crew.Driver.Membership, "viewer"), Is("viewer")),
            await RefusedAsync(Body(supports, crew.Driver.Membership, "viewer"), Is("viewer")),
            await RefusedAsync(Body(bravos, crew.Driver.Membership, "viewer"), NoMember),
            await RefusedAsync(Body(account, crew.Driver.Membership, "viewer"), "the pass is not a team's pass"),
            await RefusedAsync(Body(expired, crew.Driver.Membership, "viewer"), "the locks found no live team pass, an account gone, or no live membership of the account"),
            await RefusedAsync(Body("abc", crew.Driver.Membership, "viewer"), "the pass is not 32 bytes in base64url"),
            await RefusedAsync($$"""{"pass":"{{owners}}","membership":"{{crew.Driver.Membership}}"}""", "the body is not the route's JSON"),
            await RefusedAsync($$"""{"pass":"{{owners}}","membership":"driver","role":"viewer"}""", "the body is not the route's JSON"),
        ];

        Assert.All(refused, answer => Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody, true), (answer.Status, answer.Body, answer.NoStore)));
        Assert.Equal(before, await Look<string>(Changes));
        Assert.Equal(
            ["owner", "admin", "admin", "engineer", "driver", "viewer", "viewer", "driver", "viewer", "driver"],
            await Look<string[]>(
                "select array_agg(role order by created_at, id) from team.membership where team_id = @team",
                ("team", crew.Alpha.Team)
            )
        );
    }

    /// <summary>
    /// The statement holds every rule of the step itself, sent with an actor named and nothing read
    /// first: the owner's membership, a support membership, an admin's by an admin, a membership of
    /// another account or another team, the role it has, and the owner's role or one that is no
    /// role are each no row, and never an error; each change the rules let is one, in either team.
    /// </summary>
    [Fact]
    public async Task TheStatementHoldsEveryRuleOfTheStepItself()
    {
        var crew = await CrewAsync();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var adminPerson = await PersonOfAsync(crew.Admin.Membership);

        async Task<int> SentAsync(Guid team, (Guid Membership, Guid User) member, string role, string actorRole) =>
            await database.InTransactionAsync(
                SignInDatabase.Role,
                async transaction =>
                {
                    await transaction.ActAsAsync(Actor.Person(adminPerson));
                    var rows = await transaction.RunAsync(SignInSql.ChangeRole, new RoleChange(team, member.Membership, member.User, role, actorRole));
                    transaction.Abandon();
                    return rows;
                },
                Cancel
            );

        var alpha = crew.Alpha.Team;
        int[] rows =
            [
                await SentAsync(alpha, (crew.Alpha.Membership, crew.Alpha.User), "admin", "owner"),
                await SentAsync(alpha, crew.Support, "driver", "owner"),
                await SentAsync(alpha, crew.Ended, "driver", "owner"),
                await SentAsync(alpha, crew.OtherAdmin, "engineer", "admin"),
                await SentAsync(alpha, crew.Driver, "viewer", "engineer"),
                await SentAsync(alpha, (crew.Driver.Membership, crew.Viewer.User), "viewer", "owner"),
                await SentAsync(crew.Bravo.Team, crew.Driver, "viewer", "owner"),
                await SentAsync(alpha, crew.Viewer, "viewer", "owner"),
                await SentAsync(alpha, crew.Driver, "owner", "owner"),
                await SentAsync(alpha, crew.Driver, "coach", "owner"),
                await SentAsync(alpha, crew.OtherAdmin, "engineer", "owner"),
                await SentAsync(alpha, crew.Driver, "admin", "admin"),
                await SentAsync(crew.Bravo.Team, (crew.DriverInBravo, crew.Driver.User), "viewer", "admin"),
            ];
        Assert.Equal([0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1], rows);
        Assert.Equal("driver; audited: none; told: none", await StateOfAsync(crew.Driver));
    }

    /// <summary>
    /// The whole path after a change: a request of the member's, entered by the guard before the
    /// change and still open, goes on as the role it entered with, and the change does not wait for
    /// it; the member's next request, with the same sign-in, reads the new role through the web
    /// server; and the member's team pass, made before, opens the members page as the new role.
    /// Nothing of theirs is ended: no sign-in, no pass.
    /// </summary>
    [Fact]
    public async Task TheMembersNextRequestReadsTheNewRoleAndNothingOfTheirsIsEnded()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);
        await using var web = new WebSite(cluster, PlantedSignIn.Down());
        var token = RandomNumberGenerator.GetBytes(32);
        var session = new WebSession(Base64Url.EncodeToString(token), Session.MarkOf(token));
        await World.AsSignInAsync(
            cluster,
            async connection =>
            {
                var id = Guid.CreateVersion7();
                await connection.RunAsync(
                    "insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at) values (@id, @user, @team, 'browser', @hash, now() + interval '90 days')",
                    Cancel,
                    ("id", id),
                    ("user", crew.Engineer.User),
                    ("team", crew.Alpha.Team),
                    ("hash", session.Hash)
                );
                await connection.RunAsync("insert into account.sign_in_use (sign_in_id, last_seen_at) values (@id, now())", Cancel, ("id", id));
            },
            Cancel
        );
        var engineers = await PlantedPassAsync(crew.Engineer.User, crew.Alpha.Team);
        Assert.Equal("engineer", (await web.ReadAsync(session)).Json.GetProperty("role").GetString());
        Assert.Equal("engineer", (await site.PostAsync(SignInApi.ReadMembersPath, new JsonObject { ["pass"] = engineers }.ToJsonString())).Json.GetProperty("role").GetString());

        var letGo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = cluster.Service(TestCluster.Logins.Server);
        var inFlight = new TeamDatabase(server).InRequestAsync(
            session.Hash,
            async request =>
            {
                entered.SetResult();
                await letGo.Task;
                return request.Role;
            },
            Cancel
        );
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancel);

        var changed = await site
            .PostAsync(SignInApi.ChangeRolePath, Body(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team), crew.Engineer.Membership, "admin"))
            .WaitAsync(TimeSpan.FromSeconds(30), Cancel);
        Assert.Equal(HttpStatusCode.OK, changed.Status);
        letGo.SetResult();
        Assert.Equal("engineer", Assert.IsType<Entry<string>.Admitted>(await inFlight).Answer);

        Assert.Equal("admin", (await web.ReadAsync(session)).Json.GetProperty("role").GetString());
        var read = await site.PostAsync(SignInApi.ReadMembersPath, new JsonObject { ["pass"] = engineers }.ToJsonString());
        Assert.Equal(("admin", 7), (read.Json.GetProperty("role").GetString(), read.Json.GetProperty("members").GetArrayLength()));
        Assert.Equal(
            "1 live sign-in, 1 live passes",
            await Look<string>(
                """
                select (select count(*) from account.sign_in where user_id = @user and revoked_at is null) || ' live sign-in, '
                    || (select count(*) from account.page_pass where user_id = @user and expires_at > now()) || ' live passes'
                """,
                ("user", crew.Engineer.User)
            )
        );
    }
}
