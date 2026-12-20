using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// Removing a member through the sign-in service's route (#434 B4, B8; #443 K8; #433, ruling 91;
/// slice 6): what goes with the membership, and what does not; who may remove whom; and what is
/// refused, alike and with the one answer that says nothing of why. The passes are planted in the
/// database.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class RemoveMemberApiTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static string Body(string pass, Guid membership) =>
        new JsonObject { ["pass"] = pass, ["membership"] = membership.ToString() }.ToJsonString();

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

    /// <summary>A code of the account for the team, unredeemed: its hash.</summary>
    private async Task<byte[]> PlantedCodeAsync(Guid user, Guid team)
    {
        var hash = World.MadeUp();
        await HandAsync(
            "insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at) values (@user, @team, 'web', @hash, @hash, now() + interval '1 minute')",
            ("user", user),
            ("team", team),
            ("hash", hash)
        );
        return hash;
    }

    private Task<Guid> PersonOfAsync(Guid membership) =>
        Look<Guid>("select person_id from team.membership where id = @membership", ("membership", membership));

    /// <summary>An invitation planted in the team, pending, naming the person (if any), to the address (else a made-up one): its id.</summary>
    private async Task<Guid> InvitationAsync(Guid team, Guid? person, Guid by, string? address = null)
    {
        var id = Guid.CreateVersion7();
        await HandAsync(
            """
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, @id, @email, 'driver', @person, @by, @hash, now() + interval '7 days')
            """,
            ("team", team),
            ("id", id),
            ("email", address ?? $"invited-{Guid.NewGuid():N}@example.com"),
            ("person", person is { } named ? named : (object)DBNull.Value),
            ("by", by),
            ("hash", World.MadeUp())
        );
        return id;
    }

    /// <summary>The team's audit rows for invitations revoked, in the order of the ids given: who, which, and the detail.</summary>
    private Task<string> RevocationAuditsAsync(Guid team, params Guid[] invitations) =>
        Look<string>(
            """
            select coalesce(string_agg(format('%s %s: %s %s %s, %s', actor_kind, actor_id, action, target_kind, target_id, detail), '; '
                order by array_position(@invitations, target_id)), '')
            from team.audit_outbox where team_id = @team and action = 'invitation revoked' and target_id = any(@invitations)
            """,
            ("team", team),
            ("invitations", invitations)
        );

    /// <summary>What ways in an account has to a team: its passes, its unredeemed codes and its live sign-ins.</summary>
    private Task<string> WaysInAsync(Guid user, Guid team) =>
        Look<string>(
            """
            select format('passes %s, codes unused %s, sign-ins live %s',
                (select count(*) from account.page_pass where user_id = @user and team_id = @team),
                (select count(*) from account.auth_code where user_id = @user and team_id = @team and used_at is null),
                (select count(*) from account.sign_in where user_id = @user and team_id = @team and revoked_at is null))
            """,
            ("user", user),
            ("team", team)
        );

    /// <summary>Whether the guard admits a request with the sign-in's token.</summary>
    private async Task<bool> AdmittedAsync(byte[] hash)
    {
        try
        {
            await World.AsServerAsync(cluster, hash, connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel), Cancel);
            return true;
        }
        catch (PostgresException refused) when (refused.SqlState == "28000")
        {
            return false;
        }
    }

    /// <summary>
    /// The owner removes a driver who is a member of a second team too. The membership goes, its
    /// audit row naming the owner's person; the driver's sign-in to the team ends, and the guard
    /// refuses it at once; their passes for the team go and their code for it is used; the
    /// pending invitation that names them is revoked, keeping its address, with the team's audit
    /// row for it; and their account is
    /// told, naming the team. Their person stays, and nothing of theirs in the other team, nor
    /// their account's own pass, nor another person's invitation, is touched. Invited back, as the
    /// same person and to the account's own address, and accepted with the account's passkey
    /// (#434 slice 6), they are a member again, and the person's old sign-in stays refused.
    /// </summary>
    [Fact]
    public async Task TheOwnerRemovesAMemberWithEveryWayInTheyHadToTheTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        await World.JoinAsync(cluster, bravo.Team, driver.User, "Dee Driver", "driver", Cancel);
        var person = await PersonOfAsync(driver.Membership);
        var (alphaSignIn, bravoSignIn) = (await World.SignInAsync(cluster, alpha.Team, driver.User, Cancel), await World.SignInAsync(cluster, bravo.Team, driver.User, Cancel));
        await PlantedPassAsync(driver.User, alpha.Team);
        await PlantedPassAsync(driver.User, bravo.Team);
        await PlantedPassAsync(driver.User, null);
        await PlantedCodeAsync(driver.User, alpha.Team);
        await PlantedCodeAsync(driver.User, bravo.Team);
        var namesThem = await InvitationAsync(alpha.Team, person, alpha.Person);
        var namesAnother = await InvitationAsync(alpha.Team, null, alpha.Person);
        var ownersPass = await PlantedPassAsync(alpha.User, alpha.Team);

        var mark = site.Log.Lines.Count;
        var removed = await site.PostAsync(SignInApi.RemoveMemberPath, Body(ownersPass, driver.Membership));

        Assert.Equal((HttpStatusCode.OK, """{"removed":true}""", true), (removed.Status, removed.Body, removed.NoStore));
        Assert.Equal(
            [$"Information: Membership {driver.Membership} of team {alpha.Team} was removed: 1 passes removed, 1 codes and 1 sign-ins ended, 1 invitations revoked."],
            site.Log.Since(mark)
        );
        Assert.Equal(0L, await Look<long>("select count(*) from team.membership where id = @id", ("id", driver.Membership)));
        Assert.Equal(
            $"person {alpha.Person}: membership removed, user {driver.User}, person {person}, role driver",
            await Look<string>(
                "select format('%s %s: %s, %s', actor_kind, actor_id, action, detail) from team.audit_outbox where team_id = @team and target_id = @id and action = 'membership removed'",
                ("team", alpha.Team),
                ("id", driver.Membership)
            )
        );
        Assert.Equal(
            "Dee Driver, not removed",
            await Look<string>(
                "select name || case when removed_at is null then ', not removed' else ', removed' end from team.person where team_id = @team and id = @person",
                ("team", alpha.Team),
                ("person", person)
            )
        );
        Assert.Equal(
            ("passes 0, codes unused 0, sign-ins live 0", "passes 1, codes unused 1, sign-ins live 1", 1L),
            (
                await WaysInAsync(driver.User, alpha.Team),
                await WaysInAsync(driver.User, bravo.Team),
                await Look<long>("select count(*) from account.page_pass where user_id = @user and team_id is null", ("user", driver.User))
            )
        );
        Assert.Equal(
            "revoked, keeps its address; pending",
            await Look<string>(
                """
                select string_agg(case when revoked_at is null then 'pending' else 'revoked' || case when email is not null then ', keeps its address' end end, '; ' order by id <> @them)
                from team.invitation where id in (@them, @another)
                """,
                ("them", namesThem),
                ("another", namesAnother)
            )
        );
        Assert.Equal(
            $"person {alpha.Person}: invitation revoked invitation {namesThem}, role driver",
            await RevocationAuditsAsync(alpha.Team, namesThem, namesAnother)
        );
        var teamName = await Look<string>("select name from operator.team where id = @team", ("team", alpha.Team));
        Assert.Equal(
            $"removed from team: from the team {teamName}",
            await Look<string>("select kind || ': ' || detail from account.user_security_event where user_id = @user and kind = 'removed from team'", ("user", driver.User))
        );
        Assert.Equal((false, true), (await AdmittedAsync(alphaSignIn), await AdmittedAsync(bravoSignIn)));

        // Invited back, and accepted by the data layer's own methods, which the routes call (the
        // passkey library stood in for: the answer is taken as the account's passkey, planted):
        // a new membership, and the person's old sign-in to the team is still refused.
        var credential = RandomNumberGenerator.GetBytes(16);
        await HandAsync(
            """
            insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
            values (@user, 1, @credential, @key, 0, true, '{internal}')
            """,
            ("user", driver.User),
            ("credential", credential),
            ("key", RandomNumberGenerator.GetBytes(77))
        );
        var token = InvitationLink.NewToken();
        var back = await InvitationAsync(
            alpha.Team,
            person,
            alpha.Person,
            await Look<string>("select email from account.user_account where id = @user", ("user", driver.User))
        );
        await HandAsync("update team.invitation set token_hash = @hash where id = @id", ("hash", InvitationLink.HashOf(token)), ("id", back));
        var key = new InvitationKey(alpha.Team, InvitationLink.HashOf(token));
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            var signIn = new SignInDatabase(database);
            var opened = Assert.IsType<InvitationOpening.Opened>(
                await signIn.OpenInvitationAsync(
                    key,
                    DateTimeOffset.UtcNow.AddMinutes(5),
                    (_, _) => throw new InvalidOperationException("The address has an account: no registration is opened."),
                    _ => Task.FromResult(new SignInCeremony("{}", "{}")),
                    Cancel
                )
            );
            Assert.True(opened.HasAccount);
            Assert.IsType<InvitationAcceptance.Accepted>(
                await signIn.AcceptInvitationAsync(
                    key,
                    opened.Ceremony,
                    null,
                    World.Today,
                    (_, _) => throw new InvalidOperationException("The ceremony is an assertion."),
                    (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(driver.User, credential, 1)),
                    new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                    Cancel
                )
            );
        }

        Assert.Equal(
            "driver, person kept",
            await Look<string>(
                "select role || case when person_id = @person then ', person kept' end from team.membership where team_id = @team and user_id = @user",
                ("team", alpha.Team),
                ("user", driver.User),
                ("person", person)
            )
        );
        Assert.False(await AdmittedAsync(alphaSignIn));
        Assert.True(await AdmittedAsync(await World.SignInAsync(cluster, alpha.Team, driver.User, Cancel)));
    }

    /// <summary>
    /// The team's pending invitations the removed member made are revoked, whomever they are to
    /// (#433, ruling 104), each with the team's audit row: one to a stranger, and one that names
    /// the member themselves, which is revoked, audited and counted once. One another member made
    /// for a stranger stays, and so does one the same account made in another team.
    /// </summary>
    [Fact]
    public async Task TheInvitationsTheMemberMadeAreRevokedOnceEach()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var engineer = await World.AddMemberAsync(cluster, alpha, "Eli Engineer", "engineer", Cancel);
        await World.JoinAsync(cluster, bravo.Team, engineer.User, "Eli Engineer", "engineer", Cancel);
        var person = await PersonOfAsync(engineer.Membership);
        var bravoPerson = await Look<Guid>(
            "select person_id from team.membership where team_id = @team and user_id = @user",
            ("team", bravo.Team),
            ("user", engineer.User)
        );
        var forStranger = await InvitationAsync(alpha.Team, null, person);
        var namesThemselves = await InvitationAsync(alpha.Team, person, person);
        var byAnother = await InvitationAsync(alpha.Team, null, alpha.Person);
        var otherTeam = await InvitationAsync(bravo.Team, null, bravoPerson);
        var ownersPass = await PlantedPassAsync(alpha.User, alpha.Team);

        var mark = site.Log.Lines.Count;
        var removed = await site.PostAsync(SignInApi.RemoveMemberPath, Body(ownersPass, engineer.Membership));

        Assert.Equal((HttpStatusCode.OK, """{"removed":true}"""), (removed.Status, removed.Body));
        Assert.Equal(
            [$"Information: Membership {engineer.Membership} of team {alpha.Team} was removed: 0 passes removed, 0 codes and 0 sign-ins ended, 2 invitations revoked."],
            site.Log.Since(mark)
        );
        Assert.Equal(
            "revoked; revoked; pending; pending",
            await Look<string>(
                """
                select string_agg(case when revoked_at is null then 'pending' else 'revoked' end, '; '
                    order by array_position(array[@stranger, @themselves, @another, @other]::uuid[], id))
                from team.invitation where id in (@stranger, @themselves, @another, @other)
                """,
                ("stranger", forStranger),
                ("themselves", namesThemselves),
                ("another", byAnother),
                ("other", otherTeam)
            )
        );
        Assert.Equal(
            $"person {alpha.Person}: invitation revoked invitation {forStranger}, role driver; "
                + $"person {alpha.Person}: invitation revoked invitation {namesThemselves}, role driver",
            await RevocationAuditsAsync(alpha.Team, forStranger, namesThemselves, byAnother)
        );
        Assert.Equal("", await RevocationAuditsAsync(bravo.Team, otherTeam));
    }

    /// <summary>
    /// The team's pending invitations to the removed member's account address are revoked with
    /// those that name their person: one that names nobody, and one that names another person, so
    /// that neither brings the account straight back, each with the team's audit row for an
    /// invitation revoked, naming the owner who removed and the role. One to another address that
    /// names nobody stays, and so does another team's to the same address. The address is in no
    /// log line and no event.
    /// </summary>
    [Fact]
    public async Task AnInvitationToTheAccountsAddressIsRevokedWhomeverItNames()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        var address = await Look<string>("select email from account.user_account where id = @user", ("user", driver.User));
        var namesNobody = await InvitationAsync(alpha.Team, null, alpha.Person, address);
        var namesAnother = await InvitationAsync(alpha.Team, alpha.Person, alpha.Person, address);
        var elsewhere = await InvitationAsync(alpha.Team, null, alpha.Person);
        var otherTeam = await InvitationAsync(bravo.Team, null, bravo.Person, address);
        var ownersPass = await PlantedPassAsync(alpha.User, alpha.Team);

        var mark = site.Log.Lines.Count;
        var removed = await site.PostAsync(SignInApi.RemoveMemberPath, Body(ownersPass, driver.Membership));

        Assert.Equal((HttpStatusCode.OK, """{"removed":true}"""), (removed.Status, removed.Body));
        var log = site.Log.Since(mark);
        Assert.Equal(
            [$"Information: Membership {driver.Membership} of team {alpha.Team} was removed: 0 passes removed, 0 codes and 0 sign-ins ended, 2 invitations revoked."],
            log
        );
        Assert.DoesNotContain(log, line => line.Contains(address, StringComparison.Ordinal));
        Assert.Equal(
            "revoked; revoked; pending; pending",
            await Look<string>(
                """
                select string_agg(case when revoked_at is null then 'pending' else 'revoked' end, '; '
                    order by array_position(array[@nobody, @another, @elsewhere, @other]::uuid[], id))
                from team.invitation where id in (@nobody, @another, @elsewhere, @other)
                """,
                ("nobody", namesNobody),
                ("another", namesAnother),
                ("elsewhere", elsewhere),
                ("other", otherTeam)
            )
        );
        Assert.Equal(
            $"person {alpha.Person}: invitation revoked invitation {namesNobody}, role driver; "
                + $"person {alpha.Person}: invitation revoked invitation {namesAnother}, role driver",
            await RevocationAuditsAsync(alpha.Team, namesNobody, namesAnother, elsewhere)
        );
        Assert.Equal("", await RevocationAuditsAsync(bravo.Team, otherTeam));
        Assert.Equal(
            0L,
            await Look<long>(
                "select count(*) from account.user_security_event where user_id = @user and position(@address in detail) > 0",
                ("user", driver.User),
                ("address", address)
            )
        );
    }

    /// <summary>
    /// An admin removes an engineer, a driver, a viewer and a support membership the team let in
    /// (#433, ruling 91), each audit row naming the admin's person; and a membership whose account is gone is removed
    /// all the same, with no account to tell.
    /// </summary>
    [Fact]
    public async Task AnAdminRemovesAnEngineerADriverAViewerAndASupportMembership()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var engineer = await World.AddMemberAsync(cluster, alpha, "Eve Engineer", "engineer", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        var viewer = await World.AddMemberAsync(cluster, alpha, "Val Viewer", "viewer", Cancel);
        var support = await World.AddMemberAsync(cluster, alpha, "Sam Support", "viewer", Cancel);
        await HandAsync(
            "update team.membership set support_reason = 'Looking into a report from the team', by_operator = false, ends_at = created_at + interval '24 hours' where id = @id",
            ("id", support.Membership)
        );
        var gone = await World.AddMemberAsync(cluster, alpha, "Gus Gone", "viewer", Cancel);
        await HandAsync("delete from account.user_account where id = @id", ("id", gone.User));
        var adminsPerson = await PersonOfAsync(admin.Membership);
        var pass = await PlantedPassAsync(admin.User, alpha.Team);

        foreach (var member in new[] { engineer, driver, viewer, support, gone })
        {
            var removed = await site.PostAsync(SignInApi.RemoveMemberPath, Body(pass, member.Membership));
            Assert.Equal((HttpStatusCode.OK, """{"removed":true}"""), (removed.Status, removed.Body));
        }

        Assert.Equal(
            "owner, admin",
            await Look<string>("select string_agg(role, ', ' order by created_at, id) from team.membership where team_id = @team", ("team", alpha.Team))
        );
        Assert.Equal(
            5L,
            await Look<long>(
                "select count(*) from team.audit_outbox where team_id = @team and action = 'membership removed' and actor_kind = 'person' and actor_id = @person",
                ("team", alpha.Team),
                ("person", adminsPerson)
            )
        );
        Assert.Equal(4L, await Look<long>("select count(*) from account.user_security_event where kind = 'removed from team'"));
    }

    /// <summary>
    /// Nobody removes the owner, nor their own membership; an admin removes no admin; an engineer,
    /// a driver and a viewer remove nobody, refused on a plain read before anything is held,
    /// whatever membership they name; neither the owner nor an admin removes a break-glass, which
    /// only the operator ends (#434 B9); a membership of another team, or none, is not found
    /// by its id; a pass that is not a team's and unexpired is refused, and so is a body that is
    /// not the route's. Each is the one refusal, its reason in the log alone, and nothing is
    /// removed.
    /// </summary>
    [Fact]
    public async Task WhatMayNotBeRemovedIsRefusedAlike()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var other = await World.AddMemberAsync(cluster, alpha, "Bea Admin", "admin", Cancel);
        var engineer = await World.AddMemberAsync(cluster, alpha, "Eve Engineer", "engineer", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        var viewer = await World.AddMemberAsync(cluster, alpha, "Val Viewer", "viewer", Cancel);
        var bravos = await World.AddMemberAsync(cluster, bravo, "Bob Bravo", "driver", Cancel);
        var glass = await World.AddMemberAsync(cluster, alpha, "Inferno Racing support (Sam)", "viewer", Cancel);
        await HandAsync(
            "update team.membership set support_reason = 'Looking into a report of abuse', by_operator = true, ends_at = created_at + interval '24 hours' where id = @id",
            ("id", glass.Membership)
        );
        var (owner, admins, engineers, drivers) = (
            await PlantedPassAsync(alpha.User, alpha.Team),
            await PlantedPassAsync(admin.User, alpha.Team),
            await PlantedPassAsync(engineer.User, alpha.Team),
            await PlantedPassAsync(driver.User, alpha.Team)
        );
        var (account, expired) = (await PlantedPassAsync(alpha.User, null), await PlantedPassAsync(alpha.User, alpha.Team, "-1 second"));
        var before = await Look<long>("select count(*) from team.membership");

        async Task<Answer> RefusedAsync(string body, string why)
        {
            var mark = site.Log.Lines.Count;
            var answer = await site.PostAsync(SignInApi.RemoveMemberPath, body);
            Assert.Equal([$"Warning: A sign-in step was refused at member remove: {why}."], site.Log.Since(mark));
            return answer;
        }

        static string May(string actor, string target) => $"the actor is {actor} and the membership {target}, which that role may not remove";
        const string Own = "the actor named their own membership";
        const string NoRemover = "the pass's account is no live owner or admin of its team";
        const string NotFound = "the pass's team has no membership of the id";
        const string NotATeamPass = "the pass is not a team's pass that is unexpired";
        const string BreakGlass = "the membership is a break-glass, which only the operator ends";
        Answer[] refused =
        [
            await RefusedAsync(Body(admins, alpha.Membership), May("admin", "owner")),
            await RefusedAsync(Body(admins, other.Membership), May("admin", "admin")),
            await RefusedAsync(Body(owner, alpha.Membership), Own),
            await RefusedAsync(Body(admins, admin.Membership), Own),
            await RefusedAsync(Body(owner, glass.Membership), BreakGlass),
            await RefusedAsync(Body(admins, glass.Membership), BreakGlass),
            await RefusedAsync(Body(engineers, driver.Membership), NoRemover),
            await RefusedAsync(Body(drivers, viewer.Membership), NoRemover),
            await RefusedAsync(Body(drivers, Guid.CreateVersion7()), NoRemover),
            await RefusedAsync(Body(owner, bravos.Membership), NotFound),
            await RefusedAsync(Body(owner, Guid.CreateVersion7()), NotFound),
            await RefusedAsync(Body(account, driver.Membership), NotATeamPass),
            await RefusedAsync(Body(expired, driver.Membership), NotATeamPass),
            await RefusedAsync(Body(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)), driver.Membership), NotATeamPass),
            await RefusedAsync(Body("abc", driver.Membership), "the pass is not 32 bytes in base64url"),
            await RefusedAsync($$"""{"pass":"{{owner}}","membership":"not an id"}""", "the body is not the route's JSON"),
            await RefusedAsync($$"""{"pass":"{{owner}}"}""", "the body is not the route's JSON"),
        ];

        Assert.All(refused, answer => Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody, true), (answer.Status, answer.Body, answer.NoStore)));
        Assert.Equal(before, await Look<long>("select count(*) from team.membership"));
        Assert.Equal(0L, await Look<long>("select count(*) from account.user_security_event where kind = 'removed from team'"));

        // A member removed is not found a second time; one whose person is removed acts no more.
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync(SignInApi.RemoveMemberPath, Body(owner, driver.Membership))).Status);
        await RefusedAsync(Body(owner, driver.Membership), NotFound);
        await HandAsync("update team.person set removed_at = now() where id = @person", ("person", await PersonOfAsync(admin.Membership)));
        await RefusedAsync(Body(admins, viewer.Membership), NoRemover);
    }

    /// <summary>
    /// The statement itself never removes the owner's membership, nor one whose account or role is
    /// not the one it is told: whatever a caller read, it removes no row then.
    /// </summary>
    [Fact]
    public async Task TheStatementRemovesNoOwnerAndNothingItWasNotTold()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var driver = await World.AddMemberAsync(cluster, alpha, "Dan Driver", "driver", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        foreach (var gone in new[]
        {
            new MembershipGone(alpha.Team, alpha.Membership, alpha.User, "owner"),
            new MembershipGone(alpha.Team, driver.Membership, alpha.User, "driver"),
            new MembershipGone(alpha.Team, driver.Membership, driver.User, "viewer"),
            new MembershipGone(Guid.CreateVersion7(), driver.Membership, driver.User, "driver"),
        })
        {
            Assert.Equal(
                0,
                await database.InTransactionAsync(
                    SignInDatabase.Role,
                    transaction => transaction.RunAsync(SignInSql.RemoveMembership, gone),
                    Cancel,
                    Actor.Person(alpha.Person)
                )
            );
        }

        Assert.Equal(2L, await Look<long>("select count(*) from team.membership where team_id = @team", ("team", alpha.Team)));
    }
}
