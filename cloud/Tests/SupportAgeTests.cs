using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's deletion of the support reader's entries past their 180 days (#678), run as
/// the job runs it: under the runner's login and role, one statement for every entry. An entry
/// whose hour ended over 180 days ago goes, and not a minute before; a live entry, and the
/// reader's way into its team, stay; every other row of every table is as it was. The role sees
/// no younger entry and nothing of one but when it ended, and can only delete.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SupportAgeTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>A run of the deletion, as the job runs it, on a way to the database of the runner's own: what it said.</summary>
    private async Task<string> DeleteAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return (await new SystemDatabase(database).DeleteAgedSupportEntriesAsync(Cancel)).ToString();
    }

    /// <summary>
    /// An entry of the reader's into the team, as the guard's function writes one, its hour ended
    /// the given time ago, a day being 24 hours whatever the session's time zone (as the policies
    /// count it): its id.
    /// </summary>
    internal static async Task<Guid> PlantAsync(NpgsqlConnection hand, Guid team, string ago, string reason = "Looking into a report from the team")
    {
        var id = Guid.CreateVersion7();
        await hand.RunAsync(
            $"""
            with ended as (select now() - extract(epoch from interval '{ago}') * interval '1 second' as at)
            insert into operator.support_entry (id, team_id, reason, login, entered_at, ends_at)
            select @id, @team, @reason, @login, at - interval '1 hour', at from ended
            """,
            Cancel,
            ("id", id),
            ("team", team),
            ("reason", reason),
            ("login", TestCluster.Reader)
        );
        return id;
    }

    /// <summary>The team the reader reads now, by the guard: alpha's name, or none.</summary>
    private static Task<string> ReadsAsync(NpgsqlConnection reader, TeamOf alpha) =>
        World.AsReaderAsync(
            reader,
            connection =>
                connection.ScalarAsync<string>(
                    "select case (select guard.support_team_id()) when @alpha then 'alpha' else 'none' end || ', people ' || (select count(*) from team.person)",
                    Cancel,
                    ("alpha", alpha.Team)
                ),
            Cancel
        );

    /// <summary>
    /// Entries either side of 180 days, of two teams, one with a reason that names a made-up
    /// person, and the reader's live entry into alpha, made by the guard: those whose hour ended
    /// over 180 days ago go; those a minute short of it, and younger, stay, and the reader still
    /// reads alpha. Every other row of every table is as it was. The second run deletes nothing.
    /// </summary>
    [Fact]
    public async Task EachEntryGoesAfter180DaysAndNoOther()
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var deleted = new List<Guid>();
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        foreach (var team in new[] { alpha.Team, bravo.Team })
        {
            deleted.Add(await PlantAsync(look, team, "180 days 1 minute"));
            deleted.Add(await PlantAsync(look, team, "2 years", "Pat Example asked why a session is missing"));
            await PlantAsync(look, team, "179 days 23 hours 59 minutes");
            await PlantAsync(look, team, "1 day");
        }

        await using var readers = cluster.As(TestCluster.Reader, errorDetail: true);
        await using var reader = await readers.OpenConnectionAsync(Cancel);
        await World.EnterAsReaderAsync(reader, alpha.Team, Cancel);
        Assert.Equal("alpha, people 1", await ReadsAsync(reader, alpha));

        List<string> expected;
        await using (var undone = await look.BeginTransactionAsync(Cancel))
        {
            Assert.Equal(4, await look.RunAsync("delete from operator.support_entry where id = any(@ids)", Cancel, ("ids", deleted.ToArray())));
            expected = await ClearAddressTests.EveryRowAsync(look);
            await undone.RollbackAsync(Cancel);
        }

        Assert.Equal("support reader's entries past 180 days: 4 deleted, none left", await DeleteAsync());
        Assert.Equal(expected, await ClearAddressTests.EveryRowAsync(look));
        Assert.Equal("alpha, people 1", await ReadsAsync(reader, alpha));

        Assert.Equal("support reader's entries past 180 days: 0 deleted, none left", await DeleteAsync());
        Assert.Equal(expected, await ClearAddressTests.EveryRowAsync(look));
    }

    /// <summary>A deletion the database refuses is told, with why, and fails the run; the next run deletes what it left.</summary>
    [Fact]
    public async Task ARefusedDeletionIsToldAndTheNextRunDeletes()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        var old = await PlantAsync(look, alpha.Team, "181 days");
        // A failure of the test's own: neither a wait nor a deadlock.
        await look.RunAsync(
            """
            create function public.refuse_an_entry() returns trigger language plpgsql as $$ begin raise exception 'the test refuses this entry'; end $$;
            create trigger refuse_an_entry before delete on operator.support_entry for each row execute function public.refuse_an_entry();
            """,
            Cancel
        );

        Assert.Equal(
            "support reader's entries past 180 days: 0 deleted, then failed: the database refused (P0001 the test refuses this entry)",
            await DeleteAsync()
        );
        const string Left = "select count(*) from operator.support_entry where id = @id";
        Assert.Equal(1L, await look.ScalarAsync<long>(Left, Cancel, ("id", old)));

        await look.RunAsync("drop trigger refuse_an_entry on operator.support_entry; drop function public.refuse_an_entry()", Cancel);
        Assert.Equal("support reader's entries past 180 days: 1 deleted, none left", await DeleteAsync());
        Assert.Equal(0L, await look.ScalarAsync<long>(Left, Cancel, ("id", old)));
    }

    /// <summary>
    /// The runner's role sees, of the support reader's entries, those whose hour ended over 180
    /// days ago, and of those when it ended, and never the login, the reason or the team; it may
    /// delete them and do nothing else, and delete no younger entry, even by a delete that names no
    /// column, which needs no right to read one and to which only the delete's own policy applies.
    /// The reader's live entry stays, and the reader still reads its team. Its login, without the
    /// role, reads and deletes nothing.
    /// </summary>
    [Fact]
    public async Task TheRunnersRoleSeesOnlyOldEntriesAndOnlyDeletesThem()
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        Guid[] old;
        long all;
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            old = [await PlantAsync(hand, alpha.Team, "181 days"), await PlantAsync(hand, alpha.Team, "2 years")];
            await PlantAsync(hand, alpha.Team, "179 days");
            await PlantAsync(hand, alpha.Team, "1 minute");
        }

        await using var readers = cluster.As(TestCluster.Reader, errorDetail: true);
        await using var reader = await readers.OpenConnectionAsync(Cancel);
        await World.EnterAsReaderAsync(reader, alpha.Team, Cancel);
        await using (var source = cluster.AsSuperuser())
        {
            all = await source.ScalarAsync<long>("select count(*) from operator.support_entry", Cancel);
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
            "select login from operator.support_entry",
            "select reason from operator.support_entry",
            "select team_id from operator.support_entry",
            "select entered_at from operator.support_entry",
            "select id from operator.support_entry",
            "select * from operator.support_entry",
            "select count(*) from operator.support_entry where login like '%@%'",
            "delete from operator.support_entry where team_id = @team",
            "delete from operator.support_entry returning reason",
            "update operator.support_entry set ends_at = now() - interval '1 year'",
            "update operator.support_entry set reason = 'nothing to see here'",
            "insert into operator.support_entry (team_id, reason, login, entered_at, ends_at) values (@team, 'a reason of length', 'x', now(), now() + interval '1 hour')",
            "truncate operator.support_entry",
            "select guard.support_team_id()",
        ];
        foreach (var statement in refused)
        {
            Assert.True((await AsRole(statement)).Refused?.SqlState is PostgresErrorCodes.InsufficientPrivilege, statement);
        }

        // Of every entry it sees the two whose hour ended over 180 days ago.
        Assert.Equal(2L, (await AsRole("select count(*) from operator.support_entry")).Answer);
        Assert.Null((await AsRole("select ends_at from operator.support_entry")).Refused);

        // A delete that names no column: the delete's own policy alone keeps it to the old entries,
        // and every younger one stays, the reader's live one among them.
        Assert.Equal(2, (await AsRole("delete from operator.support_entry", commit: true)).Answer);
        await using (var source = cluster.AsSuperuser())
        {
            Assert.Equal(all - 2, await source.ScalarAsync<long>("select count(*) from operator.support_entry", Cancel));
            Assert.Equal(0L, await source.ScalarAsync<long>("select count(*) from operator.support_entry where id = any(@old)", Cancel, ("old", old)));
        }

        Assert.Equal("alpha, people 1", await ReadsAsync(reader, alpha));
        Assert.Equal(0, (await AsRole("delete from operator.support_entry")).Answer);

        // The login itself inherits nothing from its role.
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsRole("select ends_at from operator.support_entry", role: false)).Refused?.SqlState);
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsRole("delete from operator.support_entry", role: false)).Refused?.SqlState);
    }
}
