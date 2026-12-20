using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's deletion of audit entries past their 180 days (#433, rulings 39 and 100;
/// #643), run as the job runs it: under the runner's login and role, team by team, one statement
/// a team. An entry written over 180 days ago goes, and not a minute before; every other row of
/// every table is as it was. The role sees no younger entry and nothing an entry says, and can
/// only delete.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AuditAgeTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>A run of the deletion, as the job runs it, on a way to the database of the runner's own: what it said.</summary>
    private async Task<string> DeleteAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return (await new SystemDatabase(database).DeleteAgedAuditEntriesAsync(Cancel)).ToString();
    }

    /// <summary>
    /// An entry of the team's, as the operator's commands write one, written the given time ago,
    /// a day being 24 hours whatever the session's time zone (as the policies count it): its id.
    /// </summary>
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

    /// <summary>
    /// In two teams, entries either side of 180 days, one a change of address that holds two
    /// made-up addresses, beside the entries the teams' making wrote: those written over 180 days
    /// ago go; those a minute short of it, and younger, stay. Every other row of every table is as
    /// it was. The second run deletes nothing.
    /// </summary>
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

        Assert.Equal("audit entries past 180 days: 4 deleted, none left; teams: 2 finished, 0 given up, 0 failed", await DeleteAsync());
        Assert.Equal(expected, await ClearAddressTests.EveryRowAsync(look));
        Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from team.audit_outbox where detail like '%@example.com%'", Cancel));

        Assert.Equal("audit entries past 180 days: 0 deleted, none left; teams: 2 finished, 0 given up, 0 failed", await DeleteAsync());
        Assert.Equal(expected, await ClearAddressTests.EveryRowAsync(look));
    }

    /// <summary>
    /// A team whose statement fails is counted as failed and left to the next run, and the next
    /// team is still done; the run says how many teams ended each way and names none of them.
    /// </summary>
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
            "audit entries past 180 days: 1 deleted, then failed: the database refused (P0001 the test refuses this team); teams: 1 finished, 0 given up, 1 failed",
            said
        );
        Assert.DoesNotContain(alpha.Team.ToString(), said, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(bravo.Team.ToString(), said, StringComparison.OrdinalIgnoreCase);
        const string Left = "select count(*) from team.audit_outbox where id = @id";
        Assert.Equal(0L, await look.ScalarAsync<long>(Left, Cancel, ("id", other)));
        Assert.Equal(1L, await look.ScalarAsync<long>(Left, Cancel, ("id", refused)));

        await look.RunAsync("drop trigger refuse_a_team on team.audit_outbox; drop function public.refuse_a_team()", Cancel);
        Assert.Equal("audit entries past 180 days: 1 deleted, none left; teams: 2 finished, 0 given up, 0 failed", await DeleteAsync());
        Assert.Equal(0L, await look.ScalarAsync<long>(Left, Cancel, ("id", refused)));
    }

    /// <summary>
    /// A team's entries past 180 days go by the one statement a run sends it, however many, and the
    /// sweep's most of a kind (<see cref="SystemDatabase.MostOfAKind"/>) does not apply; the next
    /// run finds none.
    /// </summary>
    [Fact]
    public async Task ATeamsOldEntriesGoInOneStatement()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        await look.RunAsync(
            $"""
            insert into team.audit_outbox (team_id, at, actor_kind, action, target_id, target_kind, detail)
            select @team, now() - interval '200 days' + n * interval '1 second', '{Actor.OperatorKind}', 'test entry', @team, 'team', 'entry ' || n
            from generate_series(1, @count) n
            """,
            Cancel,
            ("team", alpha.Team),
            ("count", SystemDatabase.MostOfAKind + 1)
        );

        Assert.Equal(
            $"audit entries past 180 days: {SystemDatabase.MostOfAKind + 1} deleted, none left; teams: 1 finished, 0 given up, 0 failed",
            await DeleteAsync()
        );
        Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from team.audit_outbox where action = 'test entry'", Cancel));
        Assert.Equal("audit entries past 180 days: 0 deleted, none left; teams: 1 finished, 0 given up, 0 failed", await DeleteAsync());
    }

    /// <summary>
    /// The runner's role sees, of the audit entries, those written over 180 days ago, and of those
    /// the team and the time, and nothing an entry says; it may delete them and do nothing else,
    /// and delete no younger entry, even by a delete that names no column, which needs no right to
    /// read one and to which only the delete's own policy applies. Its login, without the role,
    /// reads and deletes nothing.
    /// </summary>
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
            "select id from team.audit_outbox",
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

        // Of every team's entries it sees the two written over 180 days ago.
        Assert.Equal(2L, (await AsRole("select count(*) from team.audit_outbox")).Answer);
        Assert.Equal(1L, (await AsRole("select count(*) from team.audit_outbox where team_id = @team")).Answer);
        Assert.Null((await AsRole("select team_id, at from team.audit_outbox")).Refused);

        // A delete that names no column: the delete's own policy alone keeps it to the old entries,
        // across the teams, and every younger one stays.
        Assert.Equal(2, (await AsRole("delete from team.audit_outbox", commit: true)).Answer);
        await using (var source = cluster.AsSuperuser())
        await using (var look = await source.OpenConnectionAsync(Cancel))
        {
            Assert.Equal(all - 2, await look.ScalarAsync<long>("select count(*) from team.audit_outbox", Cancel));
            Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from team.audit_outbox where id = any(@old)", Cancel, ("old", old)));
            Assert.Equal(0L, await look.ScalarAsync<long>("select count(*) from team.audit_outbox where now() - at > interval '180 days'", Cancel));
        }

        Assert.Equal(0, (await AsRole("delete from team.audit_outbox")).Answer);

        // The login itself inherits nothing from its role.
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsRole("select at from team.audit_outbox", role: false)).Refused?.SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsRole("delete from team.audit_outbox", role: false)).Refused?.SqlState);
    }
}
