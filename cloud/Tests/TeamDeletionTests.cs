using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// A team's mark for deletion as its owner moves it (#433, rulings 107 to 109; #434 B8; 0010):
/// the moves the registry's trigger allows, and to whom; the account page's list, the restore and
/// purge now through the sign-in service's routes, every row of every table read before and after;
/// every refusal, alike, changing nothing; the invitation of a marked team; and the support
/// reader's look at one during its 14 days.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class TeamDeletionTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<T> Look<T>(string sql, params (string, object)[] parameters)
    {
        await using var look = cluster.AsSuperuser();
        return await look.ScalarAsync<T>(sql, Cancel, parameters);
    }

    private async Task HandAsync(string sql, params (string, object)[] parameters)
    {
        await using var hand = cluster.AsSuperuser();
        await hand.RunAsync(sql, Cancel, parameters);
    }

    /// <summary>A pass planted in the database, the account's or a team's: the token the page would hold, made <paramref name="ago"/> before now.</summary>
    private async Task<string> PlantedPassAsync(Guid user, Guid? team = null, string ago = "0 seconds")
    {
        var pass = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        await HandAsync(
            """
            insert into account.page_pass (user_id, team_id, pass_hash, created_at, expires_at)
            values (@user, @team, @hash, now() - cast(@ago as interval), now() - cast(@ago as interval) + interval '5 minutes')
            """,
            ("user", user),
            ("team", team is { } given ? given : (object)DBNull.Value),
            ("hash", SHA256.HashData(Base64Url.DecodeFromChars(pass))),
            ("ago", ago)
        );
        return pass;
    }

    /// <summary>Every row of every table of ours, each as the JSON of the whole row, by table.</summary>
    private async Task<Dictionary<string, HashSet<string>>> EveryRowAsync()
    {
        await using var look = cluster.AsSuperuser();
        var tables = await look.ScalarAsync<string[]>(
            """
            select array_agg(format('%I.%I', n.nspname, c.relname) order by n.nspname, c.relname)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where c.relkind in ('r', 'p') and n.nspname not in ('pg_catalog', 'information_schema') and n.nspname not like 'pg\_%'
            """,
            Cancel
        );
        var rows = new Dictionary<string, HashSet<string>>();
        foreach (var table in tables)
        {
            rows[table] = [.. await look.ScalarAsync<string[]>($"select coalesce(array_agg(to_jsonb(t)::text), '{{}}') from {table} t", Cancel)];
        }

        return rows;
    }

    /// <summary>The rows of <paramref name="from"/> that <paramref name="to"/> does not have, each with its table.</summary>
    private static List<(string Table, JsonObject Row)> Missing(Dictionary<string, HashSet<string>> from, Dictionary<string, HashSet<string>> to) =>
        [.. from.SelectMany(table => table.Value.Except(to[table.Key]).Select(row => (table.Key, JsonNode.Parse(row)!.AsObject())))];

    private static string? Text(JsonObject row, string column) => row[column]?.GetValue<string>();

    private static string Pass(string pass) => new JsonObject { ["pass"] = pass }.ToJsonString();

    private static string Restore(string pass, Guid team) => new JsonObject { ["pass"] = pass, ["team"] = team.ToString("D") }.ToJsonString();

    private static string PurgeNow(string pass, Guid team, string name) =>
        new JsonObject { ["pass"] = pass, ["team"] = team.ToString("D"), ["name"] = name }.ToJsonString();

    // --- The registry's trigger --------------------------------------------------------------------

    /// <summary>The team's row as a case starts from: its status, and its mark, with the 14 days running or over.</summary>
    private enum From
    {
        Active,
        Suspended,
        Deleted,
        DeletedOver,
        Purging,
    }

    private static string Planted(From from) =>
        from switch
        {
            From.Active => "status = 'active', deleted_at = null, purge_after = null, deleted_by = null",
            From.Suspended => "status = 'suspended', deleted_at = null, purge_after = null, deleted_by = null",
            From.Deleted => "status = 'deleted', deleted_at = now() - interval '1 day', purge_after = now() + interval '13 days', deleted_by = @owner",
            From.DeletedOver => "status = 'deleted', deleted_at = now() - interval '15 days', purge_after = now() - interval '1 day', deleted_by = @owner",
            From.Purging => "status = 'purging', deleted_at = now() - interval '15 days', purge_after = now() - interval '1 day', deleted_by = @owner",
            _ => throw new ArgumentOutOfRangeException(nameof(from)),
        };

    /// <summary>
    /// Each change of the registry's row, from each start, by each role that can write it: what
    /// the trigger (or the rights) say. The sign-in service alone moves a mark, and only by the
    /// three moves (marked now for 14 days; restored while they run; brought to now while they
    /// run), but the job runner's claim (deleted to purging once they are over), which is all the
    /// runner may change of the row; nobody, the superuser included, moves one otherwise, or writes
    /// a marked row's other columns; a row is never marked half, nor made marked; and a status that
    /// is not a mark is changed as before, but by the job runner.
    /// </summary>
    private static readonly (string Role, From From, string Change, string Expected)[] Moves =
    [
        (Roles.SignIn, From.Active, "status = 'deleted', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC', deleted_by = @owner", "moved"),
        (Roles.SignIn, From.Active, "status = 'deleted', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC'", "moved"),
        (Roles.SignIn, From.Active, "status = 'deleted', deleted_at = now(), purge_after = now() + interval '13 days', deleted_by = @owner", "not a move"),
        (Roles.SignIn, From.Active, "status = 'deleted', deleted_at = now() - interval '1 hour', purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC'", "not a move"),
        (Roles.SignIn, From.Active, "status = 'deleted'", "half marked"),
        (Roles.SignIn, From.Active, "status = 'purging', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC'", "not a move"),
        (Roles.SignIn, From.Active, "status = 'suspended'", "not a move"),
        (Roles.SignIn, From.Suspended, "status = 'active'", "not a move"),
        (Roles.SignIn, From.Active, "deleted_by = @owner", "half marked"),
        (Roles.SignIn, From.Suspended, "status = 'deleted', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC'", "not a move"),
        (Roles.SignIn, From.Deleted, "status = 'active', deleted_at = null, purge_after = null, deleted_by = null", "moved"),
        (Roles.SignIn, From.Deleted, "status = 'active'", "half marked"),
        (Roles.SignIn, From.Deleted, "purge_after = now()", "moved"),
        (Roles.SignIn, From.Deleted, "purge_after = now() + interval '1 minute'", "not a move"),
        (Roles.SignIn, From.Deleted, "purge_after = now(), deleted_by = null", "not a move"),
        (Roles.SignIn, From.Deleted, "deleted_at = now()", "not a move"),
        (Roles.SignIn, From.Deleted, "status = 'purging'", "not a move"),
        (Roles.SignIn, From.Deleted, "status = 'suspended', deleted_at = null, purge_after = null, deleted_by = null", "not a move"),
        (Roles.SignIn, From.DeletedOver, "status = 'active', deleted_at = null, purge_after = null, deleted_by = null", "not a move"),
        (Roles.SignIn, From.DeletedOver, "purge_after = now()", "not a move"),
        (Roles.SignIn, From.DeletedOver, "status = 'purging'", "not a move"),
        (Roles.SignIn, From.Purging, "status = 'active', deleted_at = null, purge_after = null, deleted_by = null", "not a move"),
        (Roles.SignIn, From.Purging, "status = 'deleted'", "not a move"),
        (Roles.SignIn, From.Purging, "purge_after = now()", "not a move"),
        ("superuser", From.Active, "status = 'deleted', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC'", "not a move"),
        ("superuser", From.Active, "status = 'suspended', status_reason = 'unpaid'", "moved"),
        ("superuser", From.Suspended, "status = 'active', status_reason = null", "moved"),
        ("superuser", From.Active, "name = 'renamed'", "moved"),
        ("superuser", From.Deleted, "status = 'active', deleted_at = null, purge_after = null, deleted_by = null", "not a move"),
        ("superuser", From.Deleted, "name = 'renamed'", "not a move"),
        ("superuser", From.Deleted, "status_reason = 'a reason'", "not a move"),
        ("superuser", From.DeletedOver, "status = 'purging'", "not a move"),
        ("superuser", From.Purging, "status = 'archived', deleted_at = null, purge_after = null, deleted_by = null", "not a move"),
        (Roles.Team, From.Active, "status = 'deleted', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC'", "no right"),
        (Roles.Support, From.Deleted, "status = 'active', deleted_at = null, purge_after = null, deleted_by = null", "no right"),
        (Roles.Migrator, From.Deleted, "purge_after = now()", "not a move"),
        // The job runner's one move, the purge's claim, once the 14 days are over, and nothing else.
        (Roles.System, From.DeletedOver, "status = 'purging'", "moved"),
        (Roles.System, From.Deleted, "status = 'purging'", "not a move"),
        (Roles.System, From.Active, "status = 'purging'", "half marked"),
        (Roles.System, From.Active, "status = 'suspended'", "not a move"),
        (Roles.System, From.Suspended, "status = 'active'", "not a move"),
        (Roles.System, From.DeletedOver, "status = 'active'", "half marked"),
        (Roles.System, From.DeletedOver, "status = 'deleted'", "not a move"),
        (Roles.System, From.Purging, "status = 'deleted'", "not a move"),
        (Roles.System, From.Purging, "status = 'purging'", "not a move"),
        (Roles.System, From.DeletedOver, "status = 'purging', purge_after = now()", "no right"),
        (Roles.System, From.Deleted, "deleted_by = null", "no right"),
    ];

    /// <summary>The change, in a transaction rolled back, from the start given: what came of it.</summary>
    private static async Task<string> TryAsync(NpgsqlConnection connection, Guid team, Guid owner, string role, From from, string change)
    {
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        await connection.RunAsync("set local session_replication_role = replica", Cancel);
        await connection.RunAsync($"update operator.team set {Planted(from)} where id = @team", Cancel, ("team", team), ("owner", owner));
        await connection.RunAsync("set local session_replication_role = origin", Cancel);
        if (role != "superuser")
        {
            await connection.RunAsync($"set local role {role}", Cancel);
        }

        try
        {
            var changed = await connection.RunAsync($"update operator.team set {change} where id = @team", Cancel, ("team", team), ("owner", owner));
            return changed == 1 ? "moved" : $"{changed} rows";
        }
        catch (PostgresException refused)
        {
            return (refused.SqlState, refused.MessageText) switch
            {
                (PostgresErrorCodes.InsufficientPrivilege, var text) when text.EndsWith("is not a move of a mark", StringComparison.Ordinal) => "not a move",
                (PostgresErrorCodes.InsufficientPrivilege, var text) when text.StartsWith("permission denied", StringComparison.Ordinal) => "no right",
                (PostgresErrorCodes.CheckViolation, var text) when text.Contains("has its mark and its purge", StringComparison.Ordinal)
                    || text.Contains("not marked has no mark", StringComparison.Ordinal) => "half marked",
                var (state, text) => $"{state}: {text}",
            };
        }
        finally
        {
            await transaction.RollbackAsync(Cancel);
        }
    }

    [Fact]
    public async Task OnlyTheSignInServiceMovesAMarkByItsThreeMovesAndTheJobRunnerClaimsOne()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var look = cluster.AsSuperuser();
        await using var connection = await look.OpenConnectionAsync(Cancel);
        var found = new List<string>();
        foreach (var (role, from, change, expected) in Moves)
        {
            var came = await TryAsync(connection, alpha.Team, alpha.User, role, from, change);
            if (came != expected)
            {
                found.Add($"{role}, from {from}, set {change}: {came}, not {expected}");
            }
        }

        Assert.Empty(found);
        Assert.Equal("active", await Look<string>("select status || coalesce(deleted_at::text, '') from operator.team where id = @id", ("id", alpha.Team)));
    }

    /// <summary>A team is made unmarked, by the sign-in service and by the superuser alike: a marked row is never inserted.</summary>
    [Theory]
    [InlineData("deleted", "now()", "(now() at time zone 'UTC' + interval '14 days') at time zone 'UTC'", "a team is made unmarked")]
    [InlineData("purging", "now()", "(now() at time zone 'UTC' + interval '14 days') at time zone 'UTC'", "a team is made unmarked")]
    [InlineData("deleted", "null", "(now() at time zone 'UTC' + interval '14 days') at time zone 'UTC'", "a marked team has its mark and its purge")]
    [InlineData("deleted", "now()", "now() - interval '1 day'", "a marked team has its mark and its purge")]
    [InlineData("active", "now()", "null", "a team that is not marked has no mark")]
    public async Task AMarkedTeamIsNeverMade(string status, string deletedAt, string purgeAfter, string why)
    {
        await World.DeployAsync(cluster, Cancel);
        foreach (var role in new[] { Roles.SignIn, "superuser" })
        {
            await using var look = cluster.AsSuperuser();
            await using var connection = await look.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            if (role != "superuser")
            {
                await connection.RunAsync($"set local role {role}", Cancel);
            }

            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                connection.RunAsync(
                    $"insert into operator.team (id, name, status, deleted_at, purge_after) values (uuidv7(), 'made marked', @status, {deletedAt}, {purgeAfter})",
                    Cancel,
                    ("status", status)
                )
            );
            Assert.Equal((PostgresErrorCodes.CheckViolation, true), (refused.SqlState, refused.MessageText.Contains(why, StringComparison.Ordinal)));
        }
    }

    // --- The account page's list, the restore and purge now ----------------------------------------

    /// <summary>
    /// The guard's status rule (ruling 109): an active team admits every live membership; a team
    /// being deleted, while its 14 days run, a live support membership alone, its transaction made
    /// read-only before anything is done in it, so it reads the team's rows, writes none and leaves
    /// the sign-in's last use where it was; every other status nobody, the owner included.
    /// </summary>
    [Theory]
    [InlineData("active", true, true)]
    [InlineData("marked, its 14 days running", false, true)]
    [InlineData("its purge brought to now", false, false)]
    [InlineData("its 14 days over", false, false)]
    [InlineData("taken for the purge", false, false)]
    [InlineData("suspended", false, false)]
    public async Task ATeamBeingDeletedAdmitsASupportMembershipAloneToReadDuringIts14Days(string state, bool owner, bool support)
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (membership, user) = await World.AddMemberAsync(cluster, alpha, "A support person", "viewer", Cancel);
        await HandAsync(
            "update team.membership set support_reason = 'Looking into a report from the team', ends_at = created_at + interval '24 hours' where id = @id",
            ("id", membership)
        );
        var helps = await World.SignInAsync(cluster, alpha.Team, user, Cancel);
        await HandAsync("update account.sign_in_use set last_seen_at = now() - interval '2 days'");
        switch (state)
        {
            case "marked, its 14 days running":
                await MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
                break;
            case "its purge brought to now":
                await MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
                await World.AsSignInAsync(
                    cluster,
                    async connection =>
                        Assert.Equal(1, await connection.RunAsync("update operator.team set purge_after = now() where id = @team", Cancel, ("team", alpha.Team))),
                    Cancel
                );
                break;
            case "its 14 days over":
                await PlantAsync(cluster, alpha.Team, "deleted", Cancel);
                break;
            case "taken for the purge":
                await PlantAsync(cluster, alpha.Team, "purging", Cancel);
                break;
            case "suspended":
                await HandAsync("update operator.team set status = 'suspended', status_reason = 'unpaid' where id = @team", ("team", alpha.Team));
                break;
        }

        foreach (var (who, hash, admitted) in new[] { ("the owner", alpha.Hash, owner), ("the support membership", helps, support) })
        {
            await using var database = cluster.As(TestCluster.Logins.Server, errorDetail: true);
            await using var connection = await database.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            if (!admitted)
            {
                var refused = await Assert.ThrowsAsync<PostgresException>(() => World.EnterAsync(connection, hash, Cancel));
                Assert.True((refused.SqlState, refused.MessageText) == ("28000", "guard: refused"), $"{state}, {who}: {refused.MessageText}");
                continue;
            }

            await World.EnterAsync(connection, hash, Cancel);
            Assert.Equal(2L, await connection.ScalarAsync<long>("select count(*) from team.person", Cancel));
            if (state == "active")
            {
                Assert.Equal(2, await connection.RunAsync("update team.person set name = name", Cancel));
                continue;
            }

            Assert.Equal("on", await connection.ScalarAsync<string>("select current_setting('transaction_read_only')", Cancel));
            await transaction.CommitAsync(Cancel);
            await using var again = await connection.BeginTransactionAsync(Cancel);
            await World.EnterAsync(connection, hash, Cancel);
            var written = await Assert.ThrowsAsync<PostgresException>(() => connection.RunAsync("update team.person set name = name", Cancel));
            Assert.Equal(PostgresErrorCodes.ReadOnlySqlTransaction, written.SqlState);
        }

        Assert.True(
            await Look<bool>("select bool_and(last_seen_at < now() - interval '1 day') from account.sign_in_use u join account.sign_in s on s.id = u.sign_in_id where s.user_id = @user", ("user", user)),
            "the last use of a support membership's sign-in to a team being deleted is not moved"
        );
    }

    /// <summary>
    /// The 14 days of a mark are counted in UTC, by the statement and by the trigger alike, so a
    /// mark is the same in a session of any zone: UTC; Los Angeles today; and a zone with Los
    /// Angeles's offsets whose clocks go forward 7 days from now (a POSIX rule the test sets), where
    /// 14 days of the session's clock are an hour short of 14 days of UTC. The mark is made, the
    /// purge 14 days of UTC after it.
    /// </summary>
    [Theory]
    [InlineData("UTC")]
    [InlineData("America/Los_Angeles")]
    [InlineData("Los Angeles's offsets, its clocks forward 7 days from now")]
    public async Task AMarkIsFourteenDaysOfUtcInASessionOfAnyZone(string zone)
    {
        var crossing = zone.StartsWith("Los Angeles's offsets", StringComparison.Ordinal);
        if (crossing)
        {
            // Jn counts the days of a year 1 to 365, never 29 February: a day early or late in a leap
            // year is still inside the 14 days.
            var forward = Math.Min(DateTime.UtcNow.AddDays(7).DayOfYear, 365);
            zone = $"PST8PDT,J{forward},J{(forward + 179) % 365 + 1}";
        }

        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.AsSignInAsync(
            cluster,
            async connection =>
            {
                await connection.RunAsync($"set local time zone '{zone}'", Cancel);
                // The session's own 14 days differ from UTC's where its clocks change within them.
                Assert.Equal(
                    crossing,
                    await connection.ScalarAsync<bool>("select now() + interval '14 days' <> (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC'", Cancel)
                );
                Assert.Equal(
                    1,
                    await connection.RunAsync(
                        $"update operator.team set status = 'deleted', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC', deleted_by = @by where id = @team",
                        Cancel,
                        ("team", alpha.Team),
                        ("by", alpha.User)
                    )
                );
            },
            Cancel
        );

        Assert.Equal(
            "deleted, 1209600 seconds",
            await Look<string>("select format('%s, %s seconds', status, extract(epoch from purge_after - deleted_at)::bigint) from operator.team where id = @team", ("team", alpha.Team))
        );
    }

    /// <summary>
    /// Every move of a mark leaves the team's audit row, one per move, written by the registry's
    /// trigger whatever statement made it: bare updates by the sign-in service's role, with no actor
    /// named, are named as that role; with the actor named, the actor. A change by hand that moves no
    /// mark (a suspension, a name) leaves none.
    /// </summary>
    [Fact]
    public async Task EveryMoveOfAMarkLeavesOneAuditRowByTheRegistrysTrigger()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        async Task AsSignIn(string sql, Guid? actor = null) =>
            await World.AsSignInAsync(
                cluster,
                async connection =>
                {
                    if (actor is { } named)
                    {
                        await connection.RunAsync("select set_config('audit.actor_kind', 'user', true), set_config('audit.actor_id', @id, true)", Cancel, ("id", named.ToString("D")));
                    }

                    Assert.Equal(1, await connection.RunAsync(sql, Cancel, ("team", alpha.Team), ("by", alpha.User)));
                },
                Cancel
            );
        const string mark = "update operator.team set status = 'deleted', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC', deleted_by = @by where id = @team";
        const string restore = "update operator.team set status = 'active', deleted_at = null, purge_after = null, deleted_by = null where id = @team";
        const string purgeNow = "update operator.team set purge_after = now() where id = @team";

        await HandAsync("update operator.team set status = 'suspended', status_reason = 'unpaid' where id = @team", ("team", alpha.Team));
        await HandAsync("update operator.team set status = 'active', status_reason = null, name = 'alpha' where id = @team", ("team", alpha.Team));
        await AsSignIn(mark);
        await AsSignIn(restore);
        await AsSignIn(mark, alpha.User);
        await AsSignIn(purgeNow, alpha.User);

        var rows = await Look<string>(
            """
            select string_agg(format('%s %s %s | %s', action, actor_kind, coalesce(actor_id::text, '-'), split_part(detail, ',', 1)), E'\n' order by id)
            from team.audit_outbox
            where target_kind = 'team' and team_id = any (@teams)
              and action in ('team marked for deletion', 'team restored', 'team to be purged now', 'team mark changed')
            """,
            ("teams", new[] { alpha.Team, bravo.Team })
        );
        Assert.Equal(
            string.Join(
                "\n",
                $"team marked for deletion database role {Roles.SignIn} - | status active to deleted",
                $"team restored database role {Roles.SignIn} - | status deleted to active",
                $"team marked for deletion user {alpha.User} | status active to deleted",
                $"team to be purged now user {alpha.User} | status deleted to deleted"
            ),
            rows
        );
        Assert.Equal(
            $"by {alpha.User}",
            await Look<string>(
                "select split_part(detail, ', ', 4) from team.audit_outbox where team_id = @team and action = 'team to be purged now'",
                ("team", alpha.Team)
            )
        );
    }

    /// <summary>The team marked, as the sign-in service's role marks it: now, purged 14 days on.</summary>
    internal static Task MarkAsync(TestCluster cluster, Guid team, Guid by, CancellationToken cancel) =>
        World.AsSignInAsync(
            cluster,
            async connection =>
                Assert.Equal(
                    1,
                    await connection.RunAsync(
                        """
                        update operator.team set status = 'deleted', deleted_at = now(), purge_after = (now() at time zone 'UTC' + interval '14 days') at time zone 'UTC', deleted_by = @by
                        where id = @team and status = 'active'
                        """,
                        cancel,
                        ("team", team),
                        ("by", by)
                    )
                ),
            cancel
        );

    /// <summary>The team's row planted as the trigger would not let it be moved to: its 14 days over, or taken for the purge.</summary>
    internal static async Task PlantAsync(TestCluster cluster, Guid team, string status, CancellationToken cancel)
    {
        await using var look = cluster.AsSuperuser();
        await using var connection = await look.OpenConnectionAsync(cancel);
        await using var transaction = await connection.BeginTransactionAsync(cancel);
        await connection.RunAsync("set local session_replication_role = replica", cancel);
        await connection.RunAsync(
            """
            update operator.team set status = @status, deleted_at = now() - interval '15 days', purge_after = now() - interval '1 day',
                deleted_by = (select user_id from team.membership where team_id = @team and role = 'owner')
            where id = @team
            """,
            cancel,
            ("team", team),
            ("status", status)
        );
        await transaction.CommitAsync(cancel);
    }

    /// <summary>
    /// The owner's account page lists the team it is deleting, with when it was marked and when its
    /// 14 days end, and nothing of a team it does not own or that is not marked; the restore then
    /// changes the registry's row and writes the team's audit row and the account's event, and no
    /// other row of any table: the team is active again, its mark empty, and listed no more.
    /// </summary>
    [Fact]
    public async Task TheOwnerRestoresAMarkedTeamAndNothingElseChanges()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        await World.JoinAsync(cluster, charlie.Team, alpha.User, "Ada Owner", "admin", Cancel);
        await World.JoinAsync(cluster, bravo.Team, alpha.User, "Ada Owner", "driver", Cancel);
        await MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        await MarkAsync(cluster, charlie.Team, charlie.User, Cancel);
        var pass = await PlantedPassAsync(alpha.User);

        var listed = await site.PostAsync(SignInApi.TeamsDeletingPath, Pass(pass));
        Assert.Equal((HttpStatusCode.OK, true), (listed.Status, listed.NoStore));
        var only = Assert.Single(JsonNode.Parse(listed.Body)!["teams"]!.AsArray())!.AsObject();
        Assert.Equal(
            (alpha.Team.ToString("D"), "alpha", "deleted"),
            (only["team"]!.GetValue<string>(), only["name"]!.GetValue<string>(), only["status"]!.GetValue<string>())
        );
        var (deletedAt, purgeAfter) = (only["deletedAt"]!.GetValue<DateTimeOffset>(), only["purgeAfter"]!.GetValue<DateTimeOffset>());
        Assert.Equal(TimeSpan.FromDays(14), purgeAfter - deletedAt);
        Assert.InRange(deletedAt, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(1));

        var before = await EveryRowAsync();
        var mark = site.Log.Lines.Count;
        var restored = await site.PostAsync(SignInApi.RestoreTeamPath, Restore(pass, alpha.Team));

        Assert.Equal((HttpStatusCode.OK, """{"done":true}""", true), (restored.Status, restored.Body, restored.NoStore));
        Assert.Equal([$"Information: Team {alpha.Team} was restored by its owner, account {alpha.User}."], site.Log.Since(mark));
        var after = await EveryRowAsync();
        var (gone, came) = (Missing(before, after), Missing(after, before));
        var was = Assert.Single(gone).Row;
        Assert.Equal($"operator.team {alpha.Team} deleted by {alpha.User}", $"{gone[0].Table} {Text(was, "id")} {Text(was, "status")} by {Text(was, "deleted_by")}");
        Assert.Equal(["account.user_security_event", "operator.team", "team.audit_outbox"], came.Select(each => each.Table).Order(StringComparer.Ordinal));
        var now = came.Single(each => each.Table == "operator.team").Row;
        Assert.Equal("active, no mark", $"{Text(now, "status")}, {Text(now, "deleted_at") ?? Text(now, "purge_after") ?? Text(now, "deleted_by") ?? "no mark"}");
        foreach (var column in new[] { "status", "deleted_at", "purge_after", "deleted_by" })
        {
            was.Remove(column);
            now.Remove(column);
        }

        Assert.Equal(was.ToJsonString(), now.ToJsonString());
        var audit = came.Single(each => each.Table == "team.audit_outbox").Row;
        Assert.Equal(
            $"{alpha.Team} user {alpha.User}: team restored team {alpha.Team}",
            $"{Text(audit, "team_id")} {Text(audit, "actor_kind")} {Text(audit, "actor_id")}: {Text(audit, "action")} {Text(audit, "target_kind")} {Text(audit, "target_id")}"
        );
        var recorded = came.Single(each => each.Table == "account.user_security_event").Row;
        Assert.Equal((alpha.User.ToString("D"), "team restored"), (Text(recorded, "user_id"), Text(recorded, "kind")));

        Assert.Equal("""{"teams":[]}""", (await site.PostAsync(SignInApi.TeamsDeletingPath, Pass(pass))).Body);
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.RestoreTeamPath, Restore(pass, alpha.Team))).Status);
    }

    /// <summary>
    /// Purge now, its name typed as the registry has it: the team stays marked, its purge brought to
    /// now, the rest of its row as it was, with the team's audit row and the account's event, and
    /// no other row of any table changed. After it the team cannot be restored: its 14 days are over.
    /// </summary>
    [Fact]
    public async Task TheOwnerPurgesAMarkedTeamNowAndCannotRestoreIt()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        var pass = await PlantedPassAsync(alpha.User);

        var before = await EveryRowAsync();
        var mark = site.Log.Lines.Count;
        var purged = await site.PostAsync(SignInApi.PurgeTeamNowPath, PurgeNow(pass, alpha.Team, "alpha"));

        Assert.Equal((HttpStatusCode.OK, """{"done":true}"""), (purged.Status, purged.Body));
        Assert.Equal(
            [$"Information: Team {alpha.Team} is to be purged at the job runner's next run, asked by its owner, account {alpha.User}."],
            site.Log.Since(mark)
        );
        var after = await EveryRowAsync();
        var (gone, came) = (Missing(before, after), Missing(after, before));
        Assert.Equal(["operator.team"], gone.Select(each => each.Table));
        Assert.Equal(["account.user_security_event", "operator.team", "team.audit_outbox"], came.Select(each => each.Table).Order(StringComparer.Ordinal));
        var (was, now) = (gone[0].Row, came.Single(each => each.Table == "operator.team").Row);
        Assert.True(DateTimeOffset.Parse(Text(now, "purge_after")!) < DateTimeOffset.Parse(Text(was, "purge_after")!));
        Assert.True(DateTimeOffset.Parse(Text(now, "purge_after")!) <= DateTimeOffset.UtcNow);
        was.Remove("purge_after");
        now.Remove("purge_after");
        Assert.Equal(was.ToJsonString(), now.ToJsonString());
        var audit = came.Single(each => each.Table == "team.audit_outbox").Row;
        Assert.Equal(
            $"{alpha.Team} user {alpha.User}: team to be purged now team {alpha.Team}",
            $"{Text(audit, "team_id")} {Text(audit, "actor_kind")} {Text(audit, "actor_id")}: {Text(audit, "action")} {Text(audit, "target_kind")} {Text(audit, "target_id")}"
        );
        Assert.Equal("team to be purged", Text(came.Single(each => each.Table == "account.user_security_event").Row, "kind"));

        mark = site.Log.Lines.Count;
        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync(SignInApi.RestoreTeamPath, Restore(pass, alpha.Team))).Status);
        Assert.Contains(site.Log.Since(mark), line => line.Contains("restore", StringComparison.Ordinal) && line.Contains("its 14 days over", StringComparison.Ordinal));
        Assert.Equal("deleted", await Look<string>("select status from operator.team where id = @id", ("id", alpha.Team)));
    }

    /// <summary>
    /// Refused alike, with the one answer, its reason in the log, and every row of every table as it
    /// was: a pass made three minutes before (both steps take the passkey again), a team's pass,
    /// another account's pass (an admin of the team, the owner of another), a team that is active,
    /// one past its 14 days, one taken for the purge, one that is not in the registry, a name that
    /// is not the team's, and a body that is not the route's.
    /// </summary>
    [Fact]
    public async Task EveryOtherRestoreOrPurgeNowIsRefusedAlikeAndChangesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var over = await World.MakeTeamAsync(cluster, "over", Cancel);
        var purging = await World.MakeTeamAsync(cluster, "purging", Cancel);
        var (_, admin) = await World.AddMemberAsync(cluster, alpha, "Dee Admin", "admin", Cancel);
        await MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        await PlantAsync(cluster, over.Team, "deleted", Cancel);
        await PlantAsync(cluster, purging.Team, "purging", Cancel);
        var fresh = await PlantedPassAsync(alpha.User);
        var (overs, purgings) = (await PlantedPassAsync(over.User), await PlantedPassAsync(purging.User));
        (string What, string Path, string Body, string Why)[] refusals =
        [
            ("a pass made three minutes before", SignInApi.RestoreTeamPath, Restore(await PlantedPassAsync(alpha.User, ago: "3 minutes"), alpha.Team), "the pass was not made within the last two minutes"),
            ("a pass made three minutes before", SignInApi.PurgeTeamNowPath, PurgeNow(await PlantedPassAsync(alpha.User, ago: "3 minutes"), alpha.Team, "alpha"), "the pass was not made within the last two minutes"),
            ("a team's pass", SignInApi.RestoreTeamPath, Restore(await PlantedPassAsync(alpha.User, alpha.Team), alpha.Team), "the pass is not an account's pass that is unexpired"),
            ("an admin's pass", SignInApi.RestoreTeamPath, Restore(await PlantedPassAsync(admin), alpha.Team), "the account is not the team's owner"),
            ("an admin's pass", SignInApi.PurgeTeamNowPath, PurgeNow(await PlantedPassAsync(admin), alpha.Team, "alpha"), "the account is not the team's owner"),
            ("another team's owner", SignInApi.RestoreTeamPath, Restore(await PlantedPassAsync(bravo.User), alpha.Team), "the account is not the team's owner"),
            ("an active team", SignInApi.RestoreTeamPath, Restore(await PlantedPassAsync(bravo.User), bravo.Team), "the team is active"),
            ("an active team", SignInApi.PurgeTeamNowPath, PurgeNow(await PlantedPassAsync(bravo.User), bravo.Team, "bravo"), "the team is active"),
            ("a team past its 14 days", SignInApi.RestoreTeamPath, Restore(overs, over.Team), "the team is deleted, its 14 days over"),
            ("a team past its 14 days", SignInApi.PurgeTeamNowPath, PurgeNow(overs, over.Team, "over"), "the team is deleted, its 14 days over"),
            ("a team taken for the purge", SignInApi.RestoreTeamPath, Restore(purgings, purging.Team), "the team is purging"),
            ("a team taken for the purge", SignInApi.PurgeTeamNowPath, PurgeNow(purgings, purging.Team, "purging"), "the team is purging"),
            ("no team", SignInApi.RestoreTeamPath, Restore(fresh, Guid.CreateVersion7()), "no team in the registry has the id"),
            ("the name capitalised", SignInApi.PurgeTeamNowPath, PurgeNow(fresh, alpha.Team, "Alpha"), "the name typed is not the team's"),
            ("the name with a space", SignInApi.PurgeTeamNowPath, PurgeNow(fresh, alpha.Team, "alpha "), "the name typed is not the team's"),
            ("no name", SignInApi.PurgeTeamNowPath, PurgeNow(fresh, alpha.Team, ""), "the name typed is not the team's"),
            ("no name at all", SignInApi.PurgeTeamNowPath, Restore(fresh, alpha.Team), "the body is not the route's JSON"),
            ("a name to restore", SignInApi.RestoreTeamPath, PurgeNow(fresh, alpha.Team, "alpha"), "the body is not the route's JSON"),
            ("a pass that is no pass", SignInApi.RestoreTeamPath, Restore("not-a-pass", alpha.Team), "the pass is not 32 bytes in base64url"),
            ("a pass of no account", SignInApi.TeamsDeletingPath, Pass(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))), "the pass is not an account's pass that is unexpired"),
        ];
        var before = await EveryRowAsync();

        foreach (var (what, path, body, why) in refusals)
        {
            var mark = site.Log.Lines.Count;
            var answer = await site.PostAsync(path, body);
            Assert.True(answer.Status == HttpStatusCode.BadRequest, $"{what}: {answer.Status}");
            Assert.Equal(Answer.RefusedBody, answer.Body);
            Assert.True(
                site.Log.Since(mark).Any(line => line.Contains(why, StringComparison.Ordinal)),
                $"{what}: the log has no refusal for {why}: {string.Join(" | ", site.Log.Since(mark))}"
            );
        }

        var after = await EveryRowAsync();
        Assert.Empty(Missing(before, after));
        Assert.Empty(Missing(after, before));
    }

    // --- What else meets a marked team -----------------------------------------------------------

    /// <summary>
    /// An invitation of a marked team (#433, ruling 107): its link opens to "cannot be joined now",
    /// writing nothing; one opened before the mark is not accepted after it, and leaves the
    /// invitation pending and no account; once restored, the team's link opens as before.
    /// </summary>
    [Fact]
    public async Task AMarkedTeamsInvitationCannotBeOpenedNorAccepted()
    {
        await World.DeployAsync(cluster, Cancel);
        await using var site = new SignInSite(cluster);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var (token, invitation) = (InvitationLink.NewToken(), Guid.CreateVersion7());
        const string address = "dee@example.com";
        await HandAsync(
            """
            insert into team.person (team_id, id, name) values (@team, @person, 'Dee Driver');
            insert into team.invitation (team_id, id, email, role, person_id, invited_by, token_hash, expires_at)
            values (@team, @id, @email, 'driver', @person, @by, @hash, now() + interval '7 days')
            """,
            ("team", alpha.Team),
            ("person", Guid.CreateVersion7()),
            ("id", invitation),
            ("email", address),
            ("by", alpha.Person),
            ("hash", InvitationLink.HashOf(token))
        );
        var link = new InvitationLink(alpha.Team, token);
        var key = new SoftAuthenticator();
        var opened = await site.OpenAsync(link);
        Assert.Equal(HttpStatusCode.OK, opened.Status);

        await MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        var before = await EveryRowAsync();
        var closed = await site.OpenAsync(link);
        Assert.Equal((HttpStatusCode.OK, """{"teamDeleting":true}"""), (closed.Status, closed.Body));
        var after = await EveryRowAsync();
        Assert.Empty(Missing(before, after));
        Assert.Empty(Missing(after, before));

        var accepted = await site.AcceptAsync(link, opened.Ceremony, key.Register(opened.Options, SignInSite.Origin), World.Adult);
        Assert.Equal((HttpStatusCode.BadRequest, Answer.RefusedBody), (accepted.Status, accepted.Body));
        Assert.Equal(
            "pending, accounts 0",
            await Look<string>(
                """
                select format('%s, accounts %s',
                    (select case when accepted_at is null and revoked_at is null and email is not null then 'pending' else 'closed' end from team.invitation where id = @id),
                    (select count(*) from account.user_account where email = @email))
                """,
                ("id", invitation),
                ("email", address)
            )
        );

        await World.AsSignInAsync(
            cluster,
            connection =>
                connection.RunAsync(
                    "update operator.team set status = 'active', deleted_at = null, purge_after = null, deleted_by = null where id = @team",
                    Cancel,
                    ("team", alpha.Team)
                ),
            Cancel
        );
        var reopened = await site.OpenAsync(link);
        Assert.Equal((HttpStatusCode.OK, false), (reopened.Status, reopened.Json.TryGetProperty("teamDeleting", out _)));
    }

    /// <summary>
    /// The support reader may look at a team during its 14 days (#433, ruling 109): the entry is
    /// admitted and recorded, in the entries and in the team's own audit rows, and the team's rows
    /// are read; nothing is written to them.
    /// </summary>
    [Fact]
    public async Task TheSupportReaderMayLookAtAMarkedTeamAndIsRecorded()
    {
        await World.DeployAsync(cluster, Cancel, reader: true);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        await using var database = cluster.As(TestCluster.Reader, errorDetail: true);
        await using var reader = await database.OpenConnectionAsync(Cancel);

        await World.EnterAsReaderAsync(reader, alpha.Team, Cancel);

        Assert.Equal(
            $"team {alpha.Team}, people 1",
            await World.AsReaderAsync(
                reader,
                connection =>
                    connection.ScalarAsync<string>(
                        "select format('team %s, people %s', guard.support_team_id(), (select count(*) from team.person where team_id = @team))",
                        Cancel,
                        ("team", alpha.Team)
                    ),
                Cancel
            )
        );
        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsReaderAsync(
                reader,
                connection => connection.RunAsync("update team.person set name = 'Changed' where team_id = @team", Cancel, ("team", alpha.Team)),
                Cancel
            )
        );
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        Assert.Equal(
            "entries 1, audit rows 1",
            await Look<string>(
                """
                select format('entries %s, audit rows %s',
                    (select count(*) from operator.support_entry where team_id = @team),
                    (select count(*) from team.audit_outbox where team_id = @team and action = 'support reader entered'))
                """,
                ("team", alpha.Team)
            )
        );
    }

    /// <summary>
    /// The sign-in's list (data layer): an account's teams being deleted come apart from the teams it
    /// can pick, each with the account's role in it, by name; a team it no longer belongs to, or
    /// that is suspended, is in neither.
    /// </summary>
    [Fact]
    public async Task ASignInListsTheTeamsBeingDeletedApart()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var bravo = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        var charlie = await World.MakeTeamAsync(cluster, "charlie", Cancel);
        var delta = await World.MakeTeamAsync(cluster, "delta", Cancel);
        await World.JoinAsync(cluster, bravo.Team, alpha.User, "Ada Owner", "driver", Cancel);
        var ended = await World.JoinAsync(cluster, charlie.Team, alpha.User, "Ada Owner", "admin", Cancel);
        await World.JoinAsync(cluster, delta.Team, alpha.User, "Ada Owner", "engineer", Cancel);
        await MarkAsync(cluster, alpha.Team, alpha.User, Cancel);
        await MarkAsync(cluster, bravo.Team, bravo.User, Cancel);
        await MarkAsync(cluster, charlie.Team, charlie.User, Cancel);
        await HandAsync("update team.membership set ends_at = now() - interval '1 second' where id = @id", ("id", ended));
        await HandAsync("update operator.team set status = 'suspended' where id = @id", ("id", delta.Team));

        SignedIn signedIn;
        await using (var database = cluster.Service(TestCluster.Logins.SignIn))
        {
            var signIn = new SignInDatabase(database);
            var count = await Look<long>("select sign_count from account.credential where user_id = @user", ("user", alpha.User));
            var opened = await signIn.OpenSignInAsync(DateTimeOffset.UtcNow.AddMinutes(5), _ => Task.FromResult(new SignInCeremony("{}", "{}")), Cancel);
            signedIn = Assert.IsType<SignInStep<SignedIn>.Done>(
                    await signIn.FinishSignInAsync(
                        opened.Ceremony,
                        (_, _) => Task.FromResult<AssertedPasskey?>(new AssertedPasskey(alpha.User, alpha.Credential, (uint)(count + 1))),
                        new PassToMake(World.MadeUp(), DateTimeOffset.UtcNow.AddMinutes(5)),
                        Cancel
                    )
                )
                .Made;
        }

        Assert.Empty(signedIn.Teams);
        Assert.Equal(
            ["alpha owner deleted", "bravo driver deleted"],
            signedIn.Deleting.Select(team => $"{team.Name} {team.Role} {team.Status}")
        );
        Assert.Equal([alpha.Team, bravo.Team], signedIn.Deleting.Select(team => team.Id));
    }
}
