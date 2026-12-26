using InfernoCloud.Data;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class SupportGrantTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Reason = "The lap times of Sunday's race";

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

    internal static async Task<byte[]> PassAsync(TestCluster cluster, Guid user, Guid? team, CancellationToken cancel, string lasts = "5 minutes")
    {
        var hash = World.MadeUp();
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + cast(@lasts as interval))",
            cancel,
            ("user", user),
            ("team", team is { } given ? (object)given : DBNull.Value),
            ("hash", hash),
            ("lasts", lasts)
        );
        return hash;
    }

    internal static async Task<(Guid Id, Guid User, string Address)> ListedAsync(TestCluster cluster, string name, CancellationToken cancel)
    {
        var (id, user) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var address = $"support-{user:N}@example.com";
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            """
            insert into account.user_account (id, email, email_verified_at, birth_date, country) values (@user, @address, now(), date '1985-07-21', 'JP');
            insert into operator.support_person (id, user_id, name) values (@id, @user, @name);
            """,
            cancel,
            ("id", id),
            ("user", user),
            ("address", address),
            ("name", name)
        );
        return (id, user, address);
    }

    internal static async Task<SignInStep<SupportGranted>> GrantAsync(
        TestCluster cluster,
        byte[] pass,
        Guid supportPerson,
        CancellationToken cancel,
        string reason = Reason,
        int hours = 24
    )
    {
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        return await new SignInDatabase(database).GrantSupportAsync(Permissions.SupportGrant, pass, supportPerson, reason, hours, cancel);
    }

    private Task<SignInStep<SupportGranted>> GrantAsync(byte[] pass, Guid supportPerson, string reason = Reason, int hours = 24) =>
        GrantAsync(cluster, pass, supportPerson, Cancel, reason, hours);

    private Task<Guid> PersonOfAsync(Guid membership) =>
        Look<Guid>("select person_id from team.membership where id = @membership", ("membership", membership));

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

    [Fact]
    public async Task AnOwnerOrAnAdminLetsSupportInAsAViewerUntilItsEnd()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var sam = await ListedAsync(cluster, "Sam", Cancel);
        var bo = await ListedAsync(cluster, "Bo", Cancel);
        var ownersPass = await PassAsync(cluster, alpha.User, alpha.Team, Cancel);
        var adminsPass = await PassAsync(cluster, admin.User, alpha.Team, Cancel);

        var bySam = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(ownersPass, sam.Id, "  " + Reason + "  ")).Made;
        var byBo = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(adminsPass, bo.Id, hours: 72)).Made;

        Assert.Equal((alpha.Team, sam.User, sam.Id, false), (bySam.Team, bySam.Account, bySam.SupportPerson, bySam.Replaced));
        foreach (var (made, hours) in new[] { (bySam, 24), (byBo, 72) })
        {
            Assert.Equal(
                $"viewer f {Reason} f {hours * 3600}",
                await Look<string>(
                    "select format('%s %s %s %s %s', role, scoped, support_reason, by_operator, extract(epoch from ends_at - created_at)::int) from team.membership where id = @id",
                    ("id", made.Membership)
                )
            );
            Assert.Equal(
                made.EndsAt.UtcDateTime,
                await Look<DateTime>("select ends_at from team.membership where id = @id", ("id", made.Membership))
            );
        }

        Assert.Equal("Inferno Racing support (Sam)", await Look<string>("select name from team.person where id = @id", ("id", await PersonOfAsync(bySam.Membership))));
        var adminsPerson = await PersonOfAsync(admin.Membership);
        foreach (var (made, person) in new[] { (bySam, alpha.Person), (byBo, adminsPerson) })
        {
            Assert.Equal(
                $"person {person}: membership made",
                await Look<string>(
                    "select format('%s %s: %s', actor_kind, actor_id, action) from team.audit_outbox where team_id = @team and target_id = @id",
                    ("team", alpha.Team),
                    ("id", made.Membership)
                )
            );
            var detail = await Look<string>("select detail from team.audit_outbox where target_id = @id", ("id", made.Membership));
            Assert.Contains($"support: {Reason}", detail, StringComparison.Ordinal);
            Assert.Contains("until ", detail, StringComparison.Ordinal);
        }

        Assert.Equal(
            $"let in as support: let in to alpha until {bySam.EndsAt:yyyy-MM-dd HH:mm} UTC",
            await Look<string>("select kind || ': ' || detail from account.user_security_event where user_id = @user", ("user", sam.User))
        );

        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var page = Assert.IsType<MembersPage.Whole>(
            Assert.IsType<SignInStep<MembersPage>.Done>(await new SignInDatabase(database).ReadMembersAsync(Permissions.MembersRead, ownersPass, Cancel)).Made
        );
        Assert.Equal([new SupportPerson(bo.Id, "Bo"), new SupportPerson(sam.Id, "Sam")], page.SupportPeople);
        var shown = page.Members.Single(member => member.Membership == bySam.Membership);
        Assert.Equal("Sam", shown.SupportName);
        Assert.False(shown.ByOperator);
        Assert.Equal(Reason, shown.SupportReason);
        Assert.Equal(sam.Address, shown.Address);
        Assert.Equal(bySam.EndsAt, shown.EndsAt);
        Assert.All(page.Members.Where(member => member.SupportReason is null), member => Assert.Null(member.SupportName));
    }

    [Fact]
    public async Task TheTableRefusesSeventyThreeHoursAndAReasonOfNineCharacters()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);

        async Task<string> InsertAsync(string reason, int hours)
        {
            var listed = await ListedAsync(cluster, "Sam", Cancel);
            await using var database = cluster.Service(TestCluster.Logins.SignIn);
            try
            {
                await database.InTransactionAsync(
                    SignInDatabase.Role,
                    async transaction =>
                    {
                        await transaction.ActAsAsync(Actor.Person(alpha.Person));
                        var person = Guid.CreateVersion7();
                        await transaction.RunAsync(SignInSql.MakePerson, new NewPerson(alpha.Team, person, "Inferno Racing support (Sam)"));
                        return await transaction.RunAsync(
                            SignInSql.InsertSupportMembership,
                            new NewSupportMembership(alpha.Team, Guid.CreateVersion7(), person, listed.User, reason, hours)
                        );
                    },
                    Cancel
                );
                return "made";
            }
            catch (DatabaseException refused)
            {
                return refused.Constraint ?? refused.Message;
            }
        }

        Assert.Equal("made", await InsertAsync("0123456789", 72));
        Assert.Equal("membership_support_shape", await InsertAsync("0123456789", 73));
        Assert.Equal("membership_support_shape", await InsertAsync("012345678", 24));
        Assert.Equal(1L, await Look<long>("select count(*) from team.membership where support_reason is not null"));
    }

    [Fact]
    public async Task EveryRefusalWritesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var ownersPass = await PassAsync(cluster, alpha.User, alpha.Team, Cancel);
        var sam = await ListedAsync(cluster, "Sam", Cancel);
        var live = await ListedAsync(cluster, "Liv", Cancel);
        Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(ownersPass, live.Id));
        var off = await ListedAsync(cluster, "Oz", Cancel);
        await HandAsync("update operator.support_person set removed_at = now() where id = @id", ("id", off.Id));
        var gone = await ListedAsync(cluster, "Gus", Cancel);
        await HandAsync("delete from account.user_account where id = @id", ("id", gone.User));
        var member = await ListedAsync(cluster, "Dee", Cancel);
        await World.JoinAsync(cluster, alpha.Team, member.User, "Dee Driver", "driver", Cancel);
        var readers = new List<byte[]>();
        foreach (var role in new[] { "engineer", "driver", "viewer" })
        {
            var reader = await World.AddMemberAsync(cluster, alpha, $"A {role}", role, Cancel);
            readers.Add(await PassAsync(cluster, reader.User, alpha.Team, Cancel));
        }

        var accountsPass = await PassAsync(cluster, alpha.User, null, Cancel);
        var expired = await PassAsync(cluster, alpha.User, alpha.Team, Cancel, "-1 minute");
        const string Written = """
            select format('%s %s %s %s', (select count(*) from team.membership), (select count(*) from team.person),
                (select count(*) from account.user_security_event), (select count(*) from team.audit_outbox))
            """;
        var before = await Look<string>(Written);

        var refused = new List<SignInStep<SupportGranted>>();
        foreach (var pass in readers)
        {
            await Assert.ThrowsAsync<RoleRefused>(() => GrantAsync(pass, sam.Id));
        }

        foreach (var pass in new[] { accountsPass, expired })
        {
            refused.Add(await GrantAsync(pass, sam.Id));
        }

        foreach (var listed in new[] { Guid.CreateVersion7(), off.Id, gone.Id, member.Id, live.Id })
        {
            refused.Add(await GrantAsync(ownersPass, listed));
        }

        // Five race cars are ten UTF-16 units and five characters, which the table counts; a format
        // character (zero-width, a bidi override) is refused as a control one is.
        var car = char.ConvertFromUtf32(0x1F3CE);
        string[] unseen = [char.ConvertFromUtf32(0x200B), char.ConvertFromUtf32(0x202E)];
        foreach (
            var (reason, hours) in new[]
            {
                ("012345678", 24),
                (new string('x', 501), 24),
                ("Sunday\nnight", 24),
                (string.Concat(Enumerable.Repeat(car, 5)), 24),
                ($"The lap times{unseen[0]} of Sunday", 24),
                ($"The lap times{unseen[1]} of Sunday", 24),
                (Reason, 0),
                (Reason, 73),
            }
        )
        {
            refused.Add(await GrantAsync(ownersPass, sam.Id, reason, hours));
        }

        Assert.Equal(15, refused.Count);
        Assert.All(refused, each => Assert.IsType<SignInStep<SupportGranted>.Refused>(each));
        Assert.Equal(before, await Look<string>(Written));

        // Ten race cars are ten characters, which both the service and the table take.
        var cars = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(ownersPass, sam.Id, string.Concat(Enumerable.Repeat(car, 10)))).Made;
        Assert.Equal(10, await Look<int>("select length(support_reason) from team.membership where id = @id", ("id", cars.Membership)));
    }

    [Fact]
    public async Task EveryGrantOfOnePersonUsesTheTeamsOnePersonForThemUntilItIsRemoved()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var pass = await PassAsync(cluster, alpha.User, alpha.Team, Cancel);
        var sam = await ListedAsync(cluster, "Sam", Cancel);
        const string End = "update team.membership set created_at = now() - interval '3 days', ends_at = now() - interval '1 hour' where id = @id";
        const string People = """
            select string_agg(format('%s %s %s', id, support_person_id, case when removed_at is null then 'live' else 'removed' end), '; ' order by id)
            from team.person where team_id = @team and name = 'Inferno Racing support (Sam)'
            """;

        var first = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(pass, sam.Id)).Made;
        var person = await PersonOfAsync(first.Membership);
        Assert.Equal($"{person} {sam.Id} live", await Look<string>(People, ("team", alpha.Team)));
        await HandAsync(End, ("id", first.Membership));
        var second = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(pass, sam.Id)).Made;

        Assert.True(second.Replaced);
        Assert.Equal(second.Membership, await Look<Guid>("select id from team.membership where user_id = @user", ("user", sam.User)));
        Assert.Equal(person, await PersonOfAsync(second.Membership));
        Assert.Equal(
            $"membership made {first.Membership}; membership removed {first.Membership}; membership made {second.Membership}",
            await Look<string>(
                "select string_agg(format('%s %s', action, target_id), '; ' order by at, id) from team.audit_outbox where team_id = @team and actor_id = @person",
                ("team", alpha.Team),
                ("person", alpha.Person)
            )
        );

        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            Assert.IsType<SignInStep<MemberRemoved>.Done>(await new SignInDatabase(database).RemoveMemberAsync(Permissions.MembersRemove, pass, second.Membership, Cancel));
        }

        var third = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(pass, sam.Id)).Made;
        Assert.False(third.Replaced);
        Assert.Equal(person, await PersonOfAsync(third.Membership));
        Assert.Equal($"{person} {sam.Id} live", await Look<string>(People, ("team", alpha.Team)));

        await HandAsync(End, ("id", third.Membership));
        await HandAsync("update team.person set removed_at = now() where team_id = @team and id = @id", ("team", alpha.Team), ("id", person));
        var fourth = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(pass, sam.Id)).Made;
        var made = await PersonOfAsync(fourth.Membership);
        Assert.True(fourth.Replaced);
        Assert.NotEqual(person, made);
        Assert.Equal(
            string.Join("; ", new[] { $"{person} {sam.Id} removed", $"{made} {sam.Id} live" }.Order(StringComparer.Ordinal)),
            await Look<string>(People, ("team", alpha.Team))
        );
        Assert.Equal(1L, await Look<long>("select count(*) from team.membership where user_id = @user", ("user", sam.User)));
    }

    [Fact]
    public async Task AGrantMakesANewPersonWhereAnInvitationOrAMembershipNamesTheOneItFinds()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var pass = await PassAsync(cluster, alpha.User, alpha.Team, Cancel);
        var sam = await ListedAsync(cluster, "Sam", Cancel);

        // An invitation (revoked, so not pending) names the person the column points at.
        var invited = Guid.CreateVersion7();
        await HandAsync(
            """
            insert into team.person (team_id, id, name, support_person_id) values (@team, @person, 'Ivy Invited', @listed);
            insert into team.invitation (team_id, email, role, person_id, invited_by, token_hash, expires_at, revoked_at)
            values (@team, 'ivy@example.com', 'viewer', @person, @by, sha256('ivy'::bytea), now() + interval '7 days', now());
            """,
            ("team", alpha.Team),
            ("person", invited),
            ("listed", sam.Id),
            ("by", alpha.Person)
        );
        var first = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(pass, sam.Id)).Made;
        var made = await PersonOfAsync(first.Membership);
        Assert.NotEqual(invited, made);
        Assert.Equal(sam.Id, await Look<Guid>("select support_person_id from team.person where team_id = @team and id = @id", ("team", alpha.Team), ("id", made)));

        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            Assert.IsType<SignInStep<MemberRemoved>.Done>(await new SignInDatabase(database).RemoveMemberAsync(Permissions.MembersRemove, pass, first.Membership, Cancel));
        }

        await HandAsync("update team.person set support_person_id = null where team_id = @team and id = @id", ("team", alpha.Team), ("id", made));
        await HandAsync("update team.person set support_person_id = @listed where team_id = @team and id = @owner", ("team", alpha.Team), ("owner", alpha.Person), ("listed", sam.Id));
        var second = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(pass, sam.Id)).Made;
        var again = await PersonOfAsync(second.Membership);
        Assert.DoesNotContain(again, new[] { invited, made, alpha.Person });
        Assert.Equal(
            "Ivy Invited, Owner of alpha",
            await Look<string>("select string_agg(name, ', ' order by name) from team.person where team_id = @team and id in (@a, @b)", ("team", alpha.Team), ("a", invited), ("b", alpha.Person))
        );
    }

    [Fact]
    public async Task ASupportPersonsTeamPersonIsNeverInvited()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var pass = await PassAsync(cluster, alpha.User, alpha.Team, Cancel);
        var sam = await ListedAsync(cluster, "Sam", Cancel);
        var granted = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(pass, sam.Id)).Made;
        var person = await PersonOfAsync(granted.Membership);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        Assert.IsType<SignInStep<MemberRemoved>.Done>(await new SignInDatabase(database).RemoveMemberAsync(Permissions.MembersRemove, pass, granted.Membership, Cancel));
        var ordinary = Guid.CreateVersion7();
        await HandAsync("insert into team.person (team_id, id, name) values (@team, @id, 'Dee Driver')", ("team", alpha.Team), ("id", ordinary));

        var page = Assert.IsType<MembersPage.Whole>(
            Assert.IsType<SignInStep<MembersPage>.Done>(await new SignInDatabase(database).ReadMembersAsync(Permissions.MembersRead, pass, Cancel)).Made
        );
        Assert.Equal([new InvitablePerson(ordinary, "Dee Driver")], page.People);

        async Task<Inviting> InviteAsync(Guid named, string address)
        {
            var now = DateTimeOffset.UtcNow;
            return Assert.IsType<SignInStep<Inviting>.Done>(
                    await new SignInDatabase(database).InviteMemberAsync(
                        Permissions.MembersInvite, new MemberToInvite(
                            pass,
                            "viewer",
                            address,
                            null,
                            named,
                            World.MadeUp(),
                            now + MakeTeamCommand.InvitationLifetime,
                            Asks.DayOf(now),
                            now - Invitations.Window,
                            100,
                            100,
                            100
                        ),
                        _ => Task.CompletedTask,
                        Cancel
                    )
                )
                .Made;
        }

        var refused = Assert.IsType<Inviting.NotNow>(await InviteAsync(person, "sam.again@example.com"));
        Assert.Contains("not one of the team's who may be invited", refused.Why, StringComparison.Ordinal);
        Assert.Equal(0L, await Look<long>("select count(*) from team.invitation where person_id = @person", ("person", person)));
        Assert.IsType<Inviting.Made>(await InviteAsync(ordinary, "dee@example.com"));
    }

    [Fact]
    public async Task TheGuardAdmitsSupportUntilItsEndAndNeverAgainByTheSameSignIn()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var sam = await ListedAsync(cluster, "Sam", Cancel);
        var made = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(await PassAsync(cluster, alpha.User, alpha.Team, Cancel), sam.Id)).Made;
        var signIn = await World.SignInAsync(cluster, alpha.Team, sam.User, Cancel);
        async Task<int> TeamsAsync()
        {
            await using var database = cluster.Service(TestCluster.Logins.SignIn);
            return (
                await database.InTransactionAsync(
                    SignInDatabase.Role,
                    transaction => transaction.ReadAsync(SignInAcrossTeamsSql.TeamsOfAccount, new AccountId(sam.User)),
                    Cancel
                )
            ).Count;
        }

        Assert.True(await AdmittedAsync(signIn));
        Assert.Equal(1, await TeamsAsync());

        await HandAsync(
            "update team.membership set created_at = now() - interval '2 hours', ends_at = now() - interval '1 second' where id = @id",
            ("id", made.Membership)
        );

        Assert.False(await AdmittedAsync(signIn));
        Assert.Equal(0, await TeamsAsync());

        Assert.Equal(0, made.EarlierWaysInEnded);
        await PassAsync(cluster, sam.User, alpha.Team, Cancel);
        var again = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(await PassAsync(cluster, alpha.User, alpha.Team, Cancel), sam.Id)).Made;
        Assert.Equal((true, 2), (again.Replaced, again.EarlierWaysInEnded));
        Assert.False(await AdmittedAsync(signIn));
        Assert.Equal(
            "passes 0, sign-ins live 0",
            await Look<string>(
                """
                select format('passes %s, sign-ins live %s',
                    (select count(*) from account.page_pass where user_id = @user and team_id = @team),
                    (select count(*) from account.sign_in where user_id = @user and team_id = @team and revoked_at is null))
                """,
                ("user", sam.User),
                ("team", alpha.Team)
            )
        );
        Assert.True(await AdmittedAsync(await World.SignInAsync(cluster, alpha.Team, sam.User, Cancel)));
        Assert.Equal(1, await TeamsAsync());
    }

    [Fact]
    public async Task AnAdminEndsATeamsGrantWithItsWaysIn()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, alpha, "Ada Admin", "admin", Cancel);
        var adminsPass = await PassAsync(cluster, admin.User, alpha.Team, Cancel);
        var (sam, bo) = (await ListedAsync(cluster, "Sam", Cancel), await ListedAsync(cluster, "Bo", Cancel));
        var bySam = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(adminsPass, sam.Id)).Made;
        var byBo = Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(adminsPass, bo.Id)).Made;
        await HandAsync(
            "update team.membership set created_at = now() - interval '3 days', ends_at = now() - interval '1 hour' where id = @id",
            ("id", byBo.Membership)
        );
        var signIn = await World.SignInAsync(cluster, alpha.Team, sam.User, Cancel);
        Assert.False(await Look<bool>("select by_operator from team.membership where id = @id", ("id", bySam.Membership)));

        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var removed = Assert.IsType<SignInStep<MemberRemoved>.Done>(await new SignInDatabase(database).RemoveMemberAsync(Permissions.MembersRemove, adminsPass, bySam.Membership, Cancel));
        Assert.IsType<SignInStep<MemberRemoved>.Done>(await new SignInDatabase(database).RemoveMemberAsync(Permissions.MembersRemove, adminsPass, byBo.Membership, Cancel));

        Assert.Equal(1, removed.Made.SignIns);
        Assert.False(await AdmittedAsync(signIn));
        Assert.Equal(0L, await Look<long>("select count(*) from team.membership where support_reason is not null"));
    }

    private async Task<(int Code, string Said)> CommandAsync(params string[] arguments)
    {
        using var output = new StringWriter();
        var code = await SupportPersonCommand.RunAsync(
            arguments,
            () => cluster.Service(TestCluster.Logins.SignIn),
            new BreakGlassTests.RecordingLog(),
            null,
            output,
            TimeProvider.System,
            Cancel
        );
        return (code, output.ToString());
    }

    [Fact]
    public async Task TheCommandAddsListsAndRemovesAndNeverPrintsTheAddress()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        const string Address = "sam@support.example";
        var user = Guid.CreateVersion7();
        await HandAsync(
            "insert into account.user_account (id, email, email_verified_at) values (@user, @address, now()), (@other, 'unverified@support.example', null)",
            ("user", user),
            ("address", Address),
            ("other", Guid.CreateVersion7())
        );
        var said = new List<string>();

        async Task<(int Code, string Said)> RunAsync(params string[] arguments)
        {
            var ran = await CommandAsync(arguments);
            said.Add(ran.Said);
            return ran;
        }

        Assert.Equal(1, (await RunAsync("add", "nobody@support.example", "Sam")).Code);
        Assert.Equal(1, (await RunAsync("add", "unverified@support.example", "Sam")).Code);
        Assert.Equal(1, (await RunAsync("add", Address, " Sam")).Code);
        var added = await RunAsync("add", "SAM@Support.example", "Sam");
        Assert.Equal(0, added.Code);
        var id = await Look<Guid>("select id from operator.support_person where user_id = @user", ("user", user));
        Assert.Equal($"support-person: done: added {id} (\"Sam\") to the support list.\n", added.Said.ReplaceLineEndings("\n"));
        var again = await RunAsync("add", Address, "Sam again");
        Assert.Equal((1, "support-person: refused: that account is on the support list already. Nothing is changed."), (again.Code, again.Said.Trim()));

        var (alphasPass, bravosPass) = (await PassAsync(cluster, alpha.User, alpha.Team, Cancel), await PassAsync(cluster, bravo.User, bravo.Team, Cancel));
        Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(alphasPass, id));
        Assert.IsType<SignInStep<SupportGranted>.Done>(await GrantAsync(bravosPass, id));
        await World.SignInAsync(cluster, alpha.Team, user, Cancel);
        await World.SignInAsync(cluster, bravo.Team, user, Cancel);
        await PassAsync(cluster, user, alpha.Team, Cancel);
        var listed = await RunAsync("list");
        Assert.Equal(0, listed.Code);
        Assert.Matches($"^support-person: {id} \"Sam\", added .+ UTC, on the list\nsupport-person: done: 1 rows on the support list\\.\n$", listed.Said.ReplaceLineEndings("\n"));

        var removed = await RunAsync("remove", id.ToString());
        Assert.Equal(
            (0, $"support-person: done: took {id} (\"Sam\") off the support list, and ended 2 support memberships in 2 teams, with 2 sign-ins, 1 passes and 0 codes there."),
            (removed.Code, removed.Said.Trim())
        );
        Assert.Equal(0L, await Look<long>("select count(*) from team.membership where user_id = @user", ("user", user)));
        Assert.Equal(
            "passes 0, sign-ins live 0",
            await Look<string>(
                """
                select format('passes %s, sign-ins live %s', (select count(*) from account.page_pass where user_id = @user),
                    (select count(*) from account.sign_in where user_id = @user and revoked_at is null))
                """,
                ("user", user)
            )
        );
        Assert.Equal(
            "support ended: from the team alpha; support ended: from the team bravo",
            await Look<string>(
                "select string_agg(kind || ': ' || detail, '; ' order by detail) from account.user_security_event where user_id = @user and kind = 'support ended'",
                ("user", user)
            )
        );
        Assert.Equal(
            2L,
            await Look<long>("select count(*) from team.audit_outbox where action = 'membership removed' and actor_kind = 'operator' and actor_id is null")
        );
        Assert.True(await Look<bool>("select removed_at is not null from operator.support_person where id = @id", ("id", id)));
        Assert.Equal(1L, await Look<long>("select count(*) from team.membership where team_id = @team", ("team", alpha.Team)));

        Assert.Equal(1, (await RunAsync("remove", id.ToString())).Code);
        Assert.Equal(1, (await RunAsync("remove", "not an id")).Code);
        Assert.Equal(2, (await RunAsync()).Code);
        Assert.Equal(2, (await RunAsync("add", Address)).Code);
        Assert.Matches("taken off .+ UTC\n", (await RunAsync("list")).Said.ReplaceLineEndings("\n"));
        Assert.All(said, each => Assert.DoesNotContain(Address, each, StringComparison.OrdinalIgnoreCase));
        Assert.All(said, each => Assert.DoesNotContain("unverified@", each, StringComparison.OrdinalIgnoreCase));
    }
}
