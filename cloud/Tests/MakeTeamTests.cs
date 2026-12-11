using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Cryptography;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using InfernoCloud.Service;
using InfernoCloud.SignIn;

namespace InfernoCloud.Tests;

/// <summary>
/// make-team (#434 B9), the operator's first command, as its job runs it: the sign-in service's
/// login with a command's one connection, told its environment. What it leaves in the database,
/// the link it writes, and every way it is refused with nothing written.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class MakeTeamTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Address = "ada@example.com";

    /// <summary>The command, as its job runs it, with what it printed.</summary>
    private async Task<(int Code, string Said)> Run(Deployment? deployment, params string[] arguments)
    {
        await using var output = new StringWriter();
        var code = await MakeTeamCommand.RunAsync(
            arguments,
            deployment,
            () => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command),
            output,
            TimeProvider.System,
            Cancel
        );
        return (code, output.ToString().ReplaceLineEndings("\n"));
    }

    /// <summary>How many rows make-team writes there are, in each table it writes.</summary>
    private async Task<string> Rows()
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<string>(
            """
            select format('registry %s, anchors %s, people %s, invitations %s, audit rows %s',
                (select count(*) from operator.team), (select count(*) from team.team), (select count(*) from team.person),
                (select count(*) from team.invitation), (select count(*) from team.audit_outbox))
            """,
            Cancel
        );
    }

    private const string Nothing = "registry 0, anchors 0, people 0, invitations 0, audit rows 0";

    [Fact]
    public async Task InStagingItMakesTheTeamItsOwnerAndTheInvitationAndWritesTheLink()
    {
        await World.DeployAsync(cluster, Cancel);

        var (code, said) = await Run(Deployment.Staging, "Alpha Racing, Inc.", "Ada Owner", "Ada@Example.COM");

        Assert.Equal(0, code);
        Assert.DoesNotContain(Address, said, StringComparison.OrdinalIgnoreCase);
        var lines = said.TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("make-team: made team ", lines[0]);
        const string Before = "make-team: TEMPORARY, until mail: the owner's invitation link: https://auth.staging.inferno.racing/invitation#";
        Assert.StartsWith(Before, lines[1]);

        // The link carries the team and a token of 256 bits; the database has the token's hash,
        // which finds the invitation, and never the token.
        var link = Assert.IsType<InvitationLink>(InvitationLink.FromFragment(lines[1][Before.Length..]));
        Assert.Equal(256, link.Token.Length * 8);
        Assert.Contains($"made team {link.Team} (\"Alpha Racing, Inc.\")", lines[0]);

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            $"Alpha Racing, Inc. active, anchor {link.Team}",
            await look.ScalarAsync<string>(
                "select format('%s %s, anchor %s', o.name, o.status, t.team_id) from operator.team o join team.team t on t.team_id = o.id",
                Cancel
            )
        );
        var person = await look.ScalarAsync<Guid>(
            "select id from team.person where team_id = @team and name = 'Ada Owner' and removed_at is null",
            Cancel,
            ("team", link.Team)
        );
        Assert.Contains($"its owner's person {person} (\"Ada Owner\")", lines[0]);
        Assert.Equal(
            $"{Address} owner {person} pending, 7 days",
            await look.ScalarAsync<string>(
                """
                select format('%s %s %s %s, %s days', email, role, person_id, case when accepted_at is null then 'pending' end,
                    round(extract(epoch from expires_at - created_at) / 86400))
                from team.invitation where team_id = @team and token_hash = @hash
                """,
                Cancel,
                ("team", link.Team),
                ("hash", SHA256.HashData(link.Token))
            )
        );
        Assert.Equal(
            0L,
            await look.ScalarAsync<long>("select count(*) from team.invitation where token_hash = @token", Cancel, ("token", link.Token))
        );

        // The team's audit row for it, the operator's, which names no address.
        var invitation = await look.ScalarAsync<Guid>("select id from team.invitation where team_id = @team", Cancel, ("team", link.Team));
        Assert.Contains($"the owner's invitation {invitation}", lines[0]);
        Assert.Equal(
            $"operator | - | team made | team {link.Team} | owner's person {person}, invited by invitation {invitation}",
            await look.ScalarAsync<string>(
                """
                select concat_ws(' | ', actor_kind, coalesce(actor_id::text, '-'), action, target_kind || ' ' || target_id, detail)
                from team.audit_outbox where team_id = @team
                """,
                Cancel,
                ("team", link.Team)
            )
        );
        Assert.Equal("registry 1, anchors 1, people 1, invitations 1, audit rows 1", await Rows());
    }

#if DEBUG
    /// <summary>
    /// A run at a desk (a Debug build's only) writes the link to its own output, for the sign-in
    /// host on localhost.
    /// </summary>
    [Fact]
    public async Task InALocalRunItWritesTheLinkForTheLocalSignInHost()
    {
        await World.DeployAsync(cluster, Cancel);

        var (code, said) = await Run(Deployment.Local, "Alpha Racing", "Ada Owner", Address);

        Assert.Equal(0, code);
        const string Before = "make-team: TEMPORARY, until mail: the owner's invitation link: http://localhost:8081/invitation#";
        var line = said.TrimEnd('\n').Split('\n')[1];
        Assert.StartsWith(Before, line);
        Assert.NotNull(InvitationLink.FromFragment(line[Before.Length..]));
        Assert.Equal("registry 1, anchors 1, people 1, invitations 1, audit rows 1", await Rows());
    }
#endif

    /// <summary>
    /// Until mail is built the link can go only to staging's job log (or, in a Debug build, a
    /// desk's own output): told production, or told nothing, the command does nothing at all, and
    /// does not open the database.
    /// </summary>
    [Theory]
    [InlineData("production")]
    [InlineData(null)]
    public async Task OutsideStagingItRefusesBeforeAnything(string? environment)
    {
        await World.DeployAsync(cluster, Cancel);
        var deployment = Deployment.From(name => name == Deployment.Variable ? environment : null);
        var opened = false;
        await using var output = new StringWriter();

        var code = await MakeTeamCommand.RunAsync(
            ["Alpha", "Ada Owner", Address],
            deployment,
            () =>
            {
                opened = true;
                return cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command);
            },
            output,
            TimeProvider.System,
            Cancel
        );

        Assert.Equal(1, code);
        Assert.StartsWith("make-team: refused: mail is not built yet (#434, slice 5)", output.ToString());
        Assert.DoesNotContain(Address, output.ToString(), StringComparison.Ordinal);
        Assert.False(opened);
        Assert.Equal(Nothing, await Rows());
    }

    /// <summary>What is refused before the database is asked; the output never holds the address.</summary>
    [Theory]
    [InlineData("", "Ada Owner", Address, "the team's name is empty")]
    [InlineData("   ", "Ada Owner", Address, "the team's name is empty")]
    [InlineData(" Alpha", "Ada Owner", Address, "the team's name begins or ends with a space")]
    [InlineData("Alpha\nBeta", "Ada Owner", Address, "the team's name holds a control character")]
    [InlineData("Alpha", "", Address, "the owner's name is empty")]
    [InlineData("Alpha", "Ada\u0000", Address, "the owner's name holds a control character")]
    [InlineData("Alpha", "Ada Owner", "ada", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "ada@example", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "@example.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "ada@@example.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "ada@exa mple.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "ada@example..com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", " ada@example.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "adé@example.com", "the owner's address is not one")]
    [InlineData("Alpha", "Ada Owner", "Ada Owner <ada@example.com>", "the owner's address is not one")]
    public async Task ArgumentsThatAreNotPlainAreRefusedWithNothingWritten(string team, string owner, string address, string why)
    {
        await World.DeployAsync(cluster, Cancel);

        var (code, said) = await Run(Deployment.Staging, team, owner, address);

        Assert.Equal(1, code);
        Assert.StartsWith($"make-team: refused: {why}", said);
        Assert.EndsWith(". Nothing is made.\n", said);
        Assert.DoesNotContain(address, said, StringComparison.Ordinal);
        Assert.Equal(Nothing, await Rows());
    }

    public static readonly TheoryData<string[]> NotThree = new([], ["Alpha", "Ada Owner"], ["Alpha", "Ada Owner", Address, "more"]);

    [Theory]
    [MemberData(nameof(NotThree))]
    public async Task NotThreeArgumentsIsAUsageAndWritesNothing(string[] arguments)
    {
        await World.DeployAsync(cluster, Cancel);

        var (code, said) = await Run(Deployment.Staging, arguments);

        Assert.Equal((2, "usage: make-team TEAM OWNER-NAME ADDRESS\n"), (code, said));
        Assert.Equal(Nothing, await Rows());
    }

    [Fact]
    public async Task LongNamesAndAddressesAreRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var longest = $"{new string('a', 64)}@{new string('b', 63)}.{new string('c', 63)}.{new string('d', 61)}";
        Assert.Equal(MakeTeamCommand.AddressLength, longest.Length);

        Assert.Equal(1, (await Run(Deployment.Staging, new string('t', MakeTeamCommand.NameLength + 1), "Ada", Address)).Code);
        Assert.Equal(1, (await Run(Deployment.Staging, "Alpha", new string('o', MakeTeamCommand.NameLength + 1), Address)).Code);
        Assert.Equal(1, (await Run(Deployment.Staging, "Alpha", "Ada", $"{new string('a', 65)}@example.com")).Code);
        Assert.Equal(1, (await Run(Deployment.Staging, "Alpha", "Ada", longest + "d")).Code);
        Assert.Equal(Nothing, await Rows());

        Assert.Equal(0, (await Run(Deployment.Staging, new string('t', MakeTeamCommand.NameLength), new string('o', MakeTeamCommand.NameLength), longest)).Code);
    }

    /// <summary>
    /// The address must be free (#434, slice 4): an account has it, or a team has a pending
    /// invitation to it that has not expired, and nothing is made. An accepted invitation, which
    /// keeps no address, and an expired one do not hold it.
    /// </summary>
    [Fact]
    public async Task AnAddressThatAnAccountOrAPendingInvitationHoldsIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var before = await Rows();

        var account = await Run(Deployment.Staging, "Bravo", "Bo Owner", "Owner@Alpha.Example");
        Assert.Equal(1, account.Code);
        Assert.StartsWith("make-team: refused: an account has the owner's address", account.Said);
        Assert.DoesNotContain("owner@alpha.example", account.Said, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, await Rows());

        Assert.Equal(0, (await Run(Deployment.Staging, "Bravo", "Bo Owner", Address)).Code);
        var made = await Rows();
        var invited = await Run(Deployment.Staging, "Charlie", "Cy Owner", "ADA@example.com");
        Assert.Equal(1, invited.Code);
        Assert.StartsWith("make-team: refused: a team has a pending invitation to the owner's address", invited.Said);
        Assert.DoesNotContain(Address, invited.Said, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(made, await Rows());

        // Expired, the invitation holds the address no more.
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync("update team.invitation set expires_at = now() - interval '1 second' where email = @email", Cancel, ("email", Address));
        }

        Assert.Equal(0, (await Run(Deployment.Staging, "Charlie", "Cy Owner", Address)).Code);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "1 pending, 1 expired, 1 accepted",
            await look.ScalarAsync<string>(
                """
                select format('%s pending, %s expired, %s accepted',
                    count(*) filter (where accepted_at is null and expires_at > now() and email = @email),
                    count(*) filter (where accepted_at is null and expires_at <= now() and email = @email),
                    count(*) filter (where accepted_at is not null and email is null and team_id = @alpha))
                from team.invitation
                """,
                Cancel,
                ("email", Address),
                ("alpha", alpha.Team)
            )
        );
    }

    /// <summary>
    /// One transaction: whichever statement fails, nothing of the team is left. Each case takes
    /// away, by hand, the right one statement needs.
    /// </summary>
    [Theory]
    [InlineData("revoke select on team.invitation from signin_role")]
    [InlineData("revoke select on account.user_account from signin_role")]
    [InlineData("revoke insert on operator.team from signin_role")]
    [InlineData("revoke insert on team.team from signin_role")]
    [InlineData("revoke insert on team.person from signin_role")]
    [InlineData("revoke insert on team.invitation from signin_role")]
    [InlineData("revoke insert on team.audit_outbox from signin_role")]
    public async Task WhicheverStatementFailsNothingIsLeft(string planted)
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(planted, Cancel);
        }

        var (code, said) = await Run(Deployment.Staging, "Alpha", "Ada Owner", Address);

        Assert.Equal(1, code);
        Assert.StartsWith("make-team: failed: the database refused (42501 permission denied for table ", said);
        Assert.DoesNotContain(Address, said, StringComparison.Ordinal);
        Assert.Equal(Nothing, await Rows());
    }

    /// <summary>The program starts the command by its name, and is the service without one.</summary>
    [Fact]
    public void TheProgramRunsTheCommandByItsName()
    {
        // The tests' environment names none, so the command refuses before anything.
        Assert.Null(Deployment.FromEnvironment());
        Assert.Equal(2, SignInService.Main(["make-team"]));
        Assert.Equal(1, SignInService.Main(["make-team", "Alpha", "Ada Owner", Address]));
    }

    /// <summary>The role the data layer takes for the sign-in service is the roles script's.</summary>
    [Fact]
    public void TheDataLayerTakesTheSignInServicesRole() => Assert.Equal(Roles.SignIn, SignInDatabase.Role);

    [Fact]
    public void ALinkCarriesItsTeamAndItsTokenAndNothingElseReadsAsOne()
    {
        var link = new InvitationLink(Guid.CreateVersion7(), InvitationLink.NewToken());

        Assert.Matches("^https://auth\\.example\\.test/invitation#[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\\.[A-Za-z0-9_-]{43}$", link.At("https://auth.example.test"));
        var read = Assert.IsType<InvitationLink>(InvitationLink.FromFragment(link.Fragment));
        Assert.Equal((link.Team, Convert.ToHexString(link.Token)), (read.Team, Convert.ToHexString(read.Token)));
        Assert.Equal(SHA256.HashData(link.Token), link.Hash);
        Assert.NotEqual(Convert.ToHexString(link.Token), Convert.ToHexString(InvitationLink.NewToken()));

        var token = link.Fragment[37..];
        foreach (
            var fragment in new[]
            {
                "",
                link.Team.ToString("D"),
                $"{link.Team:N}.{token}",
                $"{link.Team:D}{token}",
                $"{link.Team:D}.{token[..42]}",
                $"{link.Team:D}.{token}A",
                $"{link.Team:D}.{token}=",
                $"{link.Team:D}.{token[..42]}+",
                $"{link.Team:D}.{token[..42]}/",
                $"{link.Team:D}.{token[..42]} ",
            }
        )
        {
            Assert.Null(InvitationLink.FromFragment(fragment));
        }
    }

    /// <summary>
    /// The statements' form (#443 K10.4): a statement is made only from a constant (the analyser
    /// holds the argument; nothing but the one factory makes one), and every statement of the
    /// sign-in service's own file on a team table binds the team to <c>@team</c>, which the
    /// statement check of #434's slice 6 reads from plans.
    /// </summary>
    [Fact]
    public void AStatementIsMadeOnlyFromAConstantAndTheSignInServicesBindTheirTeam()
    {
        var type = typeof(Statement<None, None>);
        Assert.All(type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), constructor => Assert.True(constructor.IsPrivate));
        var factory = Assert.Single(type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        Assert.Equal("Of", factory.Name);
        Assert.NotNull(Assert.Single(factory.GetParameters()).GetCustomAttribute<ConstantExpectedAttribute>());

        var statements = typeof(SignInSql)
            .GetFields(BindingFlags.Static | BindingFlags.NonPublic)
            .Select(field => (field.Name, Text: field.GetValue(null)!.ToString()!))
            .ToList();
        Assert.Contains(statements, statement => statement.Name == nameof(SignInSql.InviteOwner));
        Assert.All(
            statements.Where(statement => statement.Text.Contains(" team.", StringComparison.Ordinal)),
            statement =>
            {
                Assert.Contains("team_id", statement.Text, StringComparison.Ordinal);
                Assert.Contains("@team", statement.Text, StringComparison.Ordinal);
            }
        );
    }
}
