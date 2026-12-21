using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

// The team handed over on the members page (#434 B4; #433, rulings 92, 94 and 104; slice 6), through the sign-in
// service's route: the owner alone hands it, in one step, to a live member who is no support membership and is 18
// by the account's stored birth date, with a team's pass the passkey made within two minutes; what it leaves (one
// owner, the former owner an admin, the new owner unscoped and with no guardian's consent, the trigger's two audit
// rows naming the owner's person, an event on each account, and the former owner's invitations kept); the answer
// for a member who cannot own a team yet, which says nothing of why; the one refusal for all else; and the
// statements' own rules.
[Collection(DatabaseCollection.Name)]
public sealed class HandOverTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Done = """{"handedOver":true,"cannotOwnYet":false}""";

    private const string CannotOwnYet = """{"handedOver":false,"cannotOwnYet":true}""";

    private static string Body(string pass, Guid membership) =>
        new JsonObject { ["pass"] = pass, ["membership"] = membership.ToString("D") }.ToJsonString();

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

    private Task BornAsync(Guid user, (int Years, int Days)? before) =>
        HandAsync(
            "update account.user_account set birth_date = @born where id = @user",
            ("user", user),
            ("born", before is var (years, days) ? Today.AddYears(-years).AddDays(-days) : (object)DBNull.Value)
        );

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static readonly (int, int) Adult = (30, 0);

    private Task<Guid> PersonOfAsync(Guid membership) =>
        Look<Guid>("select person_id from team.membership where id = @membership", ("membership", membership));

    private Task<string> StateOfAsync((Guid Membership, Guid User) member) =>
        Look<string>(
            """
            select m.role || case when m.scoped then ' scoped' else '' end || case when m.guardian_consent_at is not null then ' consented' else '' end
                || '; audited: ' || coalesce((
                    select string_agg(a.actor_kind || ' ' || coalesce(a.actor_id::text, '-') || ' ' || substring(a.detail from 'role ([a-z]+)'), ', ' order by a.at)
                    from team.audit_outbox a
                    where a.target_id = m.id and a.action = 'membership changed' and a.actor_kind <> ('database role ' || current_user)), 'none')
                || '; told: ' || coalesce((
                    select string_agg(e.detail, ', ' order by e.at)
                    from account.user_security_event e where e.user_id = m.user_id and e.kind = 'team handed over'), 'none')
            from team.membership m where m.id = @id
            """,
            ("id", member.Membership)
        );

    private Task<string[]> RolesOfAsync(Guid team) =>
        Look<string[]>("select array_agg(role order by created_at, id) from team.membership where team_id = @team", ("team", team));

    private sealed record Crew(
        TeamOf Alpha,
        TeamOf Bravo,
        (Guid Membership, Guid User) Admin,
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
        foreach (var user in new[] { alpha.User, admin.User, engineer.User, driver.User, viewer.User, support.User, removed.User, ended.User })
        {
            await BornAsync(user, Adult);
        }

        return new Crew(alpha, bravo, admin, engineer, driver, viewer, support, removed, ended, driverInBravo);
    }

    [Fact]
    public async Task TheOwnerHandsTheTeamOverAndIsAnAdminAtOnce()
    {
        var crew = await CrewAsync();
        await HandAsync(
            "update team.membership set scoped = true, guardian_consent_at = now(), guardian_consent_by = @owner where id = @id",
            ("owner", crew.Alpha.Person),
            ("id", crew.Driver.Membership)
        );
        var invitations = new List<Guid>();
        foreach (var role in SignInDatabase.RolesToGive)
        {
            var id = Guid.CreateVersion7();
            await HandAsync(
                "insert into team.invitation (team_id, id, email, role, invited_by, token_hash, expires_at) values (@team, @id, @email, @role, @by, @hash, now() + interval '7 days')",
                ("team", crew.Alpha.Team),
                ("id", id),
                ("email", $"{role}-{id}@example.com"),
                ("role", role),
                ("by", crew.Alpha.Person),
                ("hash", World.MadeUp())
            );
            invitations.Add(id);
        }

        await using var site = new SignInSite(cluster);
        var answer = await site.PostAsync(SignInApi.HandOverPath, Body(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team), crew.Driver.Membership));
        Assert.Equal((HttpStatusCode.OK, Done, true), (answer.Status, answer.Body, answer.NoStore));

        var owner = $"person {crew.Alpha.Person}";
        Assert.Equal($"owner; audited: {owner} owner; told: the team alpha, from driver to owner", await StateOfAsync(crew.Driver));
        Assert.Equal($"admin; audited: {owner} admin; told: the team alpha, from owner to admin", await StateOfAsync((crew.Alpha.Membership, crew.Alpha.User)));
        Assert.Equal(["admin", "admin", "engineer", "owner", "viewer", "viewer", "driver", "viewer"], await RolesOfAsync(crew.Alpha.Team));
        Assert.Equal(["owner", "driver"], await RolesOfAsync(crew.Bravo.Team));
        Assert.Equal(
            4L,
            await Look<long>("select count(*) from team.invitation where id = any(@ids) and revoked_at is null", ("ids", invitations.ToArray()))
        );
        Assert.Contains(
            site.Log.Lines,
            line =>
                line
                == $"Information: Team {crew.Alpha.Team} was handed over from membership {crew.Alpha.Membership} to membership {crew.Driver.Membership}, which was driver and scoped; 0 pending invitations of the former owner's were revoked."
        );
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("engineer")]
    [InlineData("driver")]
    [InlineData("viewer")]
    public async Task AMemberOfEachRoleMayBeHandedTheTeam(string role)
    {
        var crew = await CrewAsync();
        var member = role switch
        {
            "admin" => crew.Admin,
            "engineer" => crew.Engineer,
            "driver" => crew.Driver,
            _ => crew.Viewer,
        };
        await using var site = new SignInSite(cluster);
        var answer = await site.PostAsync(SignInApi.HandOverPath, Body(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team), member.Membership));
        Assert.Equal((HttpStatusCode.OK, Done), (answer.Status, answer.Body));
        Assert.StartsWith($"owner; audited: person {crew.Alpha.Person} owner; told: the team alpha, from {role} to owner", await StateOfAsync(member));
    }

    [Fact]
    public async Task TheFormerOwnerActsAsAnAdminAndOnlyTheNewOwnerCanGiveItBack()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);
        var (first, second) = (await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team), await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team));
        Assert.Equal(Done, (await site.PostAsync(SignInApi.HandOverPath, Body(first, crew.Admin.Membership))).Body);

        var mark = site.Log.Lines.Count;
        var again = await site.PostAsync(SignInApi.HandOverPath, Body(second, crew.Engineer.Membership));
        var fresh = await site.PostAsync(SignInApi.HandOverPath, Body(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team), crew.Admin.Membership));
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (again.Status, again.Body));
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (fresh.Status, fresh.Body));
        Assert.Equal(
            [
                "Warning: A sign-in step was refused at hand-over: the account is admin in the pass's team, and the owner alone hands the team over.",
                "Warning: A sign-in step was refused at hand-over: the account is admin in the pass's team, and the owner alone hands the team over.",
            ],
            site.Log.Since(mark)
        );

        var back = await site.PostAsync(SignInApi.HandOverPath, Body(await PlantedPassAsync(crew.Admin.User, crew.Alpha.Team), crew.Alpha.Membership));
        Assert.Equal(Done, back.Body);
        Assert.Equal(["owner", "admin", "engineer", "driver", "viewer", "viewer", "driver", "viewer"], await RolesOfAsync(crew.Alpha.Team));
        Assert.Equal(
            "owner; audited: person " + crew.Alpha.Person + " admin, person " + await PersonOfAsync(crew.Admin.Membership) + " owner; told: the team alpha, from owner to admin, the team alpha, from admin to owner",
            await StateOfAsync((crew.Alpha.Membership, crew.Alpha.User))
        );
    }

    [Fact]
    public async Task AMemberWhoIsNot18ByTheStoredBirthDateCannotOwnTheTeamYet()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);
        const string Changes =
            "select (select count(*) from team.audit_outbox where action = 'membership changed') || ' audited, ' || (select count(*) from account.user_security_event where kind = 'team handed over') || ' told'";
        var before = await Look<string>(Changes);

        var told = new List<string>();
        foreach (var born in new (int, int)?[] { null, (18, -1) })
        {
            await BornAsync(crew.Driver.User, born);
            var mark = site.Log.Lines.Count;
            var pass = await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team);
            var answer = await site.PostAsync(SignInApi.HandOverPath, Body(pass, crew.Driver.Membership));
            Assert.Equal((HttpStatusCode.OK, CannotOwnYet, true), (answer.Status, answer.Body, answer.NoStore));
            Assert.Equal(
                [$"Information: Team {crew.Alpha.Team} was not handed over to membership {crew.Driver.Membership}: the member may not own a team."],
                site.Log.Since(mark)
            );
            var read = await site.PostAsync(SignInApi.ReadMembersPath, new JsonObject { ["pass"] = pass }.ToJsonString());
            told.Add($"{(int)answer.Status} {answer.NoStore} {answer.Body} | {string.Join(" / ", site.Log.Since(mark).Take(1))} | {read.Body}");
        }

        Assert.Equal(told[0], told[1]);

        Assert.Equal(before, await Look<string>(Changes));
        Assert.Equal(["owner", "admin", "engineer", "driver", "viewer", "viewer", "driver", "viewer"], await RolesOfAsync(crew.Alpha.Team));

        await BornAsync(crew.Driver.User, (18, 0));
        var made = await site.PostAsync(SignInApi.HandOverPath, Body(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team), crew.Driver.Membership));
        Assert.Equal(Done, made.Body);
    }

    [Fact]
    public async Task AHandOverTakesAPassThePasskeyMadeWithinTwoMinutes()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);
        var mark = site.Log.Lines.Count;
        var stale = await site.PostAsync(SignInApi.HandOverPath, Body(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team, "1 minute"), crew.Driver.Membership));
        var edge = await site.PostAsync(SignInApi.HandOverPath, Body(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team, "3 minutes"), crew.Driver.Membership));
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (stale.Status, stale.Body));
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (edge.Status, edge.Body));
        Assert.Equal(
            [
                "Warning: A sign-in step was refused at hand-over: the pass was not made by its passkey within the last two minutes: a hand-over takes the passkey again.",
                "Warning: A sign-in step was refused at hand-over: the pass was not made by its passkey within the last two minutes: a hand-over takes the passkey again.",
            ],
            site.Log.Since(mark)
        );

        var made = await site.PostAsync(SignInApi.HandOverPath, Body(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team, "3 minutes 30 seconds"), crew.Driver.Membership));
        Assert.Equal(Done, made.Body);
    }

    [Fact]
    public async Task ATeamsPassPickedNowFromAnOldAccountPassIsNotFresh()
    {
        var crew = await CrewAsync();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);

        async Task<SignInStep<HandOver>> HandOverPickedAsync(TimeSpan left)
        {
            var accountPass = await World.AccountPassAsync(cluster, crew.Alpha.User, crew.Alpha.Credential, Cancel, left);
            var teamPass = World.MadeUp();
            Assert.IsType<SignInStep<PassOfTeam>.Done>(await signIn.PickTeamAsync(accountPass, crew.Alpha.Team, teamPass, Cancel));
            return await signIn.HandOverAsync(teamPass, crew.Driver.Membership, Today, Cancel);
        }

        Assert.Equal(
            "the pass was not made by its passkey within the last two minutes: a hand-over takes the passkey again",
            Assert.IsType<SignInStep<HandOver>.Refused>(await HandOverPickedAsync(TimeSpan.FromMinutes(2.9))).Why
        );
        Assert.IsType<SignInStep<HandOver>.Done>(await HandOverPickedAsync(TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public async Task EveryOtherHandOverIsRefusedAlikeAndLeavesNothing()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);
        var (owners, admins, drivers, supports) = (
            await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Admin.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Driver.User, crew.Alpha.Team),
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
            "select (select count(*) from team.audit_outbox where action = 'membership changed') || ' audited, ' || (select count(*) from account.user_security_event where kind = 'team handed over') || ' told'";
        var before = await Look<string>(Changes);

        async Task<Answer> RefusedAsync(string body, string why)
        {
            var mark = site.Log.Lines.Count;
            var answer = await site.PostAsync(SignInApi.HandOverPath, body);
            Assert.Equal([$"Warning: A sign-in step was refused at hand-over: {why}."], site.Log.Since(mark));
            return answer;
        }

        static string Is(string role) => $"the account is {role} in the pass's team, and the owner alone hands the team over";
        const string NoMember = "no live membership of the pass's team has the id";
        const string Locks = "the locks found no live team pass, an account gone, or no live membership of the account";
        List<Answer> refused =
        [
            await RefusedAsync(Body(owners, crew.Alpha.Membership), "the membership is the pass's account's own"),
            await RefusedAsync(Body(owners, crew.Support.Membership), "the membership is a support membership, which is never the owner's"),
            await RefusedAsync(Body(owners, crew.Removed.Membership), NoMember),
            await RefusedAsync(Body(owners, crew.Ended.Membership), NoMember),
            await RefusedAsync(Body(owners, crew.DriverInBravo), NoMember),
            await RefusedAsync(Body(owners, Guid.CreateVersion7()), NoMember),
            await RefusedAsync(Body(owners, gone.Membership), Locks),
            await RefusedAsync(Body(admins, crew.Driver.Membership), Is("admin")),
            await RefusedAsync(Body(admins, crew.Alpha.Membership), Is("admin")),
            await RefusedAsync(Body(drivers, crew.Viewer.Membership), Is("driver")),
            await RefusedAsync(Body(supports, crew.Driver.Membership), Is("viewer")),
            await RefusedAsync(Body(bravos, crew.Driver.Membership), NoMember),
            await RefusedAsync(Body(account, crew.Driver.Membership), "the pass is not a team's pass"),
            await RefusedAsync(Body(expired, crew.Driver.Membership), Locks),
            await RefusedAsync(Body("abc", crew.Driver.Membership), "the pass is not 32 bytes in base64url"),
            await RefusedAsync($$"""{"pass":"{{owners}}"}""", "the body is not the route's JSON"),
            await RefusedAsync($$"""{"pass":"{{owners}}","membership":"{{crew.Driver.Membership}}","role":"owner"}""", "the body is not the route's JSON"),
        ];

        Assert.All(refused, answer => Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody, true), (answer.Status, answer.Body, answer.NoStore)));
        Assert.Equal(before, await Look<string>(Changes));
        Assert.Equal(["owner", "admin", "engineer", "driver", "viewer", "viewer", "driver", "viewer", "driver"], await RolesOfAsync(crew.Alpha.Team));
    }

    [Fact]
    public async Task TheStatementsHoldEveryRuleOfTheStepThemselves()
    {
        var crew = await CrewAsync();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var alpha = crew.Alpha.Team;
        var owner = new OwnerChange(alpha, crew.Alpha.Membership, crew.Alpha.User);
        await BornAsync(crew.Bravo.User, Adult);

        async Task<int> DemotedAsync(OwnerChange change) =>
            await database.InTransactionAsync(
                SignInDatabase.Role,
                async transaction =>
                {
                    await transaction.ActAsAsync(Actor.Person(crew.Alpha.Person));
                    var rows = await transaction.RunAsync(SignInSql.DemoteOwner, change);
                    transaction.Abandon();
                    return rows;
                },
                Cancel
            );

        async Task<int> PromotedAsync(OwnerChange change) =>
            await database.InTransactionAsync(
                SignInDatabase.Role,
                async transaction =>
                {
                    await transaction.ActAsAsync(Actor.Person(crew.Alpha.Person));
                    Assert.Equal(1, await transaction.RunAsync(SignInSql.DemoteOwner, owner));
                    var rows = await transaction.RunAsync(SignInSql.PromoteToOwner, new HeirOfAge(change.Team, change.Id, change.User, Ages.BornBy(Today, Ages.Owner)));
                    transaction.Abandon();
                    return rows;
                },
                Cancel
            );

        OwnerChange Of((Guid Membership, Guid User) member, Guid? team = null) => new(team ?? alpha, member.Membership, member.User);

        int[] demoted =
        [
            await DemotedAsync(Of(crew.Admin)),
            await DemotedAsync(new OwnerChange(alpha, crew.Alpha.Membership, crew.Admin.User)),
            await DemotedAsync(new OwnerChange(crew.Bravo.Team, crew.Alpha.Membership, crew.Alpha.User)),
            await DemotedAsync(owner),
        ];
        Assert.Equal([0, 0, 0, 1], demoted);

        int[] promoted =
        [
            await PromotedAsync(Of(crew.Support)),
            await PromotedAsync(Of(crew.Ended)),
            await PromotedAsync(Of(crew.Removed)),
            await PromotedAsync(new OwnerChange(alpha, crew.Driver.Membership, crew.Viewer.User)),
            await PromotedAsync(Of(crew.Driver, crew.Bravo.Team)),
            await PromotedAsync(new OwnerChange(crew.Bravo.Team, crew.Bravo.Membership, crew.Bravo.User)),
        ];
        await BornAsync(crew.Viewer.User, null);
        await BornAsync(crew.Engineer.User, (18, -1));
        await BornAsync(crew.Admin.User, (18, 0));
        int[] aged = [await PromotedAsync(Of(crew.Viewer)), await PromotedAsync(Of(crew.Engineer)), await PromotedAsync(Of(crew.Admin))];

        Assert.Equal([0, 0, 0, 0, 0, 0], promoted);
        Assert.Equal([0, 0, 1], aged);
        Assert.Equal(["owner", "admin", "engineer", "driver", "viewer", "viewer", "driver", "viewer"], await RolesOfAsync(alpha));
    }
}
