using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;
using Holding = InfernoCloud.Tests.ClearAddressLockTests.Holding;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class AuditAgeTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    private async Task<string> DeleteAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return (await new SystemDatabase(database).DeleteAgedAuditEntriesAsync(Cancel)).ToString();
    }

    internal static async Task<Guid> PlantAsync(NpgsqlConnection hand, Guid team, string ago, string detail = "a test's entry")
    {
        var id = Guid.CreateVersion7();
        await hand.RunAsync(
            $"""
            insert into team.audit_outbox (team_id, id, at, actor_kind, action, target_id, target_kind, detail)
            values (@team, @id, now() - extract(epoch from interval '{ago}') * interval '1 second', '{Actor.OperatorKind}', 'test entry', @team, 'team', @detail)
            """,
            Cancel,
            ("team", team),
            ("id", id),
            ("detail", detail)
        );
        return id;
    }

    [Fact]
    public async Task EachEntryGoesAfter180DaysAndNoOther()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var deleted = new List<Guid>();
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        foreach (var team in new[] { alpha.Team, bravo.Team })
        {
            deleted.Add(await PlantAsync(look, team, "180 days 1 minute"));
            deleted.Add(await PlantAsync(look, team, "1 year", "from old-address@example.com to new-address@example.com"));
            await PlantAsync(look, team, "179 days 23 hours 59 minutes");
            await PlantAsync(look, team, "1 hour");
        }

        List<string> expected;
        await using (var undone = await look.BeginTransactionAsync(Cancel))
        {
            Assert.Equal(4, await look.RunAsync("delete from team.audit_outbox where id = any(@ids)", Cancel, ("ids", deleted.ToArray())));
            expected = await ClearAddressTests.EveryRowAsync(look);
            await undone.RollbackAsync(Cancel);
        }

        Assert.Equal("audit entries past 180 days: 4 deleted, none left; teams: 2 finished, 0 at the most, 0 given up, 0 failed", await DeleteAsync());
        Assert.Equal(expected, await ClearAddressTests.EveryRowAsync(look));
        Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from team.audit_outbox where detail like '%@example.com%'", Cancel));

        Assert.Equal("audit entries past 180 days: 0 deleted, none left; teams: 2 finished, 0 at the most, 0 given up, 0 failed", await DeleteAsync());
        Assert.Equal(expected, await ClearAddressTests.EveryRowAsync(look));
    }

    [Fact]
    public async Task AFailedTeamIsCountedAndTheNextTeamIsStillDone()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        // The team the run comes to first fails, so that the one after it is reached only by going on.
        var first = await look.ScalarAsync<Guid>("select id from operator.team where id = any(@teams) order by id limit 1", Cancel, ("teams", new[] { alpha.Team, bravo.Team }));
        var then = first == alpha.Team ? bravo.Team : alpha.Team;
        var refused = await PlantAsync(look, first, "181 days");
        var other = await PlantAsync(look, then, "181 days");
        // A failure of the test's own, in that team alone: neither a wait nor a deadlock.
        await look.RunAsync(
            $"""
            create function public.refuse_a_team() returns trigger language plpgsql as $$ begin raise exception 'the test refuses this team'; end $$;
            create trigger refuse_a_team before delete on team.audit_outbox for each row when (old.team_id = '{first}') execute function public.refuse_a_team();
            """,
            Cancel
        );

        var said = await DeleteAsync();
        Assert.Equal(
            "audit entries past 180 days: 1 deleted, then failed: the database refused (P0001 the test refuses this team); teams: 1 finished, 0 at the most, 0 given up, 1 failed",
            said
        );
        Assert.DoesNotContain(alpha.Team.ToString(), said, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(bravo.Team.ToString(), said, StringComparison.OrdinalIgnoreCase);
        const string Left = "select count(*) from team.audit_outbox where id = @id";
        Assert.Equal(0L, await look.ScalarAsync<long>(Left, Cancel, ("id", other)));
        Assert.Equal(1L, await look.ScalarAsync<long>(Left, Cancel, ("id", refused)));

        await look.RunAsync("drop trigger refuse_a_team on team.audit_outbox; drop function public.refuse_a_team()", Cancel);
        Assert.Equal("audit entries past 180 days: 1 deleted, none left; teams: 2 finished, 0 at the most, 0 given up, 0 failed", await DeleteAsync());
        Assert.Equal(0L, await look.ScalarAsync<long>(Left, Cancel, ("id", refused)));
    }

    [Fact]
    public async Task ABacklogGoesAThousandAStatementAndTwentyStatementsATeamARun()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        const int Backlog = SystemDatabase.MostAuditEntriesAStatement * SystemDatabase.MostAuditStatementsATeam + 1;
        foreach (var (team, count) in new[] { (alpha.Team, Backlog), (bravo.Team, 3) })
        {
            await look.RunAsync(
                $"""
                insert into team.audit_outbox (team_id, at, actor_kind, action, target_id, target_kind, detail)
                select @team, now() - interval '200 days' + n * interval '1 second', '{Actor.OperatorKind}', 'test entry', @team, 'team', 'entry ' || n
                from generate_series(1, @count) n
                """,
                Cancel,
                ("team", team),
                ("count", count)
            );
        }

        Assert.Equal(20_001, Backlog);
        Assert.Equal(
            $"audit entries past 180 days: {Backlog - 1 + 3} deleted, the most a run tries; the next run goes on; "
                + "teams: 1 finished, 1 at the most, 0 given up, 0 failed",
            await DeleteAsync()
        );
        const string Left = "select count(*) from team.audit_outbox where action = 'test entry' and team_id = @team";
        Assert.Equal(1L, await look.ScalarAsync<long>(Left, Cancel, ("team", alpha.Team)));
        Assert.Equal(0L, await look.ScalarAsync<long>(Left, Cancel, ("team", bravo.Team)));
        Assert.Equal("audit entries past 180 days: 1 deleted, none left; teams: 2 finished, 0 at the most, 0 given up, 0 failed", await DeleteAsync());
        Assert.Equal(0L, await look.ScalarAsync<long>(Left, Cancel, ("team", alpha.Team)));
        Assert.Equal("audit entries past 180 days: 0 deleted, none left; teams: 2 finished, 0 at the most, 0 given up, 0 failed", await DeleteAsync());
    }

    [Fact]
    public async Task AStatementDeletesAtMostItsNumber()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            for (var n = 0; n < 5; n++)
            {
                await PlantAsync(hand, alpha.Team, "181 days");
            }
        }

        await using var deleting = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role);
        Assert.Equal(3, await deleting.RunAsync(SystemSql.DeleteAgedAuditEntries.Text, ("team", alpha.Team), ("Most", 3)));
        Assert.Equal(2, await deleting.RunAsync(SystemSql.DeleteAgedAuditEntries.Text, ("team", alpha.Team), ("Most", 3)));
        Assert.Equal(0, await deleting.RunAsync(SystemSql.DeleteAgedAuditEntries.Text, ("team", alpha.Team), ("Most", 3)));
    }

    [Fact]
    public async Task NoWriterOfAnEntryWritesItsTime()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        foreach (var role in new[] { Roles.Team, Roles.SignIn, Roles.GuardOwner })
        {
            Assert.Equal(
                $"{role}: table f, at f, team_id t, id t, actor_id t, actor_kind t, action t, target_id t, target_kind t, detail t",
                await look.ScalarAsync<string>(
                    """
                    select format('%s: table %s, at %s, ', @role, has_table_privilege(@role, 'team.audit_outbox', 'insert'),
                            has_column_privilege(@role, 'team.audit_outbox', 'at', 'insert'))
                        || string_agg(format('%s %s', a.attname, has_column_privilege(@role, 'team.audit_outbox', a.attname, 'insert')), ', ' order by a.attnum)
                    from pg_attribute a
                    where a.attrelid = 'team.audit_outbox'::regclass and a.attnum > 0 and not a.attisdropped and a.attname <> 'at'
                    """,
                    Cancel,
                    ("role", role)
                )
            );

            await using var transaction = await look.BeginTransactionAsync(Cancel);
            await look.RunAsync($"set local role {role}", Cancel);
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                look.RunAsync(
                    $"insert into team.audit_outbox (team_id, at, actor_kind, action) values (@team, now() - interval '1 year', '{Actor.OperatorKind}', 'backdated')",
                    Cancel,
                    ("team", alpha.Team)
                )
            );
            Assert.Equal((PostgresErrorCodes.InsufficientPrivilege, "permission denied for table audit_outbox"), (refused.SqlState, refused.MessageText));
            await transaction.RollbackAsync(Cancel);
        }
    }

    [Fact]
    public async Task TheRunnersRoleSeesOnlyOldEntriesAndOnlyDeletesThem()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        Guid[] old;
        long all;
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            old = [await PlantAsync(hand, alpha.Team, "181 days"), await PlantAsync(hand, bravo.Team, "2 years")];
            await PlantAsync(hand, alpha.Team, "179 days");
            await PlantAsync(hand, bravo.Team, "1 minute");
            all = await hand.ScalarAsync<long>("select count(*) from team.audit_outbox", Cancel);
        }

        await using var runner = cluster.As(Logins.Jobs);

        async Task<(PostgresException? Refused, object? Answer)> AsRole(string statement, bool role = true, bool commit = false)
        {
            await using var connection = await runner.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            try
            {
                if (role)
                {
                    await connection.RunAsync($"set local role {SystemDatabase.Role}", Cancel);
                }

                await using var command = new NpgsqlCommand(statement, connection);
                if (statement.Contains("@team", StringComparison.Ordinal))
                {
                    command.Parameters.AddWithValue("team", alpha.Team);
                }

                var answer = statement.StartsWith("select", StringComparison.Ordinal) ? await command.ExecuteScalarAsync(Cancel) : await command.ExecuteNonQueryAsync(Cancel);
                if (commit)
                {
                    await transaction.CommitAsync(Cancel);
                }

                return (null, answer);
            }
            catch (PostgresException refused)
            {
                return (refused, null);
            }
        }

        string[] refused =
        [
            "select detail from team.audit_outbox",
            "select action from team.audit_outbox",
            "select actor_id from team.audit_outbox",
            "select actor_kind from team.audit_outbox",
            "select target_id from team.audit_outbox",
            "select target_kind from team.audit_outbox",
            "select * from team.audit_outbox",
            "select count(*) from team.audit_outbox where detail like '%@%'",
            "delete from team.audit_outbox where detail is not null",
            "delete from team.audit_outbox returning detail",
            "update team.audit_outbox set at = now() - interval '1 year'",
            "update team.audit_outbox set detail = null",
            "insert into team.audit_outbox (team_id, actor_kind, action) values (@team, 'operator', 'made up')",
            "truncate team.audit_outbox",
        ];
        foreach (var statement in refused)
        {
            Assert.True((await AsRole(statement)).Refused?.SqlState is PostgresErrorCodes.InsufficientPrivilege, statement);
        }

        Assert.Equal(2L, (await AsRole("select count(*) from team.audit_outbox")).Answer);
        Assert.Equal(1L, (await AsRole("select count(*) from team.audit_outbox where team_id = @team")).Answer);
        Assert.Null((await AsRole("select team_id, id, at from team.audit_outbox")).Refused);

        Assert.Equal(2, (await AsRole("delete from team.audit_outbox", commit: true)).Answer);
        await using (var source = cluster.AsSuperuser())
        await using (var look = await source.OpenConnectionAsync(Cancel))
        {
            Assert.Equal(all - 2, await look.ScalarAsync<long>("select count(*) from team.audit_outbox", Cancel));
            Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from team.audit_outbox where id = any(@old)", Cancel, ("old", old)));
            Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from team.audit_outbox where now() - at > interval '180 days'", Cancel));
        }

        Assert.Equal(0, (await AsRole("delete from team.audit_outbox")).Answer);

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsRole("select at from team.audit_outbox", role: false)).Refused?.SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsRole("delete from team.audit_outbox", role: false)).Refused?.SqlState);
    }
}
