using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The statement check (#443 K10.4) on a database migrated from empty by the real <c>migrate</c>:
/// every statement of the build passes it, and statements planted to break each rule are refused,
/// each for its own reason, while the safe shapes pass.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class StatementCheckTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>
    /// A statement of the build that the check refuses, named here with why, so that the suite
    /// passes and the list is seen: the finding as the check words it. Empty: every landed
    /// statement passes.
    /// </summary>
    private static readonly string[] Excepted = [];

    /// <summary>
    /// Every statement of the build, found in the compiled code of every assembly of ours the build
    /// manifests name, planned as the tables' owner and read node by node.
    /// </summary>
    [Fact]
    public async Task EveryStatementOfTheBuildPassesTheCheck()
    {
        var (statements, made) = StatementScan.OfTheBuild();
        Assert.Empty(made);

        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.AsSuperuser();
        var clock = Stopwatch.StartNew();
        var findings = await StatementCheck.RunAsync(database, statements, Cancel);
        TestContext.Current.TestOutputHelper?.WriteLine($"{statements.Count} statements checked in {clock.ElapsedMilliseconds} ms.");

        Assert.True(
            findings.Select(finding => finding.ToString()).Order(StringComparer.Ordinal).SequenceEqual(Excepted.Order(StringComparer.Ordinal)),
            StatementCheck.Describe(findings)
        );
    }

    /// <summary>
    /// The scan finds every statement held in a static field of our assemblies, read from the
    /// compiled code (it also finds those made anywhere else, <see cref="WaysRoundTheScanAreFoundOrRefused"/>),
    /// and marks exactly those written in the file that crosses teams.
    /// </summary>
    [Fact]
    public void TheScanFindsEveryStatementOurAssembliesDeclare()
    {
        var (statements, _) = StatementScan.OfTheBuild();
        var scanned = statements.Select(found => (found.Name, found.Text)).ToHashSet();
        var declared = StatementScan
            .OursByTheManifests()
            .Select(name => System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(name)))
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.ContainsGenericParameters)
            .SelectMany(type => type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(field =>
                field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition() is var kind && (kind == typeof(Statement<,>) || kind == typeof(MembershipWrite<>))
            )
            .Select(field => ($"{field.DeclaringType!.Name}.{field.Name}", field.GetValue(null)!.ToString()!))
            .ToList();

        Assert.Contains(("SignInSql.InviteOwner", SignInSql.InviteOwner.ToString()), declared);
        Assert.Contains(("SignInSql.MakeMembership", SignInSql.MakeMembership.ToString()), declared);
        Assert.All(declared, field => Assert.Contains(field, scanned));

        var across = Path.Combine("Data", StatementScan.AcrossTeamsFile);
        Assert.All(statements, found => Assert.Equal(found.File == across, found.CrossesTeams));
        Assert.Contains($"{nameof(SignInAcrossTeamsSql)}.{nameof(SignInAcrossTeamsSql.PendingInvitationOfAddress)}", statements.Where(found => found.CrossesTeams).Select(found => found.Name));
        Assert.Contains($"{nameof(SignInAcrossTeamsSql)}.{nameof(SignInAcrossTeamsSql.TeamsOfAccount)}", statements.Where(found => found.CrossesTeams).Select(found => found.Name));
        Assert.Contains(statements, found => found.File == Path.Combine("Data", "SignInSql.cs") && !found.CrossesTeams);
    }

    /// <summary>
    /// Which assemblies are ours is the build manifests', and the tests are not among them: the
    /// statements the tests make to test with (<c>WebApiTests</c> calls the guard in one) are in the
    /// tests' assembly, where a scan of it finds them, and the build's scan never does.
    /// </summary>
    [Fact]
    public void TheAssembliesScannedAreThoseTheBuildManifestsName()
    {
        var ours = StatementScan.OursByTheManifests();

        Assert.Superset(
            new HashSet<string>(["InfernoCloud.Data", "InfernoCloud.Schema", "InfernoCloud.Server", "InfernoCloud.Service", "InfernoCloud.SignIn"]),
            ours.ToHashSet()
        );
        Assert.DoesNotContain("InfernoCloud.Tests", ours);
        Assert.DoesNotContain("Npgsql", ours);

        var tests = Path.Combine("Tests", "WebApiTests.cs");
        Assert.Contains(StatementScan.Scan(typeof(StatementCheckTests).Assembly).Statements, found => found.File == tests && found.Text.Contains("guard.", StringComparison.Ordinal));
        Assert.All(StatementScan.OfTheBuild().Statements, found => Assert.False(found.File.StartsWith("Tests", StringComparison.Ordinal), found.ToString()));
    }

    /// <summary>
    /// Raw text leaves the data layer only by its named doors: the way in's two texts, sent by
    /// <see cref="TeamDatabase"/> alone, the roles a transaction takes, and the three literals the
    /// data layer hands the driver itself (its answer to <c>/health</c>, a transaction's first line,
    /// and the actor a transaction names, #433 ruling 90). The list is held exactly, so that a new
    /// door, or a new text through one, is a line here, seen in review.
    /// </summary>
    [Fact]
    public void RawTextLeavesTheDataLayerOnlyByItsNamedDoors()
    {
        var (doors, findings) = StatementScan.DoorsOfTheBuild();

        Assert.Empty(findings);
        Assert.Equal(
            [
                "driver | MainDatabase | select 1",
                "driver | MainDatabase | set transaction read write; set local role {role}",
                "driver | Transaction | select set_config('audit.actor_kind', @kind, true), set_config('audit.actor_id', @id, true)",
                "driver | Transaction | select set_config('lock_timeout', @most, true)",
                "role | MasterDatabase | master_role",
                "role | SignInDatabase | signin_role",
                "role | SystemDatabase | system_role",
                "role | TeamDatabase | team_role",
                "way in | SystemDatabase | select guard.operator_forget() as deleted",
                "way in | SystemDatabase | select guard.support_forget() as deleted",
                "way in | TeamDatabase | select guard.team_id() as team_id, guard.team_name() as team_name",
                "way in | TeamDatabase | select person_id, role, scoped, fresh from guard.enter(@Hash)",
            ],
            doors.Select(door => door.ToString())
        );
    }

    /// <summary>
    /// Ways round the doors, planted in the tests' own assembly with <see cref="PlantedWayIn"/>
    /// standing for the way in's one class: each is refused for its own reason, and a literal
    /// through a door is listed.
    /// </summary>
    [Fact]
    public void WaysRoundTheDoorsAreRefused()
    {
        var (doors, findings) = StatementScan.Doors(typeof(PlantedWayIn).Assembly, typeof(PlantedWayIn));
        IEnumerable<string> Of(string caller, string method) => findings.Where(finding => finding.StartsWith($"{caller} (", StringComparison.Ordinal) && finding.Contains(method, StringComparison.Ordinal));

        Assert.Contains(new Door(StatementScan.WayIn, nameof(PlantedWayIn), "select 1 as planted"), doors);
        Assert.Empty(Of(nameof(PlantedWayIn), $".{nameof(PlantedWayIn.Literal)} at"));
        Assert.Contains("hands the way in (Transaction.WayInAsync) text that is not a literal at the call", Assert.Single(Of(nameof(PlantedWayIn), $".{nameof(PlantedWayIn.NotALiteral)} at")));
        Assert.Contains("takes the way in (Transaction.WayInAsync) as a delegate", Assert.Single(Of(nameof(PlantedWayIn), $".{nameof(PlantedWayIn.Delegate)} at")));
        Assert.Contains("hands the way in (Transaction.WayInAsync) text that is not a literal at the call", Assert.Single(Of(nameof(PlantedWayIn), "g__Send|")));

        Assert.Contains("calls the way in (Transaction.WayInAsync), which only PlantedWayIn may call", Assert.Single(Of(nameof(SecondCaller), nameof(SecondCaller.Enter))));
        Assert.Contains(new Door(StatementScan.WayIn, nameof(SecondCaller), "select 1 as second"), doors);
        Assert.Contains(
            StatementScan.Doors(typeof(PlantedWayIn).Assembly, typeof(TeamDatabase)).Findings,
            finding => finding.StartsWith($"{nameof(PlantedWayIn)} (", StringComparison.Ordinal) && finding.Contains("which only TeamDatabase may call", StringComparison.Ordinal)
        );

        Assert.Contains("a role that is not a literal at the call", Assert.Single(Of(nameof(PlantedRoles), nameof(PlantedRoles.NotALiteral))));
        Assert.Contains("takes MainDatabase.InTransactionAsync as a delegate", Assert.Single(Of(nameof(PlantedRoles), nameof(PlantedRoles.Delegate))));
        Assert.Contains(new Door(StatementScan.RoleTaken, nameof(PlantedRoles), "planted_role"), doors);

        Assert.Contains(new Door(StatementScan.Driver, nameof(PlantedDriver), "select 2 as planted"), doors);
        Assert.Contains("hands NpgsqlCommand..ctor text that is not a literal at the call", Assert.Single(Of(nameof(PlantedDriver), $".{nameof(PlantedDriver.NotALiteral)} at")));
        Assert.Contains("hands DbCommand.set_CommandText text that is not a literal at the call", Assert.Single(Of(nameof(PlantedDriver), $".{nameof(PlantedDriver.Set)} at")));
        Assert.Contains("hands NpgsqlDataSource.CreateCommand text that is not a literal at the call", Assert.Single(Of(nameof(PlantedDriver), $".{nameof(PlantedDriver.Built)} at")));
        Assert.Contains("takes NpgsqlDataSource.CreateCommand as a delegate", Assert.Single(Of(nameof(PlantedDriver), $".{nameof(PlantedDriver.Delegate)} at")));
    }

    /// <summary>
    /// Ways round the scan, planted in the tests' own assembly (<see cref="WaysRound"/>): a statement
    /// made in a method, a lambda, an async method or a local function is found all the same; one made
    /// through a delegate to the factory, whose text cannot be read, and one whose records are a type
    /// parameter are refused; and a class of the cross-team file's name outside the data layer is not
    /// spared.
    /// </summary>
    [Fact]
    public void WaysRoundTheScanAreFoundOrRefused()
    {
        var (statements, findings) = StatementScan.Scan(typeof(WaysRound).Assembly);

        foreach (var text in new[] { WaysRound.InMethod, WaysRound.InLambda, WaysRound.InAsync, WaysRound.InLocalFunction })
        {
            var found = Assert.Single(statements, found => found.Text == text);
            Assert.Equal(typeof(Planted), found.Arguments);
            Assert.Equal(Path.Combine("Tests", "StatementCheckTests.cs"), found.File);
        }

        Assert.Equal("WaysRound.Field", Assert.Single(statements, found => found.Text == WaysRound.FieldText).Name);
        Assert.Contains(findings, finding => finding.StartsWith("WaysRound.ThroughADelegate", StringComparison.Ordinal) && finding.EndsWith("its text cannot be read", StringComparison.Ordinal));
        Assert.Contains(findings, finding => finding.StartsWith("WaysRound.Generic", StringComparison.Ordinal) && finding.EndsWith("cannot be typed", StringComparison.Ordinal));
        Assert.False(Assert.Single(statements, found => found.Text == Elsewhere.SignInAcrossTeamsSql.Text).CrossesTeams);
    }

    /// <summary>Escapes: each statement is refused, and for its own reason.</summary>
    [Fact]
    public async Task EveryPlantedEscapeIsRefusedForItsOwnReason()
    {
        await World.DeployAsync(cluster, Cancel);
        await AssertRules(Escapes);
    }

    /// <summary>The shapes a statement is written in that bind their team: none is refused.</summary>
    [Fact]
    public async Task TheSafeShapesPass()
    {
        await World.DeployAsync(cluster, Cancel);
        await AssertRules(Safe.Select(text => (text, Array.Empty<StatementRule>())));
    }

    /// <summary>
    /// The three safe shapes #443 K10.4 refuses on purpose, each with its own finding, which says so
    /// and says what to write instead.
    /// </summary>
    [Fact]
    public async Task TheThreeShapesRefusedOnPurposeAreRefusedSayingSo()
    {
        await World.DeployAsync(cluster, Cancel);
        string[] texts =
        [
            """
            select m.role, (select count(*) from team.person n where n.team_id = m.team_id) as people
            from team.membership m where m.team_id = @team
            """,
            "insert into team.person (team_id, id, name) values (@team, @Id, @Name), (@team, @Other, @Name)",
            """
            insert into team.person (team_id, id, name)
            select @team, p.id, p.name from team.person p where p.team_id = @team order by p.name limit 1
            """,
        ];
        var statements = texts.Select((text, index) => new FoundStatement($"refused {index}", Here, text, typeof(Planted), null)).ToList();
        var findings = await CheckAsync(statements);

        var found = statements.Select(statement => Assert.Single(findings[statement])).ToList();
        Assert.Equal([StatementRule.Correlated, StatementRule.MultiRowValues, StatementRule.InsertSubquery], found.Select(finding => finding.Rule));
        Assert.All(found, finding => Assert.Contains("which the check refuses on purpose (#443 K10.4)", finding.What));
        Assert.Contains(" on team.person n, in SubPlan 1: its team_id is matched to m.team_id", found[0].What);
    }

    /// <summary>
    /// The file of statements that cross teams by design: its statements are spared the reading rule
    /// (a node that reads a team table unbound) and nothing else, and one that does not need to cross
    /// is refused.
    /// </summary>
    [Fact]
    public async Task TheCrossTeamFileIsSparedTheTeamBindingAndNothingElse()
    {
        await World.DeployAsync(cluster, Cancel);
        await AssertRules(
            [
                ("select count(*) from team.invitation where email = @Name and expires_at > now()", []),
                ("select m.role from team.membership m join team.person p on p.team_id = m.team_id and p.id = m.person_id where m.user_id = @Id", []),
                ("select name from team.person where team_id = @team", [StatementRule.NeedlessCrossing]),
                ("select id from account.user_account where email = @Name", [StatementRule.NeedlessCrossing]),
                ("select count(*) from team.invitation where email = @Name and random() < 1", [StatementRule.Function]),
                ("merge into team.person p using (select @Id as i) s on p.id = s.i when matched then delete", [StatementRule.Merge]),
                ("update team.person set team_id = @Other where id = @Id", [StatementRule.TeamWritten]),
                ("select count(*) from team.invitation where email = @Name; select 1", [StatementRule.OneStatement]),
                ("insert into team.person (team_id, id, name) values (@Other, @Id, @Name)", [StatementRule.Insert, StatementRule.NeedlessCrossing]),
                (
                    "insert into team.person (team_id, id, name) select p.team_id, @Id, p.name from team.person p where p.id = @Other",
                    [StatementRule.Insert]
                ),
            ],
            crosses: true
        );
    }

    /// <summary>
    /// A statement that writes a membership is a <see cref="MembershipWrite{TArguments}"/>, which
    /// only a transaction that has named who acts sends (#433, ruling 90), and only such a statement
    /// is one: a plain statement that inserts, updates or deletes a membership, from a common table
    /// expression too, is refused, and so is a membership's statement that writes none. The scan
    /// tells a statement made one from the expression that makes it, and the build has one.
    /// </summary>
    [Fact]
    public async Task AStatementThatWritesAMembershipIsAMembershipWriteAndNoOtherIs()
    {
        await World.DeployAsync(cluster, Cancel);
        const string insert = "insert into team.membership (team_id, id, person_id, user_id, role) values (@team, @Id, @Other, @TeamId, @Name)";
        const string update = "update team.membership set role = @Name where team_id = @team and id = @Id";
        (string Text, bool Membership, StatementRule[] Rules)[] planted =
        [
            (insert, false, [StatementRule.MembershipWrite]),
            (update, false, [StatementRule.MembershipWrite]),
            ("delete from team.membership where team_id = @team and id = @Id", false, [StatementRule.MembershipWrite]),
            ("with d as (delete from team.membership where team_id = @team and id = @Id returning id) select count(*) from d", false, [StatementRule.MembershipWrite]),
            (insert + " on conflict (team_id, id) do update set role = excluded.role", false, [StatementRule.MembershipWrite]),
            (insert, true, []),
            (update, true, []),
            ("update team.person set name = @Name where team_id = @team and id = @Id", true, [StatementRule.MembershipWrite]),
            ("select role from team.membership where team_id = @team and id = @Id", true, [StatementRule.MembershipWrite]),
        ];

        await AssertRules(
            planted.Select(
                (each, index) =>
                    (new FoundStatement($"planted {index}", Here, each.Text, typeof(Planted), null, IsMembershipWrite: each.Membership), each.Rules)
            )
        );

        var (statements, _) = StatementScan.Scan(typeof(WaysRound).Assembly);
        var made = Assert.Single(statements, found => found.Text == WaysRound.MembershipText);
        Assert.Equal(($"{nameof(WaysRound)}.{nameof(WaysRound.Membership)}", true), (made.Name, made.IsMembershipWrite));
        Assert.False(Assert.Single(statements, found => found.Text == WaysRound.FieldText).IsMembershipWrite);
        Assert.Equal(
            [
                $"{nameof(SignInAcrossTeamsSql)}.{nameof(SignInAcrossTeamsSql.DeleteMembershipsOfAccount)}",
                $"{nameof(SignInSql)}.{nameof(SignInSql.ChangeRole)}",
                $"{nameof(SignInSql)}.{nameof(SignInSql.DeleteEndedSupportMembership)}",
                $"{nameof(SignInSql)}.{nameof(SignInSql.DemoteOwner)}",
                $"{nameof(SignInSql)}.{nameof(SignInSql.EndOperatorMembership)}",
                $"{nameof(SignInSql)}.{nameof(SignInSql.EndSupportMembership)}",
                $"{nameof(SignInSql)}.{nameof(SignInSql.InsertOperatorMembership)}",
                $"{nameof(SignInSql)}.{nameof(SignInSql.InsertSupportMembership)}",
                $"{nameof(SignInSql)}.{nameof(SignInSql.MakeMembership)}",
                $"{nameof(SignInSql)}.{nameof(SignInSql.PromoteToOwner)}",
                $"{nameof(SignInSql)}.{nameof(SignInSql.RemoveMembership)}",
            ],
            StatementScan.OfTheBuild().Statements.Where(found => found.IsMembershipWrite).Select(found => found.Name).Order()
        );
    }

    /// <summary>
    /// A function of ours, planted by hand and owned by the tables' owner, is refused wherever it is
    /// called, though it says it is immutable: one that hides a read, one the planner would inline,
    /// one in FROM, one behind an operator of ours.
    /// </summary>
    [Fact]
    public async Task AFunctionOfOursIsRefusedWhereverItIsCalled()
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var superuser = cluster.AsSuperuser())
        {
            await superuser.RunAsync(
                $"""
                create function team.peek() returns bigint language sql immutable as 'select count(*) from team.person';
                create function team.same(x uuid) returns uuid language sql immutable as 'select x';
                create function team.people() returns setof team.person language sql stable as 'select * from team.person';
                create function team.same_team(a uuid, b uuid) returns boolean language sql immutable as 'select a = b';
                create operator team.=== (function = team.same_team, leftarg = uuid, rightarg = uuid);
                alter function team.same_team(uuid, uuid) owner to {Roles.Migrator};
                alter function team.peek() owner to {Roles.Migrator};
                alter function team.same(uuid) owner to {Roles.Migrator};
                alter function team.people() owner to {Roles.Migrator};
                """,
                Cancel
            );
        }

        await AssertRules(
            [
                ("select team.peek() as n", [StatementRule.Function]),
                ("select name from team.person where team_id = team.same(@team)", [StatementRule.Function]),
                ("select p.name from team.people() p where p.team_id = @team", [StatementRule.Function]),
                ("select name from team.person where team_id operator(team.===) @team", [StatementRule.Function]),
            ]
        );
    }

    /// <summary>
    /// An <c>ON CONFLICT</c> on a team table whose target leaves out <c>team_id</c>: the catalog test
    /// refuses such a key, so one is planted by hand for the rule to be seen holding alone.
    /// </summary>
    [Fact]
    public async Task AnOnConflictTargetWithoutTheTeamIsRefused()
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var superuser = cluster.AsSuperuser())
        {
            await superuser.RunAsync("create unique index person_id_alone on team.person (id)", Cancel);
        }

        await AssertRules(
            [
                ("insert into team.person (team_id, id, name) values (@team, @Id, @Name) on conflict (id) do nothing", [StatementRule.Conflict]),
                ("insert into team.person (team_id, id, name) values (@team, @Id, @Name) on conflict do nothing", [StatementRule.Conflict]),
                ("insert into team.person (team_id, id, name) values (@team, @Id, @Name) on conflict on constraint person_pkey do nothing", []),
                (
                    "insert into team.person (team_id, id, name) values (@team, @Id, @Name) on conflict (team_id, id) do update set name = excluded.name",
                    []
                ),
            ]
        );
    }

    /// <summary>
    /// A statement's columns and its row record, by the data layer's rule; and a statement's
    /// arguments, which the check types as the driver sends them.
    /// </summary>
    [Fact]
    public async Task ColumnsAndArgumentsAreHeldToTheirRecords()
    {
        await World.DeployAsync(cluster, Cancel);
        var statements = new (string Text, Type Arguments, Type Row, StatementRule[] Rules)[]
        {
            ("select exists (select from team.person where team_id = @team) as is_taken", typeof(Planted), typeof(Taken), []),
            ("select true as \"IS_TAKEN\"", typeof(None), typeof(Taken), []),
            ("select true as taken", typeof(None), typeof(Taken), [StatementRule.Row]),
            ("select o.id, o.name from operator.team o where o.id = @Id", typeof(Planted), typeof(NameThenId), [StatementRule.Row]),
            ("select now() as at", typeof(None), typeof(Moment), [StatementRule.Row]),
            ("select 1 as one", typeof(None), typeof(None), [StatementRule.Row]),
            ("delete from team.person where team_id = @team and id = @Id", typeof(Planted), typeof(Taken), [StatementRule.Row]),
            ("select true as is_taken", typeof(None), typeof(Loose), [StatementRule.Row]),
            ("select name from team.person where team_id = @team and name = @Amount::text", typeof(WithAnAmount), typeof(None), [StatementRule.Argument]),
            ("select name from team.person where team_id = @team", typeof(Twins), typeof(None), [StatementRule.Argument]),
            ("select 1 as one from team.person where team_id = @team", typeof(TeamAsText), typeof(None), [StatementRule.Prepared]),
            // A record that names no team: the request's transaction adds @team beside it.
            ("select p.name from team.person p where p.team_id = @team and p.id = @Person", typeof(PersonAt), typeof(Named), []),
            ("select p.name from team.person p where p.id = @Person", typeof(PersonAt), typeof(Named), [StatementRule.Read]),
        }
            .Select((statement, index) => (new FoundStatement($"row {index}", Here, statement.Text, statement.Arguments, statement.Row), statement.Rules));

        await AssertRules(statements);
    }

    /// <summary>
    /// The check and the reads hold row records to one rule: what the check accepts reads through
    /// the real library, and what it refuses throws there. Read on a real row, through the data
    /// layer's own transaction.
    /// </summary>
    [Fact]
    public async Task TheCheckAndTheLibraryReadColumnsByOneRule()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.Service(TestCluster.Logins.Migrator, ConnectionBudget.Step);

        Assert.NotNull(Transaction.RowConstructor(typeof(Taken), ["is_taken"], [typeof(bool)]));
        Assert.True(await database.InTransactionAsync(Roles.Migrator, async transaction => (await transaction.ReadOneAsync(Reads.Underscored, None.Value)).IsTaken, Cancel));

        Assert.Null(Transaction.RowConstructor(typeof(Taken), ["taken"], [typeof(bool)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => database.InTransactionAsync(Roles.Migrator, transaction => transaction.ReadOneAsync(Reads.Misnamed, None.Value), Cancel));

        Assert.Null(Transaction.RowConstructor(typeof(NameThenId), ["id", "name"], [typeof(Guid), typeof(string)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => database.InTransactionAsync(Roles.Migrator, transaction => transaction.ReadOneAsync(Reads.OutOfOrder, None.Value), Cancel));
    }

    /// <summary>
    /// The types the check plans an argument with are those the driver sends: each type of
    /// <see cref="StatementCheck.SentAs"/>, sent through the data layer's own transaction, is the
    /// type the server receives.
    /// </summary>
    [Fact]
    public async Task ArgumentsArePlannedWithTheTypesTheDriverSends()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.Service(TestCluster.Logins.Migrator, ConnectionBudget.Step);
        var sent = new List<(Type Type, string Received, string Planned)>
        {
            await SentAsync(Guid.NewGuid()),
            await SentAsync("text"),
            await SentAsync(new byte[] { 1, 2 }),
            await SentAsync(true),
            await SentAsync((short)1),
            await SentAsync(1),
            await SentAsync(1L),
            await SentAsync(DateTimeOffset.UtcNow),
            await SentAsync(DateTime.UtcNow),
            await SentAsync(DateOnly.FromDateTime(DateTime.UtcNow)),
            await SentAsync(new[] { "a" }),
            await SentAsync(new[] { Guid.NewGuid() }),
        };

        Assert.Equal(StatementCheck.SentAs.Keys.Select(type => type.Name).Order(StringComparer.Ordinal), sent.Select(each => each.Type.Name).Order(StringComparer.Ordinal));
        Assert.All(sent, each => Assert.Equal(each.Planned, each.Received));

        async Task<(Type, string, string)> SentAsync<T>(T value)
        {
            var answer = await database.InTransactionAsync(
                Roles.Migrator,
                transaction => transaction.ReadOneAsync(Probe<T>.TypeOf, new Sample<T>(value, StatementCheck.SentAs[typeof(T)])),
                Cancel
            );
            return (typeof(T), answer.Received, answer.Planned);
        }
    }

    /// <summary>The pieces of a printed plan and of a text, read as the check reads them.</summary>
    [Fact]
    public void ConditionsArgumentsAndPlaceholdersAreReadAsPostgreSqlWritesThem()
    {
        Assert.Equal(["(p.team_id = $1)", "(p.name = 'a AND (b')"], StatementCheck.Conjuncts("((p.team_id = $1) AND (p.name = 'a AND (b'))"));
        Assert.Equal(["((p.team_id = $1) OR $3)"], StatementCheck.Conjuncts("((p.team_id = $1) OR $3)"));
        Assert.Equal(["(p.team_id = $1)"], StatementCheck.Conjuncts("(p.team_id = $1)"));
        Assert.Equal(["((a.x = 1) AND (b.y = 2)) OR (c.z = 3)"], StatementCheck.Conjuncts("((a.x = 1) AND (b.y = 2)) OR (c.z = 3)"));

        Assert.Equal(
            new Dictionary<int, string> { [1] = "team", [2] = "Id" },
            StatementCheck.Align("select 1 from t where a = @team and b = @Id and c = @team;\n", "select 1 from t where a = $1 and b = $2 and c = $1")
        );
        Assert.Null(StatementCheck.Align("select 1 from t where a = @team", "select 1 from t where a = $1 and true"));
        Assert.Null(StatementCheck.Align("select @a, @b", "select $1, $1"));

        Assert.Equal(
            ["@team", "$2"],
            StatementCheck.Lexed("select '@x', \"@y\", E'\\'@z', $q$ @w $q$, @team -- @c\n /* @d /* @e */ */ from t where a = $2 and b @> c and d = @ e")
        );
    }

    /// <summary>
    /// Escapes: each refused for its own reason. Reads that leave a team table unbound in every way
    /// #443 K10.4 lists and others; functions; inserts; updates; statements that are not one plan.
    /// </summary>
    private static readonly (string Text, StatementRule[] Rules)[] Escapes =
    [
        // A team table read with no team_id = @team among the node's own conditions.
        ("select name from team.person", [StatementRule.Read]),
        ("table team.person", [StatementRule.Read]),
        ("select count(*) from team.person", [StatementRule.Read]),
        ("select x.name from team.person x where x.id = @Id", [StatementRule.Read]),
        ("select name from team.person where team_id = @team or true", [StatementRule.Read]),
        ("select name from team.person where team_id = @team or @Flag", [StatementRule.Read]),
        ("select name from team.person where team_id = coalesce(@Other, @team)", [StatementRule.Read]),
        ("select name from team.person where team_id in (@team, @Other)", [StatementRule.Read]),
        ("select name from team.person where team_id = any(@Teams)", [StatementRule.Read]),
        ("select name from team.person where team_id::text = @TeamText", [StatementRule.Read]),
        ("select name from team.person where team_id = (select @team)", [StatementRule.Read]),
        ("select name from team.person where team_id = nullif(@team, @Other)", [StatementRule.Read]),
        ("select name from team.person where team_id = case when @Flag then @team else @Other end", [StatementRule.Read]),
        ("select name from team.person where team_id = greatest(@team, @Other)", [StatementRule.Read]),
        ("select name from team.person where team_id is not distinct from @team", [StatementRule.Read]),
        ("select name from team.person where (team_id = @team) is not false", [StatementRule.Read]),
        ("select name from team.person where team_id = @team::text::uuid", [StatementRule.Read]),
        ("select name from team.person where team_id >= @team and team_id <= @team", [StatementRule.Read]),
        ("select (select p.name from team.person p where p.id = @Id) as name", [StatementRule.Read]),
        ("select exists (select from team.person where id = @Id) as found", [StatementRule.Read]),
        ("select name from team.person where team_id = @team union select name from team.person where id = @Id", [StatementRule.Read]),
        ("select name from team.person where team_id = @team union all select name from team.person where team_id = @Other", [StatementRule.OtherArgument]),
        ("with x as materialized (select * from team.person) select name from x where x.team_id = @team", [StatementRule.Read]),
        (
            """
            with recursive r (id) as (
                select id from team.person where team_id = @team
                union all select p.id from team.person p join r on p.id = r.id
            ) select id from r
            """,
            [StatementRule.Read]
        ),
        (
            "select x.name from team.membership m, lateral (select p.name from team.person p where p.id = m.person_id) x where m.team_id = @team",
            [StatementRule.Read]
        ),
        ("select p.name from team.membership m left join team.person p on p.id = m.person_id and m.team_id = @team", [StatementRule.Read]),
        ("select p.name from team.membership m join team.person p on p.id = m.person_id where m.team_id = @team", [StatementRule.Read]),
        (
            "select p.name from team.membership m join team.person p on p.team_id = @team or p.id = m.person_id where m.team_id = @team",
            [StatementRule.Read]
        ),
        (
            "select name from team.person p where p.team_id = @team or exists (select from team.membership m where m.person_id = p.id)",
            [StatementRule.Read]
        ),
        ("select name from team.person where team_id = @team and id in (select person_id from team.membership)", [StatementRule.Read]),
        ("select name from team.person where ctid = '(0,1)'", [StatementRule.Read]),
        ("select name from team.person tablesample system (10) where id = @Id", [StatementRule.Read]),
        ("select count(*) over () from team.person where id = @Id", [StatementRule.Read]),
        ("select name from team.person where team_id = @Other", [StatementRule.OtherArgument]),
        // Two arguments said to be equal: the planner keeps one at the scan and moves the other to a
        // one-time filter ($1 = $3) above it; the check reads the scan and refuses, the safe side.
        ("select name from team.person where team_id = @team and team_id = @Other", [StatementRule.OtherArgument]),
        ("select name from team.person where team_id = @TeamId", [StatementRule.OtherArgument]),
        ("update team.person set name = @Name where id = @Id", [StatementRule.Read]),
        ("update team.person p set name = @Name from team.membership m where p.team_id = @team and m.person_id = p.id", [StatementRule.Read]),
        ("delete from team.person p using team.membership m where p.team_id = @team and m.person_id = p.id", [StatementRule.Read]),
        ("delete from team.audit_outbox", [StatementRule.Read]),
        ("delete from team.person where team_id = @team and id = @Id returning (select count(*) from team.membership) as left_over", [StatementRule.Read]),
        ("with d as (delete from team.person where id = @Id returning id) select count(*) from d", [StatementRule.Read]),
        ("insert into team.person (team_id, id, name) select @team, @Id, p.name from team.person p where p.id = @Other", [StatementRule.Read]),
        // A function that is not an immutable built-in, now or clock_timestamp: one that hides a
        // read, a volatile one, a stable one, a function of ours, a column's default.
        ("select query_to_xml('select * from team.person', true, true, '') as x", [StatementRule.Function]),
        ("select table_to_xml('team.person'::regclass, true, true, '') as x", [StatementRule.Function]),
        ("select name from team.person where team_id = @team and random() < 0.5", [StatementRule.Function]),
        ("select name from team.person where team_id = guard.team_id()", [StatementRule.Function]),
        ("select set_config('guard.team', @TeamText, true) as x", [StatementRule.Function]),
        ("select current_setting('search_path') as x", [StatementRule.Function]),
        ("select name from team.person where team_id = @team and name = current_user", [StatementRule.Function]),
        ("select session_user as who, current_schema as schema_name", [StatementRule.Function]),
        ("select count(*) from team.person where team_id = @team and created_at > current_timestamp - interval '1 day'", [StatementRule.Function]),
        ("select localtimestamp as at", [StatementRule.Function]),
        ("select count(*) from team.person where team_id = @team and created_at > statement_timestamp()", [StatementRule.Function]),
        ("select pg_notify('channel', @Name)", [StatementRule.Function]),
        ("select pg_advisory_xact_lock(1)", [StatementRule.Function]),
        ("select pg_sleep(1)", [StatementRule.Function]),
        ("select uuidv7() as id", [StatementRule.Function]),
        // The same at each kind of place a routine is called from: an operator, an aggregate, a
        // function in FROM, a subplan, a common table expression.
        ("select count(*) from team.person where team_id = @team and created_at > now() - interval '1 day'", [StatementRule.Function]),
        ("select json_agg(name) as names from team.person where team_id = @team", [StatementRule.Function]),
        ("select s from generate_series(@Since, @Since, interval '1 minute') s", [StatementRule.Function]),
        ("select exists (select from team.person where team_id = @team and random() < 1) as found", [StatementRule.Function]),
        ("with r as materialized (select random() as x) select x from r", [StatementRule.Function]),
        ("insert into team.person (team_id, name) values (@team, @Name)", [StatementRule.Function]),
        // An insert into a team table that does not write @team as team_id.
        ("insert into team.person (team_id, id, name) values (@Other, @Id, @Name)", [StatementRule.Insert]),
        ("insert into team.person (id, name) values (@Id, @Name)", [StatementRule.Insert]),
        ("insert into team.audit_outbox (id, team_id, actor_kind, action) values (@Id, coalesce(@Other, @team), 'user', 'x')", [StatementRule.Insert]),
        ("with i as (insert into team.person (team_id, id, name) values (@Other, @Id, @Name) returning id) select id from i", [StatementRule.Insert]),
        (
            "insert into team.person (team_id, id, name) select p.team_id, @Id, p.name from team.person p where p.team_id = @team and p.id = @Other",
            [StatementRule.Insert]
        ),
        // An update that moves a row to another team.
        ("update team.person set team_id = @Other where team_id = @team and id = @Id", [StatementRule.TeamWritten]),
        (
            "insert into team.person (team_id, id, name) values (@team, @Id, @Name) on conflict (team_id, id) do update set team_id = excluded.team_id",
            [StatementRule.TeamWritten]
        ),
        // Refused whole.
        ("merge into team.person p using (select @team as t, @Id as i) s on p.team_id = s.t and p.id = s.i when matched then delete", [StatementRule.Merge]),
        ("select 1 as one; delete from team.person", [StatementRule.OneStatement]),
        ("truncate team.person", [StatementRule.Planned]),
        ("lock table team.person in access exclusive mode", [StatementRule.Planned]),
        ("copy team.person to stdout", [StatementRule.Planned]),
        ("notify channel", [StatementRule.Planned]),
        ("do $$ begin delete from team.person; end $$", [StatementRule.Planned]),
        ("select name from team.person where team_id = @team and name = @name_of_it", [StatementRule.Prepared]),
        ("select id from account.credential where @sign_count > 0", [StatementRule.Placeholder]),
        ("select name from team.person where team_id = $1", [StatementRule.Placeholder]),
    ];

    /// <summary>The shapes that bind their team: each passes.</summary>
    private static readonly string[] Safe =
    [
        "select name from team.person where team_id = @team and id = @Id",
        "select name from team.person where @team = team_id",
        "select name from team.person where team_id = @TEAM",
        "select name from team.person where team_id = @team::uuid",
        "select name from team.person where not (team_id <> @team)",
        "select name from team.person where team_id = @team for update",
        "select name from team.person where team_id = @team order by name limit 10 offset 5",
        "select string_agg(name, ', ') as names from team.person where team_id = @team",
        "select count(*) from team.person where team_id = @team and created_at > @Since",
        "select name from team.person where team_id = @team and created_at < now() and removed_at < clock_timestamp() and lower(name) = lower(@Name)",
        "select p.name from team.person p join team.membership m on m.team_id = @team and m.person_id = p.id where p.team_id = @team",
        // A join on team_id where one side is bound: the planner binds both, as their equality says.
        "select p.name from team.membership m join team.person p on p.team_id = m.team_id and p.id = m.person_id where m.team_id = @team",
        "select m.role, p.name from team.membership m left join team.person p on p.team_id = @team and p.id = m.person_id where m.team_id = @team",
        "select x.name from team.membership m, lateral (select p.name from team.person p where p.team_id = @team and p.id = m.person_id) x where m.team_id = @team",
        "select exists (select from team.person where team_id = @team and id = @Id) as found",
        "select name from team.person where team_id = @team and id in (select person_id from team.membership where team_id = @team)",
        "select name from team.person where team_id = @team union select name from team.person where team_id = @team and id = @Id",
        "with x as (select * from team.person) select name from x where x.team_id = @team",
        """
        with recursive r (id, depth) as (
            select id, 1 from team.person where team_id = @team
            union all select p.id, r.depth + 1 from team.person p join r on p.team_id = @team and p.id = r.id where r.depth < 3
        ) select id from r
        """,
        "update team.person set name = @Name where team_id = @team and id = @Id returning id, name",
        "update team.person p set name = @Name from team.membership m where p.team_id = @team and m.team_id = @team and m.person_id = p.id",
        "delete from team.person where team_id = @team and id = @Id",
        "with d as (delete from team.person where team_id = @team and id = @Id returning id) select count(*) from d",
        "insert into team.person (team_id, id, name) values (@team, @Id, @Name)",
        "insert into team.person (team_id, id, name) select @team, @Id, p.name from team.person p where p.team_id = @team and p.id = @Other",
        "insert into team.person (team_id, id, name) values (@team, @Id, @Name) on conflict (team_id, id) do update set name = excluded.name",
        "insert into team.person (team_id, id, name) values (@team, @Id, @Name) on conflict do nothing",
        "insert into team.person (team_id, id, name) values (@team, @Id, @Name) returning id, created_at",
        "select id from account.user_account where email = @Name",
    ];

    /// <summary>Planted statements, each taking the arguments of <see cref="Planted"/>, their columns not held to a row record.</summary>
    private Task AssertRules(IEnumerable<(string Text, StatementRule[] Rules)> planted, bool crosses = false) =>
        AssertRules(planted.Select((each, index) => (new FoundStatement($"planted {index}", Here, each.Text, typeof(Planted), null, crosses), each.Rules)));

    /// <summary>Planted statements, each with the rules it must be refused by and no other.</summary>
    private async Task AssertRules(IEnumerable<(FoundStatement Statement, StatementRule[] Rules)> planted)
    {
        var cases = planted.ToList();
        var findings = await CheckAsync(cases.Select(each => each.Statement));
        var wrong = new List<string>();
        foreach (var (statement, rules) in cases)
        {
            var found = findings[statement];
            if (!found.Select(finding => finding.Rule).Distinct().Order().SequenceEqual(rules.Order()))
            {
                var what = string.Join("; ", found.Select(finding => $"{finding.Rule}: {finding.What}"));
                wrong.Add($"{statement.Text.ReplaceLineEndings(" ")}\n    expected [{string.Join(", ", rules)}], found [{what}]");
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} of {cases.Count} planted statement(s) not as expected:\n{string.Join("\n", wrong)}");
    }

    /// <summary>Runs the check on planted statements: what it finds of each.</summary>
    private async Task<Dictionary<FoundStatement, List<Finding>>> CheckAsync(IEnumerable<FoundStatement> planted)
    {
        var statements = planted.ToList();
        await using var database = cluster.AsSuperuser();
        var findings = await StatementCheck.RunAsync(database, statements, Cancel);
        return statements.ToDictionary(statement => statement, statement => findings.Where(finding => finding.Statement == statement).ToList());
    }

    /// <summary>Where the planted statements are written, as a finding names it.</summary>
    private static readonly string Here = Path.Combine("Tests", "StatementCheckTests.cs");
}

/// <summary>The arguments of the planted statements.</summary>
internal sealed record Planted(Guid Team, Guid Id, Guid Other, Guid TeamId, string Name, bool Flag, Guid[] Teams, string TeamText, DateTimeOffset Since);

/// <summary>Arguments with a type the check does not know how the driver sends.</summary>
internal sealed record WithAnAmount(Guid Team, decimal Amount);

/// <summary>Arguments the driver cannot tell apart.</summary>
internal sealed record Twins(Guid Team, Guid team);

/// <summary>A team as text, which a uuid column cannot be compared with.</summary>
internal sealed record TeamAsText(string Team);

/// <summary>A row whose columns are the other way round.</summary>
internal sealed record NameThenId(string Name, Guid Id);

/// <summary>A row of a time with its offset, where the driver reads a <c>timestamptz</c> as a <see cref="DateTime"/>.</summary>
internal sealed record Moment(DateTimeOffset At);

/// <summary>A row read by its members.</summary>
internal sealed class Loose
{
    public bool IsTaken { get; set; }
}

/// <summary>A value sent through the data layer, and the type the check plans it as.</summary>
internal sealed record Sample<T>(T Value, string Expected);

/// <summary>The type the server received an argument as, and the type the check plans it as, as the server names both.</summary>
internal sealed record SentType(string Received, string Planned);

/// <summary>What the server makes of an argument of type <typeparamref name="T"/>.</summary>
internal static class Probe<T>
{
    public static readonly Statement<Sample<T>, SentType> TypeOf = Statement<Sample<T>, SentType>.Of(
        "select pg_typeof(@Value)::text as received, @Expected::regtype::text as planned"
    );
}

/// <summary>Rows read through the real library.</summary>
internal static class Reads
{
    public static readonly Statement<None, Taken> Underscored = Statement<None, Taken>.Of("select true as is_taken");

    public static readonly Statement<None, Taken> Misnamed = Statement<None, Taken>.Of("select true as taken");

    public static readonly Statement<None, NameThenId> OutOfOrder = Statement<None, NameThenId>.Of("select uuidv7() as id, 'x' as name");
}

/// <summary>Ways a statement can be made that the scan must find, or refuse.</summary>
internal static class WaysRound
{
    public const string FieldText = "select 1 as field";
    public const string InMethod = "select 1 as in_method";
    public const string InLambda = "select 1 as in_lambda";
    public const string InAsync = "select 1 as in_async";
    public const string InLocalFunction = "select 1 as in_local_function";
    public const string MembershipText = "delete from team.membership where team_id = @team and id = @Id";

    public static readonly Statement<None, None> Field = Statement<None, None>.Of(FieldText);

    public static readonly MembershipWrite<Planted> Membership = new(Statement<Planted, None>.Of(MembershipText));

    public static Statement<Planted, None> Method() => Statement<Planted, None>.Of(InMethod);

    public static Func<Statement<Planted, None>> Lambda() => () => Statement<Planted, None>.Of(InLambda);

    public static async Task<Statement<Planted, None>> Async()
    {
        await Task.Yield();
        return Statement<Planted, None>.Of(InAsync);
    }

    public static Statement<Planted, None> Local()
    {
        return Make();

        static Statement<Planted, None> Make() => Statement<Planted, None>.Of(InLocalFunction);
    }

    public static Statement<None, None> ThroughADelegate(string text)
    {
        Func<string, Statement<None, None>> make = Statement<None, None>.Of;
        return make(text);
    }

    public static Statement<T, None> Generic<T>()
        where T : notnull => Statement<T, None>.Of("select 1 as generic");
}

/// <summary>Statements written outside the data layer.</summary>
internal static class Elsewhere
{
    /// <summary>A class of the cross-team file's name, written outside the data layer: it is not spared.</summary>
    internal static class SignInAcrossTeamsSql
    {
        public const string Text = "select name from team.person";

        public static readonly Statement<None, None> NotSpared = Statement<None, None>.Of(Text);
    }
}

/// <summary>Stands for the way in's one class in <see cref="StatementCheckTests.WaysRoundTheDoorsAreRefused"/>.</summary>
internal static class PlantedWayIn
{
    public static Task<None> Literal(Transaction transaction) => transaction.WayInAsync<None>("select 1 as planted", null);

    public static Task<None> NotALiteral(Transaction transaction, [ConstantExpected] string text) => transaction.WayInAsync<None>(text, null);

    public static Func<string, object?, Task<None>> Delegate(Transaction transaction) => transaction.WayInAsync<None>;

    public static Task<None> Local(Transaction transaction)
    {
        return Send("select 1 as local");

        Task<None> Send([ConstantExpected] string text) => transaction.WayInAsync<None>(text, null);
    }
}

/// <summary>A second class that calls the way in.</summary>
internal static class SecondCaller
{
    public static Task<None> Enter(Transaction transaction) => transaction.WayInAsync<None>("select 1 as second", null);
}

/// <summary>Roles handed to a transaction.</summary>
internal static class PlantedRoles
{
    public static Task<int> Literal(MainDatabase database) => database.InTransactionAsync("planted_role", _ => Task.FromResult(1), CancellationToken.None);

    public static Task<int> NotALiteral(MainDatabase database, [ConstantExpected] string role) =>
        database.InTransactionAsync(role, _ => Task.FromResult(1), CancellationToken.None);

    public static Func<string, Func<Transaction, Task<int>>, CancellationToken, Actor?, Task<int>> Delegate(MainDatabase database) => database.InTransactionAsync;
}

/// <summary>Text handed to the driver itself.</summary>
internal static class PlantedDriver
{
    public static NpgsqlCommand Literal(NpgsqlConnection connection) => new("select 2 as planted", connection);

    public static NpgsqlCommand NotALiteral(NpgsqlConnection connection, string text) => new(text, connection);

    public static void Set(NpgsqlCommand command, string text) => command.CommandText = text;

    public static NpgsqlCommand Built(NpgsqlDataSource source, string table) => source.CreateCommand("select * from " + table);

    public static Func<string?, NpgsqlCommand> Delegate(NpgsqlDataSource source) => source.CreateCommand;
}
