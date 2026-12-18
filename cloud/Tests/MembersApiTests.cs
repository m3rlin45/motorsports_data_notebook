using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// The members page's read through the sign-in service's route (#434 B4, B9; slice 6): what an
/// owner and an admin are shown, what an engineer is shown (#433, ruling 93), and what is refused,
/// alike and with the one answer that says nothing of why. The passes are planted in the
/// database, but on the one way from a key touch to the page.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class MembersApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string PassBody(string pass) => new JsonObject { ["pass"] = pass }.ToJsonString();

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

    /// <summary>A person of the team, with no membership.</summary>
    private async Task<Guid> PersonAsync(Guid team, string name)
    {
        var person = Guid.CreateVersion7();
        await HandAsync("insert into team.person (team_id, id, name) values (@team, @person, @name)", ("team", team), ("person", person), ("name", name));
        return person;
    }

    /// <summary>An invitation planted in the team, pending unless told otherwise, made a second after the one before it.</summary>
    private async Task<string> InvitationAsync(Guid team, string role, Guid? person, Guid? by, string state = "pending", bool scoped = false, bool consent = false)
    {
        var address = $"invited-{Guid.NewGuid():N}@example.com";
        await HandAsync(
            $"""
            insert into team.invitation (team_id, email, role, person_id, invited_by, scoped, guardian_consent_at, token_hash, created_at, expires_at, accepted_at, revoked_at)
            values (
                @team, {(state == "accepted" ? "null" : "@email")}, @role, @person, @by, @scoped, case when @consent then now() end, @hash,
                clock_timestamp(),
                now() + {(state == "expired" ? "interval '-1 minute'" : "interval '7 days'")},
                {(state == "accepted" ? "now()" : "null")},
                {(state == "revoked" ? "now()" : "null")}
            )
            """,
            ("team", team),
            ("email", address),
            ("role", role),
            ("person", person is { } named ? named : (object)DBNull.Value),
            ("by", by is { } inviter ? inviter : (object)DBNull.Value),
            ("scoped", scoped),
            ("consent", consent),
            ("hash", World.MadeUp())
        );
        return address;
    }

    /// <summary>
    /// A team with one member of every role but a support one, a support membership, a member whose
    /// person is removed and one whose membership ended; invitations pending, revoked, expired and
    /// accepted; and a second team, of which the driver is a member too.
    /// </summary>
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
        string ByTheAdmin,
        string ByTheEngineer,
        string ByNobody,
        string[] NotPending,
        string Bravos,
        DateTime DriverLastSeen,
        DateTime DriverRecovered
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

        // The driver: in both teams, signed in to alpha and later to bravo; recovered twice; with a
        // birth date, a country and a guardian's consent, none of which the page shows.
        await World.JoinAsync(cluster, bravo.Team, driver.User, "Dan Driver", "driver", Cancel);
        await World.SignInAsync(cluster, alpha.Team, driver.User, Cancel);
        await World.SignInAsync(cluster, bravo.Team, driver.User, Cancel);
        await HandAsync(
            "update account.sign_in_use set last_seen_at = now() + interval '1 day' where sign_in_id in (select id from account.sign_in where team_id = @team and user_id = @user)",
            ("team", bravo.Team),
            ("user", driver.User)
        );
        var driverLastSeen = await Look<DateTime>(
            "select u.last_seen_at from account.sign_in s join account.sign_in_use u on u.sign_in_id = s.id where s.team_id = @team and s.user_id = @user",
            ("team", alpha.Team),
            ("user", driver.User)
        );
        var driverRecovered = new DateTime(2026, 12, 2, 3, 4, 5, DateTimeKind.Utc);
        await HandAsync(
            """
            insert into account.user_security_event (user_id, kind, at, detail) values
                (@user, 'recovered', @recovered - interval '1 day', 'by email'),
                (@user, 'recovered', @recovered, 'by email'),
                (@user, 'passkey used', @recovered + interval '1 day', null)
            """,
            ("user", driver.User),
            ("recovered", driverRecovered)
        );
        await HandAsync("update account.user_account set birth_date = date '2001-02-03', country = 'JP' where id = @user", ("user", driver.User));
        await HandAsync(
            "update team.membership set guardian_consent_at = timestamptz '2026-11-30 01:02:03+00', guardian_consent_by = @by where id = @id",
            ("id", driver.Membership),
            ("by", alpha.Person)
        );

        var adminPerson = await PersonOfAsync(admin.Membership);
        var engineerPerson = await PersonOfAsync(engineer.Membership);
        var byTheAdmin = await InvitationAsync(alpha.Team, "driver", await PersonAsync(alpha.Team, "Pat Pending"), adminPerson, scoped: true, consent: true);
        var byTheEngineer = await InvitationAsync(alpha.Team, "viewer", null, engineerPerson);
        var byNobody = await InvitationAsync(alpha.Team, "engineer", null, Guid.CreateVersion7());
        string[] notPending =
        [
            await InvitationAsync(alpha.Team, "driver", null, engineerPerson, "revoked"),
            await InvitationAsync(alpha.Team, "driver", null, engineerPerson, "expired"),
        ];
        await InvitationAsync(alpha.Team, "driver", null, engineerPerson, "accepted");
        var bravos = await InvitationAsync(bravo.Team, "viewer", null, bravo.Person);

        // A person of each team with no membership and no invitation: who may be invited again.
        await PersonAsync(alpha.Team, "Fay Former");
        await PersonAsync(bravo.Team, "Bo Bravo");
        return new Crew(
            alpha,
            bravo,
            admin,
            engineer,
            driver,
            viewer,
            support,
            removed,
            ended,
            byTheAdmin,
            byTheEngineer,
            byNobody,
            notPending,
            bravos,
            driverLastSeen,
            driverRecovered
        );
    }

    private static DateTimeOffset? At(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetDateTimeOffset();

    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetString();

    /// <summary>
    /// The owner is shown every live member, oldest first: the name, the role, whether scoped, the
    /// account's address, a support membership's reason and end, the last activity in this team
    /// (the driver's in alpha, not the later one in bravo) and the last recovery; nobody whose
    /// person is removed or whose membership ended; one whose account is gone, with no address. And
    /// every pending invitation, oldest first, with its two marks, its person and who invited,
    /// where there is one; none revoked, expired or accepted, and none of the other team's. And the
    /// people who may be invited again: none removed, none with a membership, ended or not, none
    /// invited, none of the other team's. Nothing of a birth date or a country, nor of a member's
    /// guardian's consent (of an invitation, the mark alone, never when or by whom). An admin is
    /// shown the same.
    /// </summary>
    [Fact]
    public async Task TheOwnerAndAnAdminAreShownEveryLiveMemberAndEveryPendingInvitation()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);
        // A membership names its account by a bare id: one whose account is gone is still listed.
        await HandAsync("delete from account.user_account where id = @user", ("user", crew.Viewer.User));

        var read = await site.PostAsync(SignInApi.ReadMembersPath, PassBody(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team)));

        Assert.Equal((HttpStatusCode.OK, true, "application/json"), (read.Status, read.NoStore, read.MediaType));
        var page = read.Json;
        Assert.Equal(["role", "members", "invitations", "people", "supportPeople"], page.EnumerateObject().Select(member => member.Name));
        Assert.Equal("owner", page.GetProperty("role").GetString());
        var members = page.GetProperty("members").EnumerateArray().ToList();
        Assert.All(
            members,
            member =>
                Assert.Equal(
                    ["membership", "name", "role", "scoped", "address", "supportReason", "endsAt", "lastActive", "lastRecovered", "byOperator", "supportName"],
                    member.EnumerateObject().Select(each => each.Name)
                )
        );
        Assert.Equal(
            [
                (crew.Alpha.Membership, "Owner of alpha", "owner", World.OwnerAddress("alpha"), (string?)null),
                (crew.Admin.Membership, "Ada Admin", "admin", $"member@{crew.Admin.User:N}.example", null),
                (crew.Engineer.Membership, "Eve Engineer", "engineer", $"member@{crew.Engineer.User:N}.example", null),
                (crew.Driver.Membership, "Dan Driver", "driver", $"member@{crew.Driver.User:N}.example", null),
                (crew.Viewer.Membership, "Val Viewer", "viewer", null, null),
                (crew.Support.Membership, "Sam Support", "viewer", $"member@{crew.Support.User:N}.example", "Looking into a report from the team"),
            ],
            members.Select(member =>
                (
                    member.GetProperty("membership").GetGuid(),
                    member.GetProperty("name").GetString(),
                    member.GetProperty("role").GetString(),
                    Text(member.GetProperty("address")),
                    Text(member.GetProperty("supportReason"))
                )
            )
        );
        Assert.All(members, member => Assert.False(member.GetProperty("scoped").GetBoolean()));
        Assert.Equal(
            [false, false, false, false, false, true],
            members.Select(member => At(member.GetProperty("endsAt")) is not null)
        );
        // The owner signed in to the web app as the team was made; the driver, to alpha and later
        // to bravo, is shown alpha's.
        Assert.Equal(
            [true, false, false, true, false, false],
            members.Select(member => At(member.GetProperty("lastActive")) is not null)
        );
        Assert.Equal(new DateTimeOffset(crew.DriverLastSeen), At(members[3].GetProperty("lastActive")));
        Assert.Equal(TimeSpan.Zero, At(members[3].GetProperty("lastActive"))!.Value.Offset);
        Assert.Equal(
            [null, null, null, new DateTimeOffset(crew.DriverRecovered), null, null],
            members.Select(member => At(member.GetProperty("lastRecovered")))
        );

        var invitations = page.GetProperty("invitations").EnumerateArray().ToList();
        Assert.All(
            invitations,
            invitation =>
                Assert.Equal(
                    ["invitation", "address", "role", "scoped", "guardianConsent", "person", "invitedBy", "expiresAt", "mayRevoke"],
                    invitation.EnumerateObject().Select(each => each.Name)
                )
        );
        Assert.Equal(
            [
                (crew.ByTheAdmin, "driver", true, true, "Pat Pending", "Ada Admin"),
                (crew.ByTheEngineer, "viewer", false, false, (string?)null, (string?)"Eve Engineer"),
                (crew.ByNobody, "engineer", false, false, null, null),
            ],
            invitations.Select(invitation =>
                (
                    invitation.GetProperty("address").GetString(),
                    invitation.GetProperty("role").GetString(),
                    invitation.GetProperty("scoped").GetBoolean(),
                    invitation.GetProperty("guardianConsent").GetBoolean(),
                    Text(invitation.GetProperty("person")),
                    Text(invitation.GetProperty("invitedBy"))
                )
            )
        );
        Assert.All(invitations, invitation => Assert.True(At(invitation.GetProperty("expiresAt")) > DateTimeOffset.UtcNow.AddDays(6)));

        var people = page.GetProperty("people").EnumerateArray().ToList();
        Assert.All(people, person => Assert.Equal(["person", "name"], person.EnumerateObject().Select(each => each.Name)));
        Assert.Equal(["Fay Former"], people.Select(person => person.GetProperty("name").GetString()));

        foreach (var hidden in crew.NotPending.Append(crew.Bravos).Concat(["Bo Bravo", "Rob Removed", "Ed Ended", "2001-02-03", "\"JP\"", "2026-11-30", "birth", "country", "consentAt", "consentBy"]))
        {
            Assert.DoesNotContain(hidden, read.Body, StringComparison.OrdinalIgnoreCase);
        }

        var byTheAdmin = await site.PostAsync(SignInApi.ReadMembersPath, PassBody(await PlantedPassAsync(crew.Admin.User, crew.Alpha.Team)));
        Assert.Equal(HttpStatusCode.OK, byTheAdmin.Status);
        Assert.Equal("admin", byTheAdmin.Json.GetProperty("role").GetString());
        Assert.Equal(page.GetProperty("members").GetRawText(), byTheAdmin.Json.GetProperty("members").GetRawText());
        Assert.Equal(page.GetProperty("invitations").GetRawText(), byTheAdmin.Json.GetProperty("invitations").GetRawText());
        Assert.Equal(page.GetProperty("people").GetRawText(), byTheAdmin.Json.GetProperty("people").GetRawText());
    }

    /// <summary>
    /// An engineer is shown the pending invitations they made and nothing else (#433, ruling 93),
    /// with whether they are scoped (so that the page can say why their every invitation is): the
    /// answer has no members at all, and none of another's invitations or addresses.
    /// </summary>
    [Fact]
    public async Task AnEngineerIsShownTheInvitationsTheyMadeAndNothingElse()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);

        var read = await site.PostAsync(SignInApi.ReadMembersPath, PassBody(await PlantedPassAsync(crew.Engineer.User, crew.Alpha.Team)));

        Assert.Equal((HttpStatusCode.OK, true), (read.Status, read.NoStore));
        Assert.Equal(["role", "scoped", "invitations"], read.Json.EnumerateObject().Select(member => member.Name));
        Assert.Equal(("engineer", false), (read.Json.GetProperty("role").GetString(), read.Json.GetProperty("scoped").GetBoolean()));
        var only = Assert.Single(read.Json.GetProperty("invitations").EnumerateArray());
        Assert.Equal(
            (crew.ByTheEngineer, "viewer", (string?)null, "Eve Engineer"),
            (only.GetProperty("address").GetString(), only.GetProperty("role").GetString(), Text(only.GetProperty("person")), only.GetProperty("invitedBy").GetString())
        );
        foreach (var hidden in crew.NotPending.Concat([crew.ByTheAdmin, crew.ByNobody, crew.Bravos, World.OwnerAddress("alpha"), "member@", "Ada Admin", "Dan Driver", "Fay Former"]))
        {
            Assert.DoesNotContain(hidden, read.Body, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// What is refused, alike and with the one answer that says nothing of why, its reason in the
    /// log: a driver, a viewer, a support membership; an account's pass, an expired pass, a pass
    /// that is no token or names nothing; a pass of a team where the account is a driver, though it
    /// owns another; a member whose person was removed, one whose membership ended and one whose
    /// membership was deleted, after the pass was given; a team no longer active; a body that is not the route's.
    /// </summary>
    [Fact]
    public async Task EveryoneElseIsRefusedAlike()
    {
        var crew = await CrewAsync();
        await using var site = new SignInSite(cluster);
        await World.JoinAsync(cluster, crew.Bravo.Team, crew.Alpha.User, "Owner of alpha", "driver", Cancel);
        var (driver, viewer, support) = (
            await PlantedPassAsync(crew.Driver.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Viewer.User, crew.Alpha.Team),
            await PlantedPassAsync(crew.Support.User, crew.Alpha.Team)
        );
        var (account, expired, bravos) = (
            await PlantedPassAsync(crew.Alpha.User, null),
            await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team, "-1 second"),
            await PlantedPassAsync(crew.Alpha.User, crew.Bravo.Team)
        );
        var (admin, engineer) = (await PlantedPassAsync(crew.Admin.User, crew.Alpha.Team), await PlantedPassAsync(crew.Engineer.User, crew.Alpha.Team));
        var gone = await World.AddMemberAsync(cluster, crew.Alpha, "Gus Gone", "admin", Cancel);
        var goneAdmin = await PlantedPassAsync(gone.User, crew.Alpha.Team);
        await HandAsync("update team.person set removed_at = now() where id = @person", ("person", await PersonOfAsync(crew.Admin.Membership)));
        await HandAsync("update team.membership set ends_at = now() - interval '1 second' where id = @id", ("id", crew.Engineer.Membership));
        await HandAsync("delete from team.membership where id = @id", ("id", gone.Membership));

        async Task<Answer> RefusedAsync(string body, string why)
        {
            var mark = site.Log.Lines.Count;
            var answer = await site.PostAsync(SignInApi.ReadMembersPath, body);
            Assert.Equal([$"Warning: A sign-in step was refused at members read: {why}."], site.Log.Since(mark));
            return answer;
        }

        static string Is(string role) => $"the account is {role} in the pass's team, for whom the members page does not open";
        const string NotATeamPass = "the pass is not a team's pass that is unexpired";
        const string NoMember = "the account has no live membership of the pass's team";
        List<Answer> refused =
        [
            await RefusedAsync(PassBody(driver), Is("driver")),
            await RefusedAsync(PassBody(viewer), Is("viewer")),
            await RefusedAsync(PassBody(support), Is("viewer")),
            await RefusedAsync(PassBody(bravos), Is("driver")),
            await RefusedAsync(PassBody(account), NotATeamPass),
            await RefusedAsync(PassBody(expired), NotATeamPass),
            await RefusedAsync(PassBody(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))), NotATeamPass),
            await RefusedAsync(PassBody(admin), NoMember),
            await RefusedAsync(PassBody(engineer), NoMember),
            await RefusedAsync(PassBody(goneAdmin), NoMember),
            await RefusedAsync(PassBody("abc"), "the pass is not 32 bytes in base64url"),
            await RefusedAsync($$"""{"pass":"{{driver}}","team":"{{crew.Alpha.Team}}"}""", "the body is not the route's JSON"),
            await RefusedAsync("not json", "the body is not the route's JSON"),
        ];
        await HandAsync("update operator.team set status = 'suspended' where id = @team", ("team", crew.Alpha.Team));
        refused.Add(await RefusedAsync(PassBody(await PlantedPassAsync(crew.Alpha.User, crew.Alpha.Team)), NoMember));

        Assert.All(refused, answer => Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody, true), (answer.Status, answer.Body, answer.NoStore)));
    }

    /// <summary>
    /// The one way from a key touch to the page: enrolled by the invitation's routes, signed in on
    /// the sign-in host (an account's pass, which the page refuses), the team picked (a team's
    /// pass), and the page read with it. No line of the service's log holds a pass or an address.
    /// </summary>
    [Fact]
    public async Task TheWayFromAKeyTouchToThePageIsSignInThenTheTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var token = InvitationLink.NewToken();
        TeamMaking.Made made;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            made = Assert.IsType<TeamMaking.Made>(
                await new SignInDatabase(database).MakeTeamAsync(
                    new NewTeam("Alpha Racing", "Ada Owner", "ada@example.com", InvitationLink.HashOf(token), DateTimeOffset.UtcNow.AddDays(7)),
                    World.Unmailed,
                    Cancel
                )
            );
        }

        var link = new InvitationLink(made.Team, token);
        var key = new SoftAuthenticator();
        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, (await site.AcceptAsync(link, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult)).Status);
        var begun = await site.BeginAsync();
        var finished = await site.FinishAsync(begun.Ceremony, key.Assert(begun.Options, SignInSite.Origin, 1));
        var pass = finished.Json.GetProperty("pass").GetString()!;
        Assert.Equal("owner", finished.Json.GetProperty("teams")[0].GetProperty("role").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.ReadMembersPath, PassBody(pass))).Status);
        var teamPass = (await site.TeamAsync(pass, made.Team)).Json.GetProperty("pass").GetString()!;
        var read = await site.PostAsync(SignInApi.ReadMembersPath, PassBody(teamPass));

        Assert.Equal(HttpStatusCode.OK, read.Status);
        var only = Assert.Single(read.Json.GetProperty("members").EnumerateArray());
        Assert.Equal(
            ("Ada Owner", "owner", "ada@example.com", JsonValueKind.Null, JsonValueKind.Null),
            (
                only.GetProperty("name").GetString(),
                only.GetProperty("role").GetString(),
                only.GetProperty("address").GetString(),
                only.GetProperty("lastActive").ValueKind,
                only.GetProperty("lastRecovered").ValueKind
            )
        );
        Assert.Empty(read.Json.GetProperty("invitations").EnumerateArray());
        Assert.DoesNotContain(
            site.Log.Lines,
            line =>
                line.Contains("ada@", StringComparison.OrdinalIgnoreCase)
                || line.Contains(pass, StringComparison.Ordinal)
                || line.Contains(teamPass, StringComparison.Ordinal)
        );
    }
}
