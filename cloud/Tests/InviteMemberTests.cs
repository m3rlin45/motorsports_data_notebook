using InfernoCloud.Data;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// Inviting a member by mail, by the data layer's own method (#434 B1, B9; #433, ruling 98; slice
/// 6): the counts, each given here, the team's in its UTC day, the environment's in its UTC day
/// with make-team's among them, and the address's in its window across teams, every invitation
/// counted whatever came of it; the caller's going away after the mail cuts nothing; and the
/// statement that writes an invitation never writes the owner's.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class InviteMemberTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>A team's pass for the account, planted in the database: its hash.</summary>
    private async Task<byte[]> TeamPassAsync(Guid user, Guid team)
    {
        var hash = World.MadeUp();
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(
            "insert into account.page_pass (user_id, team_id, pass_hash, expires_at) values (@user, @team, @hash, now() + interval '5 minutes')",
            Cancel,
            ("user", user),
            ("team", team),
            ("hash", hash)
        );
        return hash;
    }

    /// <summary>
    /// An invitation of a new person as a viewer, with the counts given (else none reached), by the
    /// data layer's own method; nothing is mailed unless <paramref name="beforeCommit"/> is given.
    /// </summary>
    private async Task<Inviting> InviteAsync(
        byte[] pass,
        string address,
        int perTeam = 100,
        int perEnvironment = 100,
        int perAddress = 100,
        DateTimeOffset? dayFrom = null,
        DateTimeOffset? addressFrom = null,
        Func<Inviting.Made, Task>? beforeCommit = null,
        CancellationToken? cancel = null,
        string name = "Val Viewer"
    )
    {
        var now = DateTimeOffset.UtcNow;
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var step = await new SignInDatabase(database).InviteMemberAsync(
            new MemberToInvite(
                pass,
                "viewer",
                address,
                name,
                null,
                World.MadeUp(),
                now + MakeTeamCommand.InvitationLifetime,
                dayFrom ?? Asks.DayOf(now),
                addressFrom ?? now - Invitations.Window,
                perEnvironment,
                perTeam,
                perAddress
            ),
            beforeCommit ?? (_ => Task.CompletedTask),
            cancel ?? Cancel
        );
        return Assert.IsType<SignInStep<Inviting>.Done>(step).Made;
    }

    /// <summary>How many invitations there are that are not an owner's.</summary>
    private Task<long> MembersInvitationsAsync() => Look<long>("select count(*) from team.invitation where role <> 'owner'");

    /// <summary>
    /// A team's day counts every invitation the team made in it, make-team's and a revoked one
    /// among them, and no other team's: at its count the step is not done now and writes
    /// nothing. From a later day's start the count is again empty.
    /// </summary>
    [Fact]
    public async Task ATeamsDayCountsEveryInvitationTheTeamMade()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (alphas, bravos) = (await TeamPassAsync(alpha.User, alpha.Team), await TeamPassAsync(bravo.User, bravo.Team));

        Assert.IsType<Inviting.Made>(await InviteAsync(bravos, "b1@example.com", perTeam: 3));
        Assert.IsType<Inviting.Made>(await InviteAsync(bravos, "b2@example.com", perTeam: 3));
        var made = Assert.IsType<Inviting.Made>(await InviteAsync(alphas, "a1@example.com", perTeam: 3));
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("update team.invitation set revoked_at = now() where id = @id", Cancel, ("id", made.Invitation));
        }

        Assert.IsType<Inviting.Made>(await InviteAsync(alphas, "a2@example.com", perTeam: 3));
        var people = await Look<long>("select count(*) from team.person");
        Assert.Equal(
            new Inviting.NotNow("the team has made 3 invitations in the UTC day"),
            await InviteAsync(alphas, "a3@example.com", perTeam: 3)
        );
        Assert.Equal((4L, people), (await MembersInvitationsAsync(), await Look<long>("select count(*) from team.person")));

        Assert.IsType<Inviting.Made>(await InviteAsync(alphas, "a3@example.com", perTeam: 3, dayFrom: DateTimeOffset.UtcNow.AddSeconds(1)));
    }

    /// <summary>
    /// The environment's day counts every team's invitations, make-team's among them: at its count
    /// no team's invitation is made, and make-team, given the counts, makes no team; from a later
    /// day's start the count is again empty. make-team is held to the address's count as well.
    /// </summary>
    [Fact]
    public async Task TheEnvironmentsDayCountsEveryTeamsInvitationsAndMakeTeams()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (alphas, bravos) = (await TeamPassAsync(alpha.User, alpha.Team), await TeamPassAsync(bravo.User, bravo.Team));

        Assert.IsType<Inviting.Made>(await InviteAsync(alphas, "a1@example.com", perEnvironment: 4));
        Assert.IsType<Inviting.Made>(await InviteAsync(bravos, "b1@example.com", perEnvironment: 4));
        Assert.Equal(
            new Inviting.NotNow("this environment has made 4 invitations and break-glass notices in the UTC day"),
            await InviteAsync(alphas, "a2@example.com", perEnvironment: 4)
        );

        var now = DateTimeOffset.UtcNow;
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        NewTeam Charlie(string address, int perEnvironment, int perAddress) =>
            new("charlie", "Owner of charlie", address, World.MadeUp(), now.AddDays(7), new InvitationCounts(Asks.DayOf(now), now - Invitations.Window, perEnvironment, perAddress));
        Assert.Equal(new TeamMaking.AtACount(true), await signIn.MakeTeamAsync(Charlie("c@example.com", 4, 3), World.Unmailed, Cancel));

        // Revoked, its address still counts; and a pending one would be refused before any count.
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("update team.invitation set revoked_at = now() where email = 'a1@example.com'", Cancel);
        }

        Assert.Equal(new TeamMaking.AtACount(false), await signIn.MakeTeamAsync(Charlie("a1@example.com", 5, 1), World.Unmailed, Cancel));
        Assert.Equal(0L, await Look<long>("select count(*) from operator.team where name = 'charlie'"));

        Assert.IsType<Inviting.Made>(await InviteAsync(alphas, "a2@example.com", perEnvironment: 4, dayFrom: DateTimeOffset.UtcNow.AddSeconds(1)));
        Assert.IsType<TeamMaking.Made>(await signIn.MakeTeamAsync(Charlie("c@example.com", 6, 3), World.Unmailed, Cancel));
    }

    /// <summary>
    /// An address's window counts every team's invitations to it, whatever came of each: one that
    /// a later one replaced, kept revoked with its address, still counts. At its count none is made;
    /// counted from a moment after them, one is.
    /// </summary>
    [Fact]
    public async Task AnAddressIsCountedAcrossTeamsWhateverBecameOfEach()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var (alphas, bravos) = (await TeamPassAsync(alpha.User, alpha.Team), await TeamPassAsync(bravo.User, bravo.Team));

        Assert.IsType<Inviting.Made>(await InviteAsync(alphas, "dee@example.com", perAddress: 3));
        Assert.Equal(1, Assert.IsType<Inviting.Made>(await InviteAsync(alphas, "dee@example.com", perAddress: 3)).Revoked);
        Assert.IsType<Inviting.Made>(await InviteAsync(bravos, "dee@example.com", perAddress: 3));
        Assert.Equal(new Inviting.NotNow("the address has been invited 3 times in its window"), await InviteAsync(alphas, "dee@example.com", perAddress: 3));
        Assert.Equal(
            "revoked, pending",
            await Look<string>(
                "select string_agg(case when revoked_at is null then 'pending' else 'revoked' end, ', ' order by created_at, id) from team.invitation where team_id = @team and email = 'dee@example.com'",
                ("team", alpha.Team)
            )
        );

        Assert.IsType<Inviting.Made>(await InviteAsync(alphas, "dee@example.com", perAddress: 3, addressFrom: DateTimeOffset.UtcNow.AddSeconds(1)));
    }

    /// <summary>
    /// The caller goes away while the mail is sent: the invitation is still made and committed,
    /// since a mail sent has its invitation (the transaction no longer follows the caller once the
    /// mail is begun).
    /// </summary>
    [Fact]
    public async Task TheCallerGoingAwayAfterTheMailCutsNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var pass = await TeamPassAsync(alpha.User, alpha.Team);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Cancel);

        var made = await InviteAsync(
            pass,
            "dee@example.com",
            beforeCommit: async _ =>
            {
                await caller.CancelAsync();
                await Task.Delay(50, Cancel);
            },
            cancel: caller.Token
        );

        var invitation = Assert.IsType<Inviting.Made>(made).Invitation;
        Assert.Equal(1L, await Look<long>("select count(*) from team.invitation where id = @id", ("id", invitation)));
    }

    /// <summary>
    /// Each environment's day of mail (#433, rulings 84 and 98): production's and staging's, and
    /// staging's for any other; the two at every ceiling, a change of address with its notice,
    /// send the mail service's 100 a day.
    /// </summary>
    [Fact]
    public void EachEnvironmentMailsItsDayAndTheTwoTheMailServicesDay()
    {
        Assert.Equal(new MailDay(20, 40, 5, 30), MailDay.Of(Deployment.Production));
        Assert.Equal(new MailDay(5, 10, 2, 6), MailDay.Of(Deployment.Staging));
        Assert.Same(MailDay.Staging, MailDay.Of(Deployment.Staging with { WebOrigin = "http://localhost:8080" }));
        Assert.Equal(
            100,
            new[] { MailDay.Production, MailDay.Staging }.Sum(day => day.RecoveriesAtMost + 2 * day.AddressChanges + day.Invitations)
        );
    }

    /// <summary>
    /// The statement that writes a member's invitation writes none to be the owner, whatever it is
    /// given: a new owner comes by the hand-over alone.
    /// </summary>
    /// <summary>
    /// An address invited again by the owner or an admin under the name its pending invitation's
    /// person has (its mail lost, say) names that person, and the team keeps one person and not
    /// two; under another name a new person is made. An engineer's invitation always makes a new
    /// person: the database cannot say that the person of the invitation replaced never had a
    /// membership (a removal deletes the row), and an engineer may not name a former member.
    /// </summary>
    [Fact]
    public async Task AnAddressInvitedAgainUnderItsNameKeepsItsPersonForTheOwnerAndAdmins()
    {
        await World.DeployAsync(cluster, Cancel);
        var team = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var admin = await World.AddMemberAsync(cluster, team, "Ada Admin", "admin", Cancel);
        var engineer = await World.AddMemberAsync(cluster, team, "Eve Engineer", "engineer", Cancel);
        var owners = await TeamPassAsync(team.User, team.Team);
        var admins = await TeamPassAsync(admin.User, team.Team);
        var engineers = await TeamPassAsync(engineer.User, team.Team);
        Task<long> PeopleNamed(string name) =>
            Look<long>("select count(*) from team.person where team_id = @team and name = @name", ("team", team.Team), ("name", name));

        var first = Assert.IsType<Inviting.Made>(await InviteAsync(owners, "val@example.com"));
        var again = Assert.IsType<Inviting.Made>(await InviteAsync(admins, "val@example.com"));
        Assert.Equal((first.Person, false, 1), (again.Person, again.NewPerson, again.Revoked));
        Assert.Equal(1L, await PeopleNamed("Val Viewer"));

        var renamed = Assert.IsType<Inviting.Made>(await InviteAsync(owners, "val@example.com", name: "Val Viewer-Smith"));
        Assert.Equal((true, 1), (renamed.NewPerson, renamed.Revoked));
        Assert.NotEqual(first.Person, renamed.Person);

        var engineersFirst = Assert.IsType<Inviting.Made>(await InviteAsync(engineers, "vic@example.com", name: "Vic Viewer"));
        var engineersAgain = Assert.IsType<Inviting.Made>(await InviteAsync(engineers, "vic@example.com", name: "Vic Viewer"));
        Assert.Equal((true, 1), (engineersAgain.NewPerson, engineersAgain.Revoked));
        Assert.NotEqual(engineersFirst.Person, engineersAgain.Person);
        Assert.Equal(2L, await PeopleNamed("Vic Viewer"));
    }

    [Fact]
    public async Task TheStatementNeverWritesTheOwnersInvitation()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var written = await database.InTransactionAsync(
            SignInDatabase.Role,
            async transaction =>
            {
                var person = Guid.CreateVersion7();
                await transaction.RunAsync(SignInSql.MakePerson, new NewPerson(alpha.Team, person, "Otto Owner"));
                return await transaction.RunAsync(
                    SignInSql.InviteMember,
                    new MemberInvitation(alpha.Team, Guid.CreateVersion7(), "otto@example.com", "owner", person, alpha.Person, World.MadeUp(), DateTimeOffset.UtcNow.AddDays(7))
                );
            },
            Cancel
        );

        Assert.Equal(0, written);
        Assert.Equal(0L, await Look<long>("select count(*) from team.invitation where email = 'otto@example.com'"));
    }
}
