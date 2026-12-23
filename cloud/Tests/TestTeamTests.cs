using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

// Test teams (#976): the flag, which nothing changes once a team is made, and the address rule in each direction,
// by statements sent under the sign-in service's login, which is the one that writes these rows; then what the
// service's own steps refuse before the database would. No command makes a test team yet, so the tests write one.
[Collection(DatabaseCollection.Name)]
public sealed class TestTeamTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    internal const string TestOwner = "owner@inferno.invalid";

    private const string Reason = "The lap times of Sunday's race";

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    /// <summary>A statement under a login's role, the superuser's own where none is given: the rows it wrote, or its refusal.</summary>
    private async Task<string> TryAsync(string? role, string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        await using var connection = await look.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        if (role is not null)
        {
            await connection.RunAsync($"set local role {role}", Cancel);
        }

        try
        {
            var rows = await connection.RunAsync(sql, Cancel, parameters);
            await transaction.CommitAsync(Cancel);
            return $"{rows} written";
        }
        catch (PostgresException refused)
        {
            return refused.SqlState == PostgresErrorCodes.CheckViolation && refused.ConstraintName is null ? "against the rule" : $"{refused.SqlState}: {refused.MessageText}";
        }
    }

    private Task<string> AsSignInAsync(string sql, params (string, object)[] parameters) => TryAsync(Roles.SignIn, sql, parameters);

    /// <summary>A test team, its owner enrolled by the service's own steps from an invitation under the domain.</summary>
    internal static async Task<TeamOf> MakeTestTeamAsync(TestCluster cluster)
    {
        var (team, person, invitation, link, credential) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), World.MadeUp(), RandomNumberGenerator.GetBytes(16));
        await World.AsSignInAsync(
            cluster,
            connection =>
                connection.RunAsync(
                    """
                    insert into operator.team (id, name, is_test) values (@team, 'tango', true);
                    insert into team.team (team_id) values (@team);
                    insert into team.person (team_id, id, name) values (@team, @person, 'Owner of tango');
                    insert into team.invitation (team_id, id, email, role, person_id, token_hash, expires_at)
                    values (@team, @invitation, @email, 'owner', @person, @link, now() + interval '7 days');
                    """,
                    Cancel,
                    ("team", team),
                    ("person", person),
                    ("invitation", invitation),
                    ("email", TestOwner),
                    ("link", link)
                ),
            Cancel
        );
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        var key = new InvitationKey(team, link);
        var opened = Assert.IsType<InvitationOpening.Opened>(
            await signIn.OpenInvitationAsync(
                key,
                DateTimeOffset.UtcNow.AddMinutes(5),
                (registrant, _) => Task.FromResult(new RegistrationCeremony("{}", registrant.Account.ToString("D"))),
                World.NoSignIn,
                Cancel
            )
        );
        var enrolled = Assert.IsType<InvitationAcceptance.Accepted>(
            await signIn.AcceptInvitationAsync(
                key,
                opened.Ceremony,
                World.Adult,
                World.Today,
                (state, _) => Task.FromResult<VerifiedPasskey?>(World.NewPasskey(Guid.Parse(state), credential)),
                World.NoAssertion,
                new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                Cancel
            )
        );
        return new TeamOf(team, enrolled.Account, person, enrolled.Membership, Guid.Empty, [], invitation, credential);
    }

    private async Task<(TeamOf Alpha, TeamOf Tango)> BothAsync()
    {
        await World.DeployAsync(cluster, Cancel);
        return (await World.MakeTeamAsync(cluster, "alpha", Cancel), await MakeTestTeamAsync(cluster));
    }

    private async Task<Guid> AccountAsync(string address)
    {
        var user = Guid.CreateVersion7();
        Assert.Equal(
            "1 written",
            await AsSignInAsync("insert into account.user_account (id, email, email_verified_at) values (@user, @address, now())", ("user", user), ("address", address))
        );
        return user;
    }

    [Fact]
    public async Task WhetherATeamIsATestTeamNeverChanges()
    {
        var (alpha, tango) = await BothAsync();
        foreach (var team in new[] { alpha.Team, tango.Team })
        {
            foreach (var role in new[] { null, Roles.Migrator })
            {
                Assert.Equal(
                    $"42501: team {team}: whether a team is a test team never changes",
                    await TryAsync(role, "update operator.team set is_test = not is_test where id = @team", ("team", team))
                );
            }

            Assert.Equal("42501: permission denied for table team", await AsSignInAsync("update operator.team set is_test = not is_test where id = @team", ("team", team)));
        }

        Assert.Equal("alpha false, tango true", await Look<string>("select string_agg(name || ' ' || is_test, ', ' order by name) from operator.team"));
    }

    [Theory]
    [InlineData("new@inferno.invalid", true)]
    [InlineData("new@example.com", false)]
    [InlineData("new@sub.inferno.invalid", false)]
    [InlineData("new@notinferno.invalid", false)]
    public async Task ATestTeamInvitesUnderTheDomainAloneAndNoOtherTeamDoes(string address, bool isTest)
    {
        var (alpha, tango) = await BothAsync();
        foreach (var (team, own, allowed) in new[] { (alpha, "own@example.com", !isTest), (tango, "own@inferno.invalid", isTest) })
        {
            var expected = allowed ? "1 written" : "against the rule";
            const string Invite = """
                insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
                values (@team, @id, @address, 'viewer', @person, @person, @hash, now() + interval '7 days')
                """;
            Assert.Equal(
                expected,
                await AsSignInAsync(Invite, ("team", team.Team), ("id", Guid.CreateVersion7()), ("address", address), ("person", team.Person), ("hash", World.MadeUp()))
            );

            var pending = Guid.CreateVersion7();
            Assert.Equal(
                "1 written",
                await AsSignInAsync(Invite, ("team", team.Team), ("id", pending), ("address", own), ("person", team.Person), ("hash", World.MadeUp()))
            );
            Assert.Equal(expected, await AsSignInAsync("update team.invitation set email = @address where id = @id", ("address", address), ("id", pending)));
        }
    }

    [Theory]
    [InlineData("viewer@inferno.invalid", null, false, true)]
    [InlineData("viewer@inferno.invalid", Reason, false, true)]
    [InlineData("viewer@example.com", null, true, false)]
    [InlineData("viewer@example.com", Reason, true, false)]
    public async Task ATestAccountJoinsATestTeamAloneAndNoOtherAccountJoinsOneNotEvenAsSupport(string address, string? reason, bool joinsAlpha, bool joinsTango)
    {
        var (alpha, tango) = await BothAsync();
        var user = await AccountAsync(address);
        foreach (var (team, joins) in new[] { (alpha.Team, joinsAlpha), (tango.Team, joinsTango) })
        {
            foreach (var byOperator in reason is null ? new[] { false } : [false, true])
            {
                var person = Guid.CreateVersion7();
                Assert.Equal("1 written", await AsSignInAsync("insert into team.person (team_id, id, name) values (@team, @person, 'Viewer')", ("team", team), ("person", person)));
                Assert.Equal(
                    joins ? "1 written" : "against the rule",
                    await AsSignInAsync(
                        """
                        insert into team.membership (team_id, person_id, user_id, role, support_reason, by_operator, ends_at)
                        values (@team, @person, @user, 'viewer', @reason, @glass, case when @support then now() + interval '1 hour' end)
                        """,
                        ("team", team),
                        ("person", person),
                        ("user", user),
                        ("reason", (object?)reason ?? DBNull.Value),
                        ("glass", byOperator),
                        ("support", reason is not null)
                    )
                );
                await TryAsync(null, "delete from team.membership where user_id = @user", ("user", user));
            }
        }
    }

    [Fact]
    public async Task AMembershipIsNotMovedAgainstTheRuleByHandNorMadeForAnAccountThatIsNotThere()
    {
        var (alpha, tango) = await BothAsync();
        var real = await AccountAsync("sam@example.com");
        var test = await AccountAsync("sam@inferno.invalid");
        const string Move = "update team.membership set user_id = @user where id = @id";
        Assert.Equal("against the rule", await TryAsync(null, Move, ("user", test), ("id", alpha.Membership)));
        Assert.Equal("against the rule", await TryAsync(null, Move, ("user", real), ("id", tango.Membership)));
        Assert.Equal("against the rule", await TryAsync(null, Move, ("user", Guid.CreateVersion7()), ("id", alpha.Membership)));
    }

    [Fact]
    public async Task AnAccountsAddressNeverMovesIntoOrOutOfTheDomain()
    {
        var (alpha, tango) = await BothAsync();
        const string Change = "update account.user_account set email = @address where id = @user";
        Assert.Equal("against the rule", await AsSignInAsync(Change, ("address", "ada@inferno.invalid"), ("user", alpha.User)));
        Assert.Equal("against the rule", await AsSignInAsync(Change, ("address", "ada@example.com"), ("user", tango.User)));
        Assert.Equal("1 written", await AsSignInAsync(Change, ("address", "ada@example.com"), ("user", alpha.User)));
        Assert.Equal("1 written", await AsSignInAsync(Change, ("address", "ada@inferno.invalid"), ("user", tango.User)));
    }

    // The service's steps, which refuse first: an ask across the domain is answered as one for an address that
    // cannot be had, and one within it is made and confirmed.
    [Fact]
    public async Task AChangeOfAddressAcrossTheDomainIsAskedForInVain()
    {
        var (alpha, tango) = await BothAsync();
        foreach (var (team, across, within) in new[] { (alpha, "ada@inferno.invalid", "ada@example.com"), (tango, "ada@example.org", "ada@inferno.invalid") })
        {
            var pass = await World.AccountPassAsync(cluster, team.User, team.Credential, Cancel);
            Assert.IsType<AddressAsking.Unavailable>((await World.AskAddressChangeAsync(cluster, pass, across, Cancel)).Asking);
            await World.ChangeAddressAsync(cluster, team, within, Cancel);
            Assert.Equal(within, await Look<string>("select email from account.user_account where id = @user", ("user", team.User)));
        }
    }

    [Fact]
    public async Task AMemberIsInvitedOnTheTeamsOwnSideOfTheDomain()
    {
        var (alpha, tango) = await BothAsync();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var signIn = new SignInDatabase(database);
        foreach (var (team, across, within) in new[] { (alpha, "val@inferno.invalid", "val@example.com"), (tango, "val@example.com", "val@inferno.invalid") })
        {
            var pass = await SupportGrantTests.PassAsync(cluster, team.User, team.Team, Cancel);
            var now = DateTimeOffset.UtcNow;
            Task<SignInStep<Inviting>> InviteAsync(string address) =>
                signIn.InviteMemberAsync(
                    new MemberToInvite(
                        pass,
                        "viewer",
                        address,
                        "Val Viewer",
                        null,
                        World.MadeUp(),
                        now + MakeTeamCommand.InvitationLifetime,
                        Asks.DayOf(now),
                        now - Invitations.Window,
                        100,
                        100,
                        100
                    ),
                    _ => Task.FromResult<string?>(null),
                    Cancel
                );

            Assert.Equal(
                "a test team invites addresses under inferno.invalid alone, and no other team invites one",
                Assert.IsType<SignInStep<Inviting>.Refused>(await InviteAsync(across)).Why
            );
            Assert.IsType<Inviting.Made>(Assert.IsType<SignInStep<Inviting>.Done>(await InviteAsync(within)).Made);
        }
    }

    // A test account on the support list, which no command puts there, is let into no real team: the database
    // refuses it. A real support person is let into no test team: the steps refuse it first.
    [Fact]
    public async Task NeitherAGrantNorABreakGlassLetsSupportAcrossTheDomain()
    {
        var (alpha, tango) = await BothAsync();
        var sam = await SupportGrantTests.ListedAsync(cluster, "Sam", Cancel);
        var (test, listed) = (await AccountAsync("sam@inferno.invalid"), Guid.CreateVersion7());
        Assert.Equal(
            "1 written",
            await AsSignInAsync("insert into operator.support_person (id, user_id, name) values (@id, @user, 'Test')", ("id", listed), ("user", test))
        );
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        Task<SignInStep<BreakGlassOpened>> OpenAsync(Guid team, Guid person) =>
            new SignInDatabase(database).OpenBreakGlassAsync(team, person, Reason, 1, Asks.DayOf(DateTimeOffset.UtcNow), 100, _ => Task.CompletedTask, Cancel);

        var alphas = await SupportGrantTests.PassAsync(cluster, alpha.User, alpha.Team, Cancel);
        const string Rule = "an account under inferno.invalid joins a test team alone, and no other account joins one";
        Assert.Contains(Rule, (await Assert.ThrowsAsync<DatabaseException>(() => SupportGrantTests.GrantAsync(cluster, alphas, listed, Cancel))).Message);
        Assert.Contains(Rule, (await Assert.ThrowsAsync<DatabaseException>(() => OpenAsync(alpha.Team, listed))).Message);

        var tangos = await SupportGrantTests.PassAsync(cluster, tango.User, tango.Team, Cancel);
        const string Why = "the team is a test team, which lets no support person in";
        Assert.Equal(Why, Assert.IsType<SignInStep<SupportGranted>.Refused>(await SupportGrantTests.GrantAsync(cluster, tangos, sam.Id, Cancel)).Why);
        Assert.Equal(Why, Assert.IsType<SignInStep<BreakGlassOpened>.Refused>(await OpenAsync(tango.Team, sam.Id)).Why);

        Assert.Equal(2L, await Look<long>("select count(*) from team.membership"));
    }
}
