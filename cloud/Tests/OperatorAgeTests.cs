using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;
using Holding = InfernoCloud.Tests.ClearAddressLockTests.Holding;

namespace InfernoCloud.Tests;

[Collection(DatabaseCollection.Name)]
public sealed class OperatorAgeTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    internal const string Kind = "operator's records past their ages";

    internal static readonly string[] Tables = ["operator_action", "operator_action_address", "operator_ceremony", "operator_session", "operator_enrolment"];

    private async Task<string> DeleteAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return (await new SystemDatabase(database).DeleteAgedOperatorRecordsAsync(Cancel)).ToString();
    }

    internal static async Task<Guid> OperatorAsync(NpgsqlConnection hand, string name = "Test operator", string? subject = null)
    {
        var id = Guid.CreateVersion7();
        await hand.RunAsync(
            "insert into operator.operator_account (id, name, iap_subject) values (@id, @name, nullif(@subject, ''))",
            Cancel, ("id", id), ("name", name), ("subject", subject ?? "")
        );
        return id;
    }

    // A record of the operator's, of the kind named, as the master tool and the command leave it, whose time that
    // its age is counted from was the given time ago, a day being 24 hours whatever the session's time zone (as
    // the function counts it): a session or an enrolment that expired then, a sign-in ceremony that expired then;
    // an action asked and never approved, its confirmation window ended then; an action approved then and never started, or
    // started then and never ended, each with its address; an action ended then, its address gone. Its id; an
    // action's address has the action's.
    internal static async Task<Guid> PlantAsync(NpgsqlConnection hand, Guid operatorId, string kind, string ago)
    {
        var id = Guid.CreateVersion7();
        var insert = kind switch
        {
            "session" => """
                insert into operator.operator_session (id, operator_id, token_hash, created_at, expires_at, is_iap)
                select @id, @operator, @hash, at - interval '10 minutes', at, true from ended
                """,
            "enrolment" => """
                insert into operator.operator_enrolment (id, operator_id, token_hash, replaces_keys, created_at, expires_at)
                select @id, @operator, @hash, false, at - interval '15 minutes', at from ended
                """,
            "ceremony" => """
                insert into operator.operator_ceremony (id, kind, state, created_at, expires_at)
                select @id, 'sign-in', '{}', at - interval '5 minutes', at from ended
                """,
            "asked" => """
                , action as (
                    insert into operator.operator_action (id, operator_id, session_id, kind, name, state, asked_at, confirmation_hash)
                    select @id, @operator, uuidv7(), 'make team', 'Example Team', '', at - interval '5 minutes', @hash from ended
                    returning id)
                insert into operator.operator_action_address (action_id, email, owner_name) select id, 'owner@example.com', 'Example Owner' from action
                """,
            "approved" => """
                , action as (
                    insert into operator.operator_action (id, operator_id, session_id, kind, name, state, asked_at,
                        iap_approved_at, confirmation_hash)
                    select @id, @operator, uuidv7(), 'make team', 'Example Team', '{}', at - interval '1 minute',
                        at, @hash from ended
                    returning id)
                insert into operator.operator_action_address (action_id, email, owner_name) select id, 'owner@example.com', 'Example Owner' from action
                """,
            "started" => """
                , action as (
                    insert into operator.operator_action (id, operator_id, session_id, kind, name, state, asked_at,
                        iap_approved_at, confirmation_hash, execution, started_at)
                    select @id, @operator, uuidv7(), 'support person add', 'Example Support', '{}', at - interval '1 minute',
                        at, @hash, 'operator-action-example', at from ended
                    returning id)
                insert into operator.operator_action_address (action_id, email) select id, 'support@example.com' from action
                """,
            "ended" => """
                insert into operator.operator_action (id, operator_id, session_id, kind, name, state, asked_at,
                    iap_approved_at, confirmation_hash, execution, started_at, ended_at, outcome)
                select @id, @operator, uuidv7(), 'make team', 'Example Team', '{}', at - interval '3 minutes',
                    at - interval '2 minutes', @hash, 'operator-action-example', at - interval '1 minute', at, 'make-team: made team.' from ended
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "no such record"),
        };
        await hand.RunAsync(
            $"""
            with ended as (select now() - extract(epoch from interval '{ago}') * interval '1 second' as at)
            {insert}
            """,
            Cancel,
            ("id", id),
            ("operator", operatorId),
            ("hash", HashOf(id))
        );
        return id;
    }

    internal static byte[] HashOf(Guid id) => System.Security.Cryptography.SHA256.HashData(id.ToByteArray());

    [Fact]
    public async Task EachRecordGoesAtItsAgeAndNoOther()
    {
        await World.DeployAsync(cluster, Cancel);
        await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        var rows = new List<(string Table, Guid Id)>();
        var deleted = 0;
        foreach (var removed in new[] { false, true })
        {
            var who = await OperatorAsync(look, removed ? "Removed operator" : "Live operator");
            if (removed)
            {
                await look.RunAsync("update operator.operator_account set removed_at = now() where id = @id", Cancel, ("id", who));
            }

            foreach (var kind in new[] { "ceremony", "enrolment" })
            {
                rows.Add(($"operator_{kind}", await PlantAsync(look, who, kind, "1 day 1 minute")));
                await PlantAsync(look, who, kind, "23 hours 59 minutes");
            }

            rows.Add(("operator_session", await PlantAsync(look, who, "session", "180 days 1 minute")));
            await PlantAsync(look, who, "session", "179 days 23 hours 59 minutes");

            // Never approved: its address goes at a day, its row at 180 days.
            rows.Add(("operator_action_address", await PlantAsync(look, who, "asked", "1 day 1 minute")));
            await PlantAsync(look, who, "asked", "23 hours 59 minutes");
            var asked = await PlantAsync(look, who, "asked", "180 days 1 minute");
            rows.Add(("operator_action_address", asked));
            rows.Add(("operator_action", asked));
            rows.Add(("operator_action_address", await PlantAsync(look, who, "asked", "179 days 23 hours 59 minutes")));

            foreach (var kind in new[] { "approved", "started" })
            {
                rows.Add(("operator_action_address", await PlantAsync(look, who, kind, "1 day 1 minute")));
                await PlantAsync(look, who, kind, "23 hours 59 minutes");
                var old = await PlantAsync(look, who, kind, "180 days 1 minute");
                rows.Add(("operator_action_address", old));
                rows.Add(("operator_action", old));
                rows.Add(("operator_action_address", await PlantAsync(look, who, kind, "179 days 23 hours 59 minutes")));
            }

            rows.Add(("operator_action", await PlantAsync(look, who, "ended", "180 days 1 minute")));
            await PlantAsync(look, who, "ended", "179 days 23 hours 59 minutes");
        }

        List<string> expected;
        await using (var undone = await look.BeginTransactionAsync(Cancel))
        {
            foreach (var (table, id) in rows)
            {
                var key = table == "operator_action_address" ? "action_id" : "id";
                deleted += await look.RunAsync($"delete from operator.{table} where {key} = @id", Cancel, ("id", id));
            }

            expected = await ClearAddressTests.EveryRowAsync(look);
            await undone.RollbackAsync(Cancel);
        }

        Assert.Equal(32, deleted);
        Assert.Equal($"{Kind}: 32 deleted, none left", await DeleteAsync());
        Assert.Equal(expected, await ClearAddressTests.EveryRowAsync(look));

        Assert.Equal($"{Kind}: 0 deleted, none left", await DeleteAsync());
        Assert.Equal(expected, await ClearAddressTests.EveryRowAsync(look));
    }

    [Theory]
    [InlineData("UTC")]
    [InlineData("America/New_York")]
    [InlineData("Australia/Sydney")]
    [InlineData("Europe/London")]
    public async Task NothingYoungerGoesWhateverTheSessionsZone(string zone)
    {
        await World.DeployAsync(cluster, Cancel);
        var under = new List<Guid>();
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            var who = await OperatorAsync(hand);
            foreach (var kind in new[] { "session", "ended" })
            {
                await PlantAsync(hand, who, kind, "180 days 30 minutes");
                under.Add(await PlantAsync(hand, who, kind, "179 days 23 hours 30 minutes"));
            }

            await PlantAsync(hand, who, "ceremony", "1 day 30 minutes");
            under.Add(await PlantAsync(hand, who, "ceremony", "23 hours 30 minutes"));
        }

        await using (var deleting = await Holding.BeginAsync(cluster, Logins.Jobs, SystemDatabase.Role))
        {
            await deleting.RunAsync($"set local time zone '{zone}'");
            Assert.Equal(3, await deleting.ScalarAsync<int>(SystemDatabase.ForgetOperatorRecords));
            await deleting.CommitAsync();
        }

        await using var look = cluster.AsSuperuser();
        var left = await look.ScalarAsync<Guid[]>(
            """
            select array_agg(id) from (
                select id from operator.operator_session union all select id from operator.operator_action
                union all select id from operator.operator_ceremony) r
            """,
            Cancel
        );
        Assert.Equal(under.Select(id => id.ToString()).Order(), left.Select(id => id.ToString()).Order());
    }

    [Fact]
    public async Task ARefusedDeletionIsToldAndTheNextRunDeletes()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var source = cluster.AsSuperuser();
        await using var look = await source.OpenConnectionAsync(Cancel);
        var who = await OperatorAsync(look);
        var ceremony = await PlantAsync(look, who, "ceremony", "2 days");
        var session = await PlantAsync(look, who, "session", "181 days");
        // A failure of the test's own: neither a wait nor a deadlock.
        await look.RunAsync(
            """
            create function public.refuse_a_session() returns trigger language plpgsql as $$ begin raise exception 'the test refuses this session'; end $$;
            create trigger refuse_a_session before delete on operator.operator_session for each row execute function public.refuse_a_session();
            """,
            Cancel
        );

        Assert.Equal(
            $"{Kind}: 0 deleted, then failed: the database refused (P0001 the test refuses this session)",
            await DeleteAsync()
        );
        const string Left = "select (select count(*) from operator.operator_ceremony where id = @c) + (select count(*) from operator.operator_session where id = @s)";
        Assert.Equal(2L, await look.ScalarAsync<long>(Left, Cancel, ("c", ceremony), ("s", session)));

        await look.RunAsync("drop trigger refuse_a_session on operator.operator_session; drop function public.refuse_a_session()", Cancel);
        Assert.Equal($"{Kind}: 2 deleted, none left", await DeleteAsync());
        Assert.Equal(0L, await look.ScalarAsync<long>(Left, Cancel, ("c", ceremony), ("s", session)));
    }

    [Fact]
    public async Task TheRunnersRoleRunsTheDeletionAndNothingElseOfTheRecords()
    {
        await World.DeployAsync(cluster, Cancel);
        Guid who;
        await using (var source = cluster.AsSuperuser())
        await using (var hand = await source.OpenConnectionAsync(Cancel))
        {
            who = await OperatorAsync(hand);
            await PlantAsync(hand, who, "session", "181 days");
            await PlantAsync(hand, who, "session", "1 minute");
            await PlantAsync(hand, who, "ended", "181 days");
            await PlantAsync(hand, who, "started", "1 minute");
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
                if (statement.Contains("@who", StringComparison.Ordinal))
                {
                    command.Parameters.AddWithValue("who", who);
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
        Assert.NotEmpty(others);
        string[] refused =
        [
            .. Tables.SelectMany(table => new[]
            {
                $"select from operator.{table}",
                $"select count(*) from operator.{table}",
                $"select * from operator.{table}",
                $"delete from operator.{table}",
                $"truncate operator.{table}",
            }),
            "select expires_at from operator.operator_session",
            "select token_hash from operator.operator_session",
            "select approved_at from operator.operator_action",
            "select email from operator.operator_action_address",
            "delete from operator.operator_session where operator_id = @who",
            "update operator.operator_session set expires_at = now() - interval '1 year'",
            "update operator.operator_action set ended_at = now() - interval '1 year'",
            "insert into operator.operator_ceremony (kind, state, expires_at, created_at) values ('sign-in', '{}', now(), now() - interval '5 minutes')",
            "select from operator.operator_account",
            "select from operator.operator_credential",
            .. others,
        ];
        foreach (var statement in refused)
        {
            Assert.True((await AsRole(statement)).Refused?.SqlState is PostgresErrorCodes.InsufficientPrivilege, statement);
        }

        Assert.Equal(2, (await AsRole(SystemDatabase.ForgetOperatorRecords, commit: true)).Answer);
        await using (var source = cluster.AsSuperuser())
        {
            Assert.Equal(
                "sessions 1, actions 1, addresses 1",
                await source.ScalarAsync<string>(
                    """
                    select 'sessions ' || (select count(*) from operator.operator_session) || ', actions '
                        || (select count(*) from operator.operator_action) || ', addresses ' || (select count(*) from operator.operator_action_address)
                    """,
                    Cancel
                )
            );
        }

        Assert.Equal(0, (await AsRole(SystemDatabase.ForgetOperatorRecords)).Answer);

        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsRole(SystemDatabase.ForgetOperatorRecords, role: false)).Refused?.SqlState);
    }

    [Fact]
    public async Task TheGuardOwnersDeleteIsTheDeletionsAlone()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "operator_forget",
            await look.ScalarAsync<string>(
                $"""
                select coalesce(string_agg(p.proname, ', ' order by p.proname), 'none')
                from pg_proc p
                where p.proowner = '{Roles.GuardOwner}'::regrole and p.prosrc ~* '\mdelete\s+from\s+operator\.operator_'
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
                where t.tgrelid = any(@tables::regclass[]) and p.proowner = '{Roles.GuardOwner}'::regrole
                """,
                Cancel,
                ("tables", Tables.Select(table => $"operator.{table}").ToArray())
            )
        );
    }
}
