using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class StatementCheckTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly string[] Excepted = [];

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
    /// <see cref="TeamDatabase"/> alone, the roles a transaction takes, and the statements the
    /// data layer hands the driver itself. The list is held exactly, so that a new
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
                "driver | MainDatabase | set transaction read only; set local role {role}",
                "driver | MainDatabase | set transaction read write; set local role {role}",
                "driver | Replay | delete from account.credential where id = @target and user_id = @account",
                """
                driver | Replay | delete from account.webauthn_ceremony;
                delete from account.page_pass;
                delete from account.auth_code;
                delete from account.recovery;
                delete from account.address_change;
                delete from account.sign_in_use;
                delete from account.sign_in;
                update team.invitation set revoked_at = now(), email = null where accepted_at is null and revoked_at is null;
                delete from team.membership where support_reason is not null;
                delete from operator.operator_ceremony;
                delete from operator.operator_enrolment;
                delete from operator.operator_session;
                update operator.operator_action set execution = 'recovery-cancelled', started_at = now(), ended_at = now(),
                    outcome = 'Recovery cancelled this approval. No execution was authorized by the restore.'
                where started_at is null and (approved_at is not null or iap_approved_at is not null);
                update operator.operator_action set ended_at = now(), outcome = 'Interrupted by recovery; commitment unverified.'
                where started_at is not null and ended_at is null;
                update operator.operator_action set confirmation_hash = null, state = ''
                where approved_at is null and iap_approved_at is null;
                delete from operator.operator_action_address;
                """,
                "driver | Replay | delete from team.membership where team_id = @team and id = @target and user_id = @account",
                """
                driver | Replay | insert into operator.security_ledger
                    (id, at, transaction_id, kind, account_id, team_id, target_id, role, prior_role, state)
                values (@id, @at, @operation, @kind, @account, @team, @target, @role, @prior_role, @state)
                """,
                """
                driver | Replay | select applied_at from operator.schema_version where version = 19 and name = 'security_ledger'
                    and not exists (select from operator.schema_version where version > 19)
                """,
                """
                driver | Replay | select count(*) from pg_stat_activity where datname = current_database()
                    and pid <> pg_backend_pid() and backend_type = 'client backend'
                """,
                "driver | Replay | select transaction_id, id, at, kind, account_id, team_id, target_id, role, prior_role, state from operator.security_ledger",
                """
                driver | Replay | set local role migrator;
                set local lock_timeout = '10s';
                set local search_path = '';
                lock table operator.security_ledger in access exclusive mode;
                """,
                """
                driver | Replay | update account.user_account set email_verified_at = null where id = @account;
                delete from account.credential where user_id = @account;
                """,
                "driver | Replay | update operator.support_person set removed_at = coalesce(removed_at, now()) where id = @target and user_id = @account",
                """
                driver | Replay | update operator.team set status = 'suspended', status_reason = 'Recovery: ownership requires verification'
                where status not in ('deleted', 'purging') and id in (
                    select team_id from team.membership where role = 'owner' and user_id = @account);
                delete from team.membership where team_id in (
                    select team_id from team.membership where role = 'owner' and user_id = @account);
                delete from team.membership where user_id = @account;
                delete from account.user_account where id = @account;
                """,
                """
                driver | Replay | update operator.team set status = 'suspended', status_reason = 'Recovery: team rights require verification'
                where id = @team and status not in ('deleted', 'purging');
                delete from team.membership where team_id = @team;
                """,
                "driver | Transaction | select set_config('audit.actor_kind', @kind, true), set_config('audit.actor_id', @id, true)",
                "driver | Transaction | select set_config('lock_timeout', @most, true)",
                "driver | Transaction | select set_config('recovery.transaction_id', @operation, true)",
                "role | DeviceDatabase | device_role",
                "role | MainDatabase | signin_role",
                "role | MasterDatabase | master_role",
                "role | SignInDatabase | signin_role",
                "role | SystemDatabase | system_role",
                "role | TeamDatabase | team_role",
                "way in ordinary write | DeviceDatabase | select * from guard.device_attach(@Hash, @Device, @Id, @Url)",
                "way in ordinary write | DeviceDatabase | select * from guard.device_close(@Hash, @Device, @Id)",
                "way in ordinary write | DeviceDatabase | select * from guard.device_contact(@Hash)",
                "way in ordinary write | DeviceDatabase | select * from guard.device_lookup(@Hash, @Device, @Id)",
                "way in ordinary write | DeviceDatabase | select * from guard.device_reserve(@Hash, @Device, @Id, @Sha256, @Size, @Name, @ModifiedMs, @Quota)",
                "way in ordinary write | DeviceDatabase | select * from guard.device_store(@Hash, @Device, @Id)",
                "way in ordinary write | SystemDatabase | select guard.device_cancel_done(@TeamId, @Id, @SessionUrl)",
                "way in ordinary write | SystemDatabase | select guard.operator_forget() as deleted",
                "way in ordinary write | SystemDatabase | select guard.raw_purge_due()",
                "way in ordinary write | SystemDatabase | select guard.raw_save_page(@Page)",
                "way in ordinary write | SystemDatabase | select guard.raw_save_position(@TeamId, @Id)",
                "way in ordinary write | SystemDatabase | select guard.support_forget() as deleted",
                "way in ordinary write | TeamDatabase | select person_id, role, scoped, fresh from guard.enter(@Hash)",
                "way in | SystemDatabase | select * from guard.raw_stored_batch(@Limit)",
                """
                way in | SystemDatabase | select coalesce(array_agg(team_id order by team_id, id), array[]::uuid[]) as team_ids,
                    coalesce(array_agg(id order by team_id, id), array[]::uuid[]) as ids,
                    coalesce(array_agg(session_url order by team_id, id), array[]::text[]) as session_urls
                from guard.device_cancel_candidates()
                """,
                "way in | SystemDatabase | select guard.raw_object_cursor()",
                "way in | SystemDatabase | select guard.raw_removable(@TeamId, @Sha256, @Old)",
                "way in | SystemDatabase | select guard.raw_still_stored(@TeamId, @Id, @Sha256)",
                "way in | TeamDatabase | select guard.team_id() as team_id, guard.team_name() as team_name",
            ],
            doors.Select(door => door.ToString())
        );
    }

    [Fact]
    public void WaysRoundTheDoorsAreRefused()
    {
        var (doors, findings) = StatementScan.Doors(typeof(PlantedWayIn).Assembly, typeof(PlantedWayIn));
        IEnumerable<string> Of(string caller, string method) => findings.Where(finding => finding.StartsWith($"{caller} (", StringComparison.Ordinal) && finding.Contains(method, StringComparison.Ordinal));

        Assert.Contains(new Door(StatementScan.WayIn, nameof(PlantedWayIn), "select 1 as planted"), doors);
        Assert.Contains(new Door(StatementScan.WayInWrite, nameof(PlantedWayIn), "select 1 as planted_write"), doors);
        Assert.Empty(Of(nameof(PlantedWayIn), $".{nameof(PlantedWayIn.LiteralWrite)} at"));
        Assert.Contains("without a constant Ordinary security classification", Assert.Single(Of(nameof(PlantedWayIn), $".{nameof(PlantedWayIn.DynamicWrite)} at")));
        Assert.Contains("without a constant Ordinary security classification", Assert.Single(Of(nameof(PlantedWayIn), $".{nameof(PlantedWayIn.CriticalWrite)} at")));
        Assert.Contains("takes the way in (Transaction.WayInWriteAsync) as a delegate", Assert.Single(Of(nameof(PlantedWayIn), $".{nameof(PlantedWayIn.WriteDelegate)} at")));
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
        Assert.Equal(Security.Critical, Assert.Single(statements, found => found.Text == WaysRound.MembershipText).Classification);
        Assert.Null(Assert.Single(statements, found => found.Text == WaysRound.FieldText).Classification);
        Assert.Contains(findings, finding => finding.StartsWith("WaysRound.DynamicClassification", StringComparison.Ordinal) && finding.Contains("one constant Ordinary or Critical", StringComparison.Ordinal));
        Assert.Contains(findings, finding => finding.StartsWith("WaysRound.BranchClassification", StringComparison.Ordinal) && finding.Contains("one constant Ordinary or Critical", StringComparison.Ordinal));
        Assert.Contains(findings, finding => finding.StartsWith("WaysRound.InvalidClassification", StringComparison.Ordinal) && finding.Contains("one constant Ordinary or Critical", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EveryPlantedEscapeIsRefusedForItsOwnReason()
    {
        await World.DeployAsync(cluster, Cancel);
        await AssertRules(Escapes);
    }

    [Fact]
    public async Task TheSafeShapesPass()
    {
        await World.DeployAsync(cluster, Cancel);
        await AssertRules(Safe.Select(text => (text, Array.Empty<StatementRule>())));
    }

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
        var statements = texts.Select((text, index) => Fixture($"refused {index}", text, typeof(Planted), null)).ToList();
        var findings = await CheckAsync(statements);

        var found = statements.Select(statement => Assert.Single(findings[statement])).ToList();
        Assert.Equal([StatementRule.Correlated, StatementRule.MultiRowValues, StatementRule.InsertSubquery], found.Select(finding => finding.Rule));
        Assert.All(found, finding => Assert.Contains("which the check refuses on purpose (#443 K10.4)", finding.What));
        Assert.Contains(" on team.person n, in SubPlan 1: its team_id is matched to m.team_id", found[0].What);
    }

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
                    (Fixture($"planted {index}", each.Text, typeof(Planted), null, membership: each.Membership), each.Rules)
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

    [Fact]
    public async Task EveryWriteDeclaresWhetherItsMutationsNeedSecurityProtection()
    {
        await World.DeployAsync(cluster, Cancel);
        const string ordinary = "update account.credential set sign_count = 1, last_used_at = now() where id = @Id";
        const string critical = "delete from account.credential where id = @Id";
        const string criticalUpdate = "update account.user_account set email = @Name where id = @Id";
        const string returning = "with changed as (delete from account.credential where id = @Id returning id) select count(*) from changed";
        const string conflict = "insert into account.user_account (id, email) values (@Id, @Name) on conflict (id) do update set email = excluded.email";
        const string ordinaryReturning = ordinary + " returning id";

        (string Text, Security? Declared, StatementRule[] Rules)[] planted =
        [
            ("select 1", null, []),
            ("select 1", Security.Ordinary, [StatementRule.SecurityClassification]),
            ("select 1", Security.Critical, [StatementRule.SecurityClassification]),
            (ordinary, null, [StatementRule.SecurityClassification]),
            (ordinary, Security.Ordinary, []),
            (ordinary, Security.Critical, [StatementRule.SecurityClassification]),
            (ordinaryReturning, Security.Ordinary, []),
            (critical, null, [StatementRule.SecurityClassification]),
            (critical, Security.Ordinary, [StatementRule.SecurityClassification]),
            (critical, Security.Critical, []),
            (criticalUpdate, Security.Ordinary, [StatementRule.SecurityClassification]),
            (criticalUpdate, Security.Critical, []),
            (returning, null, [StatementRule.SecurityClassification]),
            (returning, Security.Ordinary, [StatementRule.SecurityClassification]),
            (returning, Security.Critical, []),
            (conflict, Security.Ordinary, [StatementRule.SecurityClassification]),
            (conflict, Security.Critical, []),
        ];

        await AssertRules(planted.Select((each, index) =>
            (new FoundStatement($"security {index}", Path.Combine("Data", "SignInSql.cs"), each.Text, typeof(Planted), null, Classification: each.Declared), each.Rules)
        ).Append((
            new FoundStatement("wrong sender", Path.Combine("Data", "TeamSql.cs"), critical, typeof(Planted), null, Classification: Security.Critical),
            new[] { StatementRule.CriticalRole }
        )));
    }

    [Fact]
    public async Task CriticalWritesAreRefusedOutsideTheSignInTransaction()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var database = cluster.Service(TestCluster.Logins.Migrator, ConnectionBudget.Step);
        var critical = Statement<None, None>.Write(Security.Critical, "delete from account.credential where false");
        await Assert.ThrowsAsync<InvalidOperationException>(() => database.InTransactionAsync(Roles.Migrator, transaction => transaction.RunAsync(critical, None.Value), Cancel));
    }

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
            .Select((statement, index) => (Fixture($"row {index}", statement.Text, statement.Arguments, statement.Row), statement.Rules));

        await AssertRules(statements);
    }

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

    private static readonly (string Text, StatementRule[] Rules)[] Escapes =
    [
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
        ("select name from team.person where team_id = @team and team_id = @Other", [StatementRule.OtherArgument]),
        ("select name from team.person where team_id = @TeamId", [StatementRule.OtherArgument]),
        ("update team.person set name = @Name where id = @Id", [StatementRule.Read]),
        ("update team.person p set name = @Name from team.membership m where p.team_id = @team and m.person_id = p.id", [StatementRule.Read]),
        ("delete from team.person p using team.membership m where p.team_id = @team and m.person_id = p.id", [StatementRule.Read]),
        ("delete from team.audit_outbox", [StatementRule.Read]),
        ("delete from team.person where team_id = @team and id = @Id returning (select count(*) from team.membership) as left_over", [StatementRule.Read]),
        ("with d as (delete from team.person where id = @Id returning id) select count(*) from d", [StatementRule.Read]),
        ("insert into team.person (team_id, id, name) select @team, @Id, p.name from team.person p where p.id = @Other", [StatementRule.Read]),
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
        ("select count(*) from team.person where team_id = @team and created_at > now() - interval '1 day'", [StatementRule.Function]),
        ("select json_agg(name) as names from team.person where team_id = @team", [StatementRule.Function]),
        ("select s from generate_series(@Since, @Since, interval '1 minute') s", [StatementRule.Function]),
        ("select exists (select from team.person where team_id = @team and random() < 1) as found", [StatementRule.Function]),
        ("with r as materialized (select random() as x) select x from r", [StatementRule.Function]),
        ("insert into team.person (team_id, name) values (@team, @Name)", [StatementRule.Function]),
        ("insert into team.person (team_id, id, name) values (@Other, @Id, @Name)", [StatementRule.Insert]),
        ("insert into team.person (id, name) values (@Id, @Name)", [StatementRule.Insert]),
        ("insert into team.audit_outbox (id, team_id, actor_kind, action) values (@Id, coalesce(@Other, @team), 'user', 'x')", [StatementRule.Insert]),
        ("with i as (insert into team.person (team_id, id, name) values (@Other, @Id, @Name) returning id) select id from i", [StatementRule.Insert]),
        (
            "insert into team.person (team_id, id, name) select p.team_id, @Id, p.name from team.person p where p.team_id = @team and p.id = @Other",
            [StatementRule.Insert]
        ),
        ("update team.person set team_id = @Other where team_id = @team and id = @Id", [StatementRule.TeamWritten]),
        (
            "insert into team.person (team_id, id, name) values (@team, @Id, @Name) on conflict (team_id, id) do update set team_id = excluded.team_id",
            [StatementRule.TeamWritten]
        ),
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

    // These older fixtures test isolation and row shape. Give their synthetic records the
    // appropriate classification so those tests continue to exercise exactly their original rules.
    // The new classification fixtures below explicitly supply the declarations under test.
    private static FoundStatement Fixture(string name, string text, Type arguments, Type? row, bool crosses = false, bool membership = false)
    {
        var writesMembership = Regex.IsMatch(text, @"\b(?:insert into|delete from|update) team\.membership\b");
        var writes = Regex.IsMatch(text, @"\b(?:insert into|delete from|merge into|update [\w.]+(?: \w+)? set)\b");
        return new FoundStatement(name, writesMembership ? Path.Combine("Data", "SignInSql.cs") : Here, text, arguments, row, crosses, membership,
            writesMembership ? Security.Critical : writes ? Security.Ordinary : null);
    }

    private Task AssertRules(IEnumerable<(string Text, StatementRule[] Rules)> planted, bool crosses = false) =>
        AssertRules(planted.Select((each, index) => (Fixture($"planted {index}", each.Text, typeof(Planted), null, crosses), each.Rules)));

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

    private async Task<Dictionary<FoundStatement, List<Finding>>> CheckAsync(IEnumerable<FoundStatement> planted)
    {
        var statements = planted.ToList();
        await using var database = cluster.AsSuperuser();
        var findings = await StatementCheck.RunAsync(database, statements, Cancel);
        return statements.ToDictionary(statement => statement, statement => findings.Where(finding => finding.Statement == statement).ToList());
    }

    private static readonly string Here = Path.Combine("Tests", "StatementCheckTests.cs");
}

internal sealed record Planted(Guid Team, Guid Id, Guid Other, Guid TeamId, string Name, bool Flag, Guid[] Teams, string TeamText, DateTimeOffset Since);

internal sealed record WithAnAmount(Guid Team, decimal Amount);

internal sealed record Twins(Guid Team, Guid team);

internal sealed record TeamAsText(string Team);

internal sealed record NameThenId(string Name, Guid Id);

internal sealed record Moment(DateTimeOffset At);

internal sealed class Loose
{
    public bool IsTaken { get; set; }
}

internal sealed record Sample<T>(T Value, string Expected);

internal sealed record SentType(string Received, string Planned);

internal static class Probe<T>
{
    public static readonly Statement<Sample<T>, SentType> TypeOf = Statement<Sample<T>, SentType>.Read(
        "select pg_typeof(@Value)::text as received, @Expected::regtype::text as planned"
    );
}

internal static class Reads
{
    public static readonly Statement<None, Taken> Underscored = Statement<None, Taken>.Read("select true as is_taken");

    public static readonly Statement<None, Taken> Misnamed = Statement<None, Taken>.Read("select true as taken");

    public static readonly Statement<None, NameThenId> OutOfOrder = Statement<None, NameThenId>.Read("select uuidv7() as id, 'x' as name");
}

internal static class WaysRound
{
    public const string FieldText = "select 1 as field";
    public const string InMethod = "select 1 as in_method";
    public const string InLambda = "select 1 as in_lambda";
    public const string InAsync = "select 1 as in_async";
    public const string InLocalFunction = "select 1 as in_local_function";
    public const string MembershipText = "delete from team.membership where team_id = @team and id = @Id";

    public static readonly Statement<None, None> Field = Statement<None, None>.Read(FieldText);

    public static readonly MembershipWrite<Planted> Membership = new(Statement<Planted, None>.Write(Security.Critical, MembershipText));

    public static Statement<Planted, None> Method() => Statement<Planted, None>.Read(InMethod);

    public static Func<Statement<Planted, None>> Lambda() => () => Statement<Planted, None>.Read(InLambda);

    public static async Task<Statement<Planted, None>> Async()
    {
        await Task.Yield();
        return Statement<Planted, None>.Read(InAsync);
    }

    public static Statement<Planted, None> Local()
    {
        return Make();

        static Statement<Planted, None> Make() => Statement<Planted, None>.Read(InLocalFunction);
    }

    public static Statement<None, None> ThroughADelegate(string text)
    {
        Func<string, Statement<None, None>> make = Statement<None, None>.Read;
        return make(text);
    }

    public static Statement<None, None> DynamicClassification([ConstantExpected] Security classification) =>
        Statement<None, None>.Write(classification, "delete from account.credential");

    public static Statement<None, None> InvalidClassification() =>
        Statement<None, None>.Write((Security)0, "delete from account.credential");

    // A planted violation of the constant rule verifies the independent IL check. The
    // compiler can emit the final literal argument adjacent to code reached by a branch.
#pragma warning disable CA1857
    public static Statement<None, None> BranchClassification(bool critical) =>
        Statement<None, None>.Write(critical ? Security.Critical : Security.Ordinary, "delete from account.credential");
#pragma warning restore CA1857

    public static Statement<T, None> Generic<T>()
        where T : notnull => Statement<T, None>.Read("select 1 as generic");
}

internal static class Elsewhere
{
    internal static class SignInAcrossTeamsSql
    {
        public const string Text = "select name from team.person";

        public static readonly Statement<None, None> NotSpared = Statement<None, None>.Read(Text);
    }
}

internal static class PlantedWayIn
{
    public static Task<None> LiteralWrite(Transaction transaction) => transaction.WayInWriteAsync<None>(Security.Ordinary, "select 1 as planted_write", null);

    public static Task<None> DynamicWrite(Transaction transaction, [ConstantExpected] Security classification) => transaction.WayInWriteAsync<None>(classification, "select 1 as planted_dynamic_write", null);

    public static Task<None> CriticalWrite(Transaction transaction) => transaction.WayInWriteAsync<None>(Security.Critical, "select 1 as planted_critical_write", null);

    public static Func<Security, string, object?, Task<None>> WriteDelegate(Transaction transaction) => transaction.WayInWriteAsync<None>;

    public static Task<None> Literal(Transaction transaction) => transaction.WayInAsync<None>("select 1 as planted", null);

    public static Task<None> NotALiteral(Transaction transaction, [ConstantExpected] string text) => transaction.WayInAsync<None>(text, null);

    public static Func<string, object?, Task<None>> Delegate(Transaction transaction) => transaction.WayInAsync<None>;

    public static Task<None> Local(Transaction transaction)
    {
        return Send("select 1 as local");

        Task<None> Send([ConstantExpected] string text) => transaction.WayInAsync<None>(text, null);
    }
}

internal static class SecondCaller
{
    public static Task<None> Enter(Transaction transaction) => transaction.WayInAsync<None>("select 1 as second", null);
}

internal static class PlantedRoles
{
    public static Task<int> Literal(MainDatabase database) => database.InTransactionAsync("planted_role", _ => Task.FromResult(1), CancellationToken.None);

    public static Task<int> NotALiteral(MainDatabase database, [ConstantExpected] string role) =>
        database.InTransactionAsync(role, _ => Task.FromResult(1), CancellationToken.None);

    public static Func<string, Func<Transaction, Task<int>>, CancellationToken, Actor?, bool, bool, Task<int>> Delegate(MainDatabase database) =>
        database.InTransactionAsync;
}

internal static class PlantedDriver
{
    public static NpgsqlCommand Literal(NpgsqlConnection connection) => new("select 2 as planted", connection);

    public static NpgsqlCommand NotALiteral(NpgsqlConnection connection, string text) => new(text, connection);

    public static void Set(NpgsqlCommand command, string text) => command.CommandText = text;

    public static NpgsqlCommand Built(NpgsqlDataSource source, string table) => source.CreateCommand("select * from " + table);

    public static Func<string?, NpgsqlCommand> Delegate(NpgsqlDataSource source) => source.CreateCommand;
}
