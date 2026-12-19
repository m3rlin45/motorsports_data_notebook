using System.Text.Json;
using System.Text.Json.Nodes;
using InfernoCloud.Data;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// A team with no owner marked for deletion, and restored, by the operator (#433, ruling 108):
/// delete-team as its job runs it, the operator's log stood in for; every row of every table read
/// before and after; the team's audit row naming the operator; the log's entry; every refusal,
/// alike, changing nothing and writing no entry; an entry that cannot be written, which leaves the
/// team as it was; and why nobody is mailed: a team with no owner has no member.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class OperatorMarkTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Execution = "delete-team-test-execution";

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

    private MainDatabase? Open() => cluster.Service(TestCluster.Logins.SignIn, ConnectionBudget.Command);

    /// <summary>The operator's log, stood in for: what was written, by name, as text; each write waits for <paramref name="during"/> first.</summary>
    internal sealed class RecordingLog(Func<Task>? during = null) : IOperatorLog
    {
        public List<(string Name, string Entry)> Written { get; } = [];

        public async Task WriteAsync(string name, byte[] entry, CancellationToken cancel)
        {
            if (during is not null)
            {
                await during();
            }

            Written.Add((name, System.Text.Encoding.UTF8.GetString(entry)));
        }
    }

    /// <summary>A log that writes nothing.</summary>
    private sealed class FailingLog : IOperatorLog
    {
        public Task WriteAsync(string name, byte[] entry, CancellationToken cancel) => throw new OperatorLogFailed("Storage answered 403 to the entry's upload");
    }

    /// <summary>A team with no owner, as make-team leaves one whose owner has not accepted: the team, and its owner's invitation's token's hash, which its key holds.</summary>
    internal static async Task<(Guid Team, byte[] Token)> OwnerlessAsync(TestCluster cluster, string name, string address, CancellationToken cancel)
    {
        var token = World.MadeUp();
        await using var database = cluster.Service(TestCluster.Logins.SignIn);
        var made = Assert.IsType<TeamMaking.Made>(
            await new SignInDatabase(database).MakeTeamAsync(
                new NewTeam(name, $"Owner of {name}", address, token, DateTimeOffset.UtcNow.AddDays(7)),
                World.Unmailed,
                cancel
            )
        );
        return (made.Team, token);
    }

    private sealed record Ran(int Exit, string[] Lines, RecordingLog Log);

    private async Task<Ran> RunAsync(string[] arguments, Guid? attempt = null, IOperatorLog? log = null, bool noLog = false)
    {
        var recording = new RecordingLog();
        await using var output = new StringWriter();
        var exit = await DeleteTeamCommand.RunAsync(
            arguments,
            Open,
            noLog ? null : log ?? recording,
            Execution,
            output,
            () => attempt ?? Guid.CreateVersion7(),
            Cancel
        );
        return new Ran(exit, output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries), recording);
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

    private static List<(string Table, JsonObject Row)> Missing(Dictionary<string, HashSet<string>> from, Dictionary<string, HashSet<string>> to) =>
        [.. from.SelectMany(table => table.Value.Except(to[table.Key]).Select(row => (table.Key, JsonNode.Parse(row)!.AsObject())))];

    private static string? Text(JsonObject row, string column) => row[column]?.GetValue<string>();

    /// <summary>The team's audit row, as the test reads it: who, what, and the detail.</summary>
    private static string Audit(JsonObject row) =>
        $"{Text(row, "team_id")} {Text(row, "actor_kind")} {Text(row, "actor_id") ?? "no actor id"}: {Text(row, "action")} {Text(row, "target_kind")} {Text(row, "target_id")}";

    // --- The mark and the restore ----------------------------------------------------------------

    /// <summary>
    /// The mark of a team with no owner: the team's row moved to deleted, marked now, purged 14 days
    /// on, by no account; the team's audit row, by the registry's trigger, naming the operator and
    /// no account; the log's one entry, of ids and times, named for the team and the run; and no
    /// other row of any table changed. Its last line says it is done, and that nobody is mailed.
    /// </summary>
    [Fact]
    public async Task TheOperatorMarksATeamWithNoOwnerAndNothingElseChanges()
    {
        await World.DeployAsync(cluster, Cancel);
        var (alpha, _) = await OwnerlessAsync(cluster, "alpha", "owner@alpha.example", Cancel);
        await OwnerlessAsync(cluster, "bravo", "owner@bravo.example", Cancel);
        await World.MakeTeamAsync(cluster, "charlie", Cancel);
        var attempt = Guid.CreateVersion7();
        var before = await EveryRowAsync();

        var ran = await RunAsync(["mark", alpha.ToString("D"), "alpha"], attempt);

        Assert.Equal(0, ran.Exit);
        Assert.StartsWith($"{DeleteTeamCommand.Done} marked team {alpha} (\"alpha\") for deletion at ", ran.Lines[^1], StringComparison.Ordinal);
        Assert.Contains("Nobody is mailed: the team has no member.", ran.Lines[^1], StringComparison.Ordinal);
        var after = await EveryRowAsync();
        var (gone, came) = (Missing(before, after), Missing(after, before));
        var was = Assert.Single(gone);
        Assert.Equal($"operator.team {alpha} active", $"{was.Table} {Text(was.Row, "id")} {Text(was.Row, "status")}");
        Assert.Equal(["operator.team", "team.audit_outbox"], came.Select(each => each.Table).Order(StringComparer.Ordinal));
        var now = came.Single(each => each.Table == "operator.team").Row;
        var (deletedAt, purgeAfter) = (now["deleted_at"]!.GetValue<DateTimeOffset>(), now["purge_after"]!.GetValue<DateTimeOffset>());
        Assert.Equal(("deleted", (string?)null), (Text(now, "status"), Text(now, "deleted_by")));
        Assert.Equal(TimeSpan.FromDays(14), purgeAfter - deletedAt);
        Assert.InRange(deletedAt, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(1));
        var audit = came.Single(each => each.Table == "team.audit_outbox").Row;
        Assert.Equal($"{alpha} operator no actor id: team marked for deletion team {alpha}", Audit(audit));
        Assert.StartsWith("status active to deleted, marked ", Text(audit, "detail"), StringComparison.Ordinal);
        Assert.DoesNotContain("by ", Text(audit, "detail"), StringComparison.Ordinal);

        var (name, entry) = Assert.Single(ran.Log.Written);
        Assert.Equal($"team-delete/{alpha:D}-mark-{attempt:D}.json", name);
        Assert.Contains(name, ran.Lines[^1], StringComparison.Ordinal);
        var json = JsonNode.Parse(entry)!.AsObject();
        Assert.Equal(
            ["action", "attempt", "execution", "markedAt", "purgeAfter", "team"],
            json.Select(pair => pair.Key).Order(StringComparer.Ordinal)
        );
        Assert.Equal(
            ("team mark", alpha, attempt, Execution),
            (json["action"]!.GetValue<string>(), json["team"]!.GetValue<Guid>(), json["attempt"]!.GetValue<Guid>(), json["execution"]!.GetValue<string>())
        );
        Assert.Equal((deletedAt, purgeAfter), (json["markedAt"]!.GetValue<DateTimeOffset>(), json["purgeAfter"]!.GetValue<DateTimeOffset>()));
        Assert.DoesNotContain("alpha", entry, StringComparison.Ordinal);
    }

    /// <summary>
    /// The restore of a team the operator marked, within its 14 days: the team's row back to active
    /// with no mark and the rest as it was; the team's audit row naming the operator; the log's
    /// entry, of its own name; and no other row changed. A second restore is refused.
    /// </summary>
    [Fact]
    public async Task TheOperatorRestoresATeamItMarkedAndNothingElseChanges()
    {
        await World.DeployAsync(cluster, Cancel);
        var (alpha, _) = await OwnerlessAsync(cluster, "alpha", "owner@alpha.example", Cancel);
        await World.MakeTeamAsync(cluster, "charlie", Cancel);
        Assert.Equal(0, (await RunAsync(["mark", alpha.ToString("D"), "alpha"])).Exit);
        var marked = await Look<DateTime>("select deleted_at from operator.team where id = @id", ("id", alpha));
        var attempt = Guid.CreateVersion7();
        var before = await EveryRowAsync();

        var ran = await RunAsync(["restore", alpha.ToString("D")], attempt);

        Assert.Equal(0, ran.Exit);
        Assert.StartsWith($"{DeleteTeamCommand.Done} restored team {alpha} (\"alpha\"), marked at ", ran.Lines[^1], StringComparison.Ordinal);
        var after = await EveryRowAsync();
        var (gone, came) = (Missing(before, after), Missing(after, before));
        var was = Assert.Single(gone).Row;
        Assert.Equal(["operator.team", "team.audit_outbox"], came.Select(each => each.Table).Order(StringComparer.Ordinal));
        var now = came.Single(each => each.Table == "operator.team").Row;
        Assert.Equal("active, no mark", $"{Text(now, "status")}, {Text(now, "deleted_at") ?? Text(now, "purge_after") ?? Text(now, "deleted_by") ?? "no mark"}");
        foreach (var column in new[] { "status", "deleted_at", "purge_after", "deleted_by" })
        {
            was.Remove(column);
            now.Remove(column);
        }

        Assert.Equal(was.ToJsonString(), now.ToJsonString());
        Assert.Equal($"{alpha} operator no actor id: team restored team {alpha}", Audit(came.Single(each => each.Table == "team.audit_outbox").Row));
        var (name, entry) = Assert.Single(ran.Log.Written);
        Assert.Equal($"team-delete/{alpha:D}-restore-{attempt:D}.json", name);
        var json = JsonNode.Parse(entry)!.AsObject();
        Assert.Equal(("team restore", alpha), (json["action"]!.GetValue<string>(), json["team"]!.GetValue<Guid>()));
        Assert.Equal(new DateTimeOffset(DateTime.SpecifyKind(marked, DateTimeKind.Utc)), json["markedAt"]!.GetValue<DateTimeOffset>());

        var again = await RunAsync(["restore", alpha.ToString("D")]);
        Assert.Equal((1, $"{DeleteTeamCommand.Name}: refused: the team is active, not marked with its 14 days running. Nothing is changed."), (again.Exit, again.Lines[^1]));
    }

    // --- Refusals ----------------------------------------------------------------------------------

    /// <summary>
    /// Every mark or restore the command must not make: each refused with its reason, ending 1 (2 for
    /// its arguments), writing no entry in the log, and no row of any table changed by any of them.
    /// A team with an owner is refused whether or not the owner's person is removed: a membership
    /// with the role is an owner.
    /// </summary>
    [Fact]
    public async Task EveryOtherMarkOrRestoreIsRefusedAlikeAndChangesNothing()
    {
        await World.DeployAsync(cluster, Cancel);
        var (alpha, _) = await OwnerlessAsync(cluster, "alpha", "owner@alpha.example", Cancel);
        var (suspended, _) = await OwnerlessAsync(cluster, "suspended", "owner@suspended.example", Cancel);
        var (marked, _) = await OwnerlessAsync(cluster, "marked", "owner@marked.example", Cancel);
        var (over, _) = await OwnerlessAsync(cluster, "over", "owner@over.example", Cancel);
        var (purging, _) = await OwnerlessAsync(cluster, "purging", "owner@purging.example", Cancel);
        var (gained, _) = await OwnerlessAsync(cluster, "gained", "owner@gained.example", Cancel);
        var (members, _) = await OwnerlessAsync(cluster, "members", "owner@members.example", Cancel);
        var owned = await World.MakeTeamAsync(cluster, "owned", Cancel);
        var removed = await World.MakeTeamAsync(cluster, "removed", Cancel);
        var ownersMark = await World.MakeTeamAsync(cluster, "owners-mark", Cancel);
        foreach (var team in new[] { marked, over, purging, gained })
        {
            Assert.Equal(0, (await RunAsync(["mark", team.ToString("D"), await Look<string>("select name from operator.team where id = @id", ("id", team))])).Exit);
        }

        await TeamDeletionTests.MarkAsync(cluster, ownersMark.Team, ownersMark.User, Cancel);
        await HandAsync("update operator.team set status = 'suspended', status_reason = 'unpaid' where id = @id", ("id", suspended));
        await TeamDeletionTests.PlantAsync(cluster, over, "deleted", Cancel);
        await TeamDeletionTests.PlantAsync(cluster, purging, "purging", Cancel);
        await HandAsync("update team.person set removed_at = now() where team_id = @team and id = @person", ("team", removed.Team), ("person", removed.Person));
        // An owner come to a team after the operator marked it, which the restore finds under its
        // holds, and a member with no owner, which the mark finds: planted by hand, past what the
        // database lets the services do.
        await HandAsync(
            """
            insert into team.person (team_id, id, name) values (@team, @person, 'Gail Owner');
            insert into team.membership (team_id, person_id, user_id, role) values (@team, @person, @user, 'owner');
            """,
            ("team", gained),
            ("person", Guid.CreateVersion7()),
            ("user", owned.User)
        );
        {
            await using var hand = cluster.AsSuperuser();
            await using var connection = await hand.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await connection.RunAsync("set local session_replication_role = replica", Cancel);
            await connection.RunAsync(
                """
                insert into team.person (team_id, id, name) values (@team, @person, 'Dee Driver');
                insert into team.membership (team_id, person_id, user_id, role) values (@team, @person, @user, 'driver');
                """,
                Cancel,
                ("team", members),
                ("person", Guid.CreateVersion7()),
                ("user", owned.User)
            );
            await transaction.CommitAsync(Cancel);
        }

        var nobody = Guid.CreateVersion7();
        (string What, string[] Arguments, int Exit, string Why)[] refusals =
        [
            ("a team with an owner", ["mark", owned.Team.ToString("D"), "owned"], 1, "the team has an owner, who alone deletes it"),
            ("a team whose owner's person is removed", ["mark", removed.Team.ToString("D"), "removed"], 1, "the team has an owner, who alone deletes it"),
            ("a team with members and no owner", ["mark", members.ToString("D"), "members"], 1, "the team has members and no owner"),
            ("a suspended team", ["mark", suspended.ToString("D"), "suspended"], 1, "the team is suspended, not active"),
            ("a team marked", ["mark", marked.ToString("D"), "marked"], 1, "the team is deleted, not active"),
            ("a team its owner marked", ["mark", ownersMark.Team.ToString("D"), "owners-mark"], 1, "the team is deleted, not active"),
            ("no team", ["mark", nobody.ToString("D"), "alpha"], 1, "no team in the registry has the id"),
            ("the name capitalised", ["mark", alpha.ToString("D"), "Alpha"], 1, "the name given is not the team's"),
            ("the name with a space", ["mark", alpha.ToString("D"), "alpha "], 1, "the name given is not the team's"),
            ("no name", ["mark", alpha.ToString("D"), ""], 1, "the name given is not the team's"),
            ("another team's name", ["mark", alpha.ToString("D"), "suspended"], 1, "the name given is not the team's"),
            ("an id that is no id", ["mark", "alpha", "alpha"], 1, "the team is not an id the registry gives"),
            ("an id in braces", ["mark", $"{{{alpha}}}", "alpha"], 1, "the team is not an id the registry gives"),
            ("an active team restored", ["restore", alpha.ToString("D")], 1, "the team is active, not marked with its 14 days running"),
            ("a suspended team restored", ["restore", suspended.ToString("D")], 1, "the team is suspended, not marked with its 14 days running"),
            ("a team its owner marked restored", ["restore", ownersMark.Team.ToString("D")], 1, "the team was marked by its owner, who alone restores it"),
            ("a team past its 14 days restored", ["restore", over.ToString("D")], 1, "the team is deleted, its 14 days over, not marked with its 14 days running"),
            ("a team taken for the purge restored", ["restore", purging.ToString("D")], 1, "the team is purging, not marked with its 14 days running"),
            ("a marked team with an owner restored", ["restore", gained.ToString("D")], 1, "the team has an owner, who alone restores it"),
            ("no team restored", ["restore", nobody.ToString("D")], 1, "no team in the registry has the id"),
            ("no arguments", [], 2, "usage: delete-team mark TEAM NAME | restore TEAM"),
            ("a mark with no name", ["mark", alpha.ToString("D")], 2, "usage: delete-team mark TEAM NAME | restore TEAM"),
            ("a restore with a name", ["restore", alpha.ToString("D"), "alpha"], 2, "usage: delete-team mark TEAM NAME | restore TEAM"),
            ("purge now", ["purge-now", marked.ToString("D"), "marked"], 2, "usage: delete-team mark TEAM NAME | restore TEAM"),
        ];
        var before = await EveryRowAsync();

        foreach (var (what, arguments, exit, why) in refusals)
        {
            var ran = await RunAsync(arguments);
            Assert.True(ran.Exit == exit, $"{what}: ended {ran.Exit}");
            Assert.Equal(exit == 2 ? why : $"{DeleteTeamCommand.Name}: refused: {why}. Nothing is changed.", Assert.Single(ran.Lines));
            Assert.Empty(ran.Log.Written);
        }

        var unlogged = await RunAsync(["mark", alpha.ToString("D"), "alpha"], noLog: true);
        Assert.Equal(1, unlogged.Exit);
        Assert.Equal(
            $"{DeleteTeamCommand.Name}: refused: this environment names no operator's log (INFERNO_OPERATOR_LOG), so the mark could not be recorded. Nothing is changed.",
            Assert.Single(unlogged.Lines)
        );

        var after = await EveryRowAsync();
        Assert.Empty(Missing(before, after));
        Assert.Empty(Missing(after, before));
    }

    /// <summary>
    /// The log's entry not written: the mark, made under the holds, is rolled back with it, and so
    /// is the restore; nothing of any table changes, and the run says why.
    /// </summary>
    [Fact]
    public async Task AnEntryNotWrittenLeavesTheTeamAsItWas()
    {
        await World.DeployAsync(cluster, Cancel);
        var (alpha, _) = await OwnerlessAsync(cluster, "alpha", "owner@alpha.example", Cancel);
        var (bravo, _) = await OwnerlessAsync(cluster, "bravo", "owner@bravo.example", Cancel);
        Assert.Equal(0, (await RunAsync(["mark", bravo.ToString("D"), "bravo"])).Exit);
        var before = await EveryRowAsync();

        foreach (var arguments in new[] { new[] { "mark", alpha.ToString("D"), "alpha" }, ["restore", bravo.ToString("D")] })
        {
            var ran = await RunAsync(arguments, log: new FailingLog());
            Assert.Equal(1, ran.Exit);
            Assert.Equal(
                $"{DeleteTeamCommand.Name}: failed: the operator's log's entry was not written (Storage answered 403 to the entry's upload). Nothing is changed.",
                Assert.Single(ran.Lines)
            );
        }

        var after = await EveryRowAsync();
        Assert.Empty(Missing(before, after));
        Assert.Empty(Missing(after, before));
    }

    /// <summary>
    /// Why the mark tells nobody: a team with no owner has no member. A membership written into one
    /// by the database's own superuser, whatever its role, is refused at its commit by the trigger
    /// that keeps one owner to a team with members (<c>team.membership_one_owner</c>).
    /// </summary>
    [Theory]
    [InlineData("admin")]
    [InlineData("driver")]
    public async Task ATeamWithNoOwnerHasNoMember(string role)
    {
        await World.DeployAsync(cluster, Cancel);
        var (alpha, _) = await OwnerlessAsync(cluster, "alpha", "owner@alpha.example", Cancel);
        var other = await World.MakeTeamAsync(cluster, "bravo", Cancel);

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            HandAsync(
                $"""
                insert into team.person (team_id, id, name) values (@team, @person, 'Dee Member');
                insert into team.membership (team_id, person_id, user_id, role) values (@team, @person, @user, '{role}');
                """,
                ("team", alpha),
                ("person", Guid.CreateVersion7()),
                ("user", other.User)
            )
        );
        Assert.Equal("23514", refused.SqlState);
        Assert.Equal(0L, await Look<long>("select count(*) from team.membership where team_id = @team", ("team", alpha)));
    }

    /// <summary>
    /// An entry's name is the folder, the team, the act and the attempt; a run told no execution
    /// writes none; and nothing but a mark or a restore has an entry.
    /// </summary>
    [Fact]
    public void AnEntryNamesItsTeamActAndAttemptAndHoldsNoExecutionItWasNotTold()
    {
        var team = Guid.CreateVersion7();
        var attempt = Guid.CreateVersion7();
        var at = new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
        var (name, entry) = TeamDeletionLogEntry.Of("restore", team, at, at.AddDays(14), attempt, null);
        Assert.Equal($"team-delete/{team:D}-restore-{attempt:D}.json", name);
        var json = JsonNode.Parse(entry)!.AsObject();
        Assert.Equal(["action", "attempt", "markedAt", "purgeAfter", "team"], json.Select(pair => pair.Key).Order(StringComparer.Ordinal));
        Assert.Throws<ArgumentException>(() => TeamDeletionLogEntry.Of("purge", team, at, at.AddDays(14), attempt, null));
    }

    /// <summary>
    /// The program starts the command by its name: with no arguments, the usage (2); with its
    /// arguments, where the environment names no operator's log (as the tests' does not), refused
    /// before the database is opened (1).
    /// </summary>
    [Fact]
    public void TheProgramStartsTheCommandByItsName()
    {
        Assert.Null(StorageOperatorLog.FromEnvironment());
        Assert.Equal(2, SignInService.Main([DeleteTeamCommand.Name]));
        Assert.Equal(1, SignInService.Main([DeleteTeamCommand.Name, "mark", Guid.CreateVersion7().ToString("D"), "alpha"]));
    }
}
