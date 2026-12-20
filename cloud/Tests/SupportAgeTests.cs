using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;
using Holding = InfernoCloud.Tests.ClearAddressLockTests.Holding;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's deletion of the support reader's entries past their 180 days (#678), run as
/// the job runs it: under the runner's login and role, by the guard's function, one statement for
/// every entry. An entry whose hour ended over 180 days ago goes, and nothing younger, whatever the
/// session's time zone; a live entry, and the reader's way into its team, stay; every other row of
/// every table is as it was. The role is given nothing on the entries and runs no other function
/// of the guard's, and nothing else of the guard's deletes an entry.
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
    /// the given time ago, a day being 24 hours whatever the session's time zone (as the function
    /// counts it): its id.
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

    /// <summary>
    /// The function counts 180 days as 180 times 24 hours from the entry's end, whatever the time
    /// zone of the session that runs it: in zones of both hemispheres, so that a change of summer
    /// time falls within the last 180 days in one of them whenever this runs, an entry ended half
    /// an hour over 180 days ago goes and one half an hour short of it stays. Counted in calendar
    /// days of the session's zone, one of the two would be taken or kept an hour wrong.
    /// </summary>
    [Theory]
    [InlineData("UTC")]
    [InlineData("America/New_York")]
    [InlineData("Australia/Sydney")]
    [InlineData("Europe/London")]
    public async Task NothingYoungerGoesWhateverTheSessionsZone(string zone)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        Guid under;
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            await PlantAsync(hand, alpha.Team, "180 days 30 minutes");
            under = await PlantAsync(hand, alpha.Team, "179 days 23 hours 30 minutes");
        }

        await using (var deleting = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role))
        {
            await deleting.RunAsync($"set local time zone '{zone}'");
            Assert.Equal(1, await deleting.ScalarAsync<int>(SystemDatabase.ForgetSupportEntries));
            await deleting.CommitAsync();
        }

        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            [under],
            await look.ScalarAsync<Guid[]>("select array_agg(id) from operator.support_entry", Cancel)
        );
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
    /// The runner's role can neither read nor change the support reader's entries itself, old or
    /// young, by any statement, and runs no function of the guard's but the deletion; by the
    /// deletion it deletes the old entries and no other. The reader's live entry stays, and the
    /// reader still reads its team. Its login, without the role, runs not even the deletion.
    /// </summary>
    [Fact]
    public async Task TheRunnersRoleRunsTheDeletionAndNothingElseOfTheEntries()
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

        // Every other function of the guard's, given nulls: refused before it runs.
        var others = Function
            .All.Where(function => function.Schema == Roles.GuardSchema && !function.MayRun.Contains(SystemDatabase.Role))
            .Select(function =>
                $"select {function.Schema}.{function.Name}("
                + string.Join(
                    ", ",
                    function
                        .Arguments.Split(", ", StringSplitOptions.RemoveEmptyEntries)
                        .Where(argument => !argument.StartsWith("OUT ", StringComparison.Ordinal))
                        .Select(argument => $"null::{argument.Split(' ')[^1]}")
                )
                + ")"
            )
            .ToArray();
        Assert.Equal(8, others.Length);
        string[] refused =
        [
            "select login from operator.support_entry",
            "select reason from operator.support_entry",
            "select team_id from operator.support_entry",
            "select ends_at from operator.support_entry",
            "select id from operator.support_entry",
            "select * from operator.support_entry",
            "select count(*) from operator.support_entry",
            "delete from operator.support_entry",
            "delete from operator.support_entry where team_id = @team",
            "update operator.support_entry set ends_at = now() - interval '1 year'",
            "insert into operator.support_entry (team_id, reason, login, entered_at, ends_at) values (@team, 'a reason of length', 'x', now(), now() + interval '1 hour')",
            "truncate operator.support_entry",
            .. others,
        ];
        foreach (var statement in refused)
        {
            Assert.True((await AsRole(statement)).Refused?.SqlState is PostgresErrorCodes.InsufficientPrivilege, statement);
        }

        // By the deletion, the two whose hour ended over 180 days ago, and every younger one stays,
        // the reader's live one among them.
        Assert.Equal(2, (await AsRole(SystemDatabase.ForgetSupportEntries, commit: true)).Answer);
        await using (var source = cluster.AsSuperuser())
        {
            Assert.Equal(all - 2, await source.ScalarAsync<long>("select count(*) from operator.support_entry", Cancel));
            Assert.Equal(0L, await source.ScalarAsync<long>("select count(*) from operator.support_entry where id = any(@old)", Cancel, ("old", old)));
        }

        Assert.Equal("alpha, people 1", await ReadsAsync(reader, alpha));
        Assert.Equal(0, (await AsRole(SystemDatabase.ForgetSupportEntries)).Answer);

        // The login itself inherits nothing from its role.
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsRole(SystemDatabase.ForgetSupportEntries, role: false)).Refused?.SqlState);
    }

    /// <summary>
    /// The guard's owner may delete any of the support reader's entries, of any age: the age is the
    /// deletion's function's alone. So no other function it owns, in the database as deployed,
    /// deletes anything but the deletion of the operator's records past their ages, which deletes
    /// none of the entries (OperatorAgeTests), and no trigger it owns runs on the entries.
    /// </summary>
    [Fact]
    public async Task TheGuardOwnersDeleteIsTheDeletionsAlone()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "operator_forget, support_forget",
            await look.ScalarAsync<string>(
                $"""
                select coalesce(string_agg(p.proname, ', ' order by p.proname), 'none')
                from pg_proc p
                where p.proowner = '{Roles.GuardOwner}'::regrole and p.prosrc ~* '\mdelete\M'
                """,
                Cancel
            )
        );
        Assert.Equal(
            "none",
            await look.ScalarAsync<string>(
                $"""
                select coalesce(string_agg(t.tgname, ', '), 'none')
                from pg_trigger t join pg_proc p on p.oid = t.tgfoid
                where t.tgrelid = 'operator.support_entry'::regclass and p.proowner = '{Roles.GuardOwner}'::regrole
                """,
                Cancel
            )
        );
    }
}
