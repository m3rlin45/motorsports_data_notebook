using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The bounds of the job runner's deletes of ceremonies, passes and codes (#702): its delete right
/// is on the whole of each table, and a trigger on each refuses its role any row the sweep would
/// not take, whatever it sends, by the sweep's own condition; the sweep still takes every row
/// due, and every other role is as it was.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SweepBoundTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>Each table bounded, what its trigger calls a row of it, what makes one due, and the sweep's statement for it.</summary>
    internal static readonly (string Table, string Row, string Due, Statement<None, SweptRow> Sweep)[] Bounded =
    [
        ("webauthn_ceremony", "ceremony", "expired or used", SystemSql.SweepCeremony),
        ("page_pass", "pass", "expired", SystemSql.SweepPass),
        ("auth_code", "code", "expired or used", SystemSql.SweepCode),
    ];

    /// <summary>What the trigger says as it refuses the runner a row.</summary>
    internal static string Refused(string table, Guid id)
    {
        var (_, row, due, _) = Bounded.Single(bounded => bounded.Table == table);
        return $"{PostgresErrorCodes.InsufficientPrivilege} {row} {id}: not {due} over an hour ago, so not the job runner's to delete";
    }

    /// <summary>A statement sent under the login, as the role, in a transaction of its own that commits: the rows it touched, or the refusal.</summary>
    internal static async Task<string> AsRoleAsync(TestCluster cluster, string login, string role, string statement, params (string, object)[] parameters)
    {
        await using var source = cluster.As(login, errorDetail: true);
        await using var connection = await source.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        try
        {
            await connection.RunAsync($"set local role {role}", Cancel);
            var rows = await connection.RunAsync(statement, Cancel, parameters);
            await transaction.CommitAsync(Cancel);
            return $"{rows} row(s)";
        }
        catch (PostgresException refused)
        {
            return $"{refused.SqlState} {refused.MessageText}";
        }
    }

    /// <summary>
    /// A ceremony of a sign-in (no invitation, no account) and a code of the account to the team,
    /// expiring and used at the times given (SQL), with ids of their own. The two ids.
    /// </summary>
    internal static async Task<(Guid Ceremony, Guid Code)> PlantAsync(NpgsqlDataSource hand, TeamOf team, string expires, string used, byte[]? codeHash = null)
    {
        var (ceremony, code) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await hand.RunAsync(
            $"""
            insert into account.webauthn_ceremony (id, kind, state, expires_at, used_at)
            values (@ceremony, 'authentication', 'a made-up state', {expires}, {used});
            insert into account.auth_code (id, user_id, team_id, client, code_hash, pkce_challenge, expires_at, used_at)
            values (@code, @user, @team, 'web', @codeHash, @challenge, {expires}, {used});
            """,
            Cancel,
            ("ceremony", ceremony),
            ("code", code),
            ("user", team.User),
            ("team", team.Team),
            ("codeHash", codeHash ?? World.MadeUp()),
            ("challenge", World.MadeUp())
        );
        return (ceremony, code);
    }

    /// <summary>A pass of the account to the team, expiring at the time given (SQL). Its id.</summary>
    internal static async Task<Guid> PlantPassAsync(NpgsqlDataSource hand, TeamOf team, string expires)
    {
        var id = Guid.CreateVersion7();
        await hand.RunAsync(
            $"insert into account.page_pass (id, user_id, team_id, pass_hash, expires_at) values (@id, @user, @team, @hash, {expires})",
            Cancel,
            ("id", id),
            ("user", team.User),
            ("team", team.Team),
            ("hash", World.MadeUp())
        );
        return id;
    }

    /// <summary>
    /// Each trigger tests the condition the sweep's delete tests, written on the row's old values
    /// and no more, held to false where it is null; the sweep's pick tests the same; and each is a
    /// trigger before each row's delete on its table. A change to the sweep's ages, or to which
    /// times make a row due, fails here until the trigger is changed with it.
    /// </summary>
    [Fact]
    public void EachTriggerTestsTheSweepsOwnCondition()
    {
        static string Flat(string text) => Regex.Replace(text, @"\s+", " ").Trim();

        foreach (var (table, _, _, sweep) in Bounded)
        {
            var text = Flat(sweep.Text);
            var picked = Regex.Match(text, @"^with picked as \( select id from account\.(\w+) where (.+?) order by id limit 1 \)");
            var gone = Regex.Match(text, @"gone as \( delete from account\.(\w+) where id = \(select id from picked\) and (.+?) returning id \)");
            Assert.True(picked.Success && gone.Success, text);
            Assert.Equal([table, table], new[] { picked.Groups[1].Value, gone.Groups[1].Value });
            var condition = gone.Groups[2].Value;
            if (condition.StartsWith('(') && condition.EndsWith(')'))
            {
                condition = condition[1..^1];
            }

            Assert.Equal(picked.Groups[2].Value, condition);
            var onOld = Regex.Replace(condition, @"\b(expires_at|used_at)\b", "old.$1");
            Assert.Contains(" interval '1 hour'", onOld, StringComparison.Ordinal);

            var function = Function.All.Single(function => function.Schema == Roles.AccountSchema && function.Name == $"{table}_delete");
            var body = Flat(function.Body);
            Assert.Contains($"if current_user = '{Roles.System}' and not coalesce({onOld}, false) then raise exception ", body, StringComparison.Ordinal);
            Assert.Single(Regex.Matches(body, @"(?<!end )\bif\b"));
            Assert.Equal(("trigger", false), (function.Result, function.Definer));

            var trigger = Trigger.All.Single(trigger => trigger.Name == $"{table}_delete");
            Assert.Equal((Roles.AccountSchema, table), (trigger.Schema, trigger.Table));
            Assert.Equal($"CREATE TRIGGER {table}_delete BEFORE DELETE ON account.{table} FOR EACH ROW EXECUTE FUNCTION account.{table}_delete()", trigger.Printed);
        }
    }

    /// <summary>
    /// The runner's role, sending a bare delete of its own, deletes only a row past the sweep's
    /// age: of ceremonies and codes, one expired or used 61 minutes ago; of passes, one expired 61
    /// minutes ago. The trigger refuses it one expired or used 59 minutes ago, one used a moment
    /// ago, and a live one never used, whose null use admits nothing, each with why. A delete of
    /// the whole table, a due row beside live ones, is refused whole and takes none; the sweep
    /// then takes the due one and leaves the live ones, the team's own among them.
    /// </summary>
    [Fact]
    public async Task TheTriggersHoldTheRunnersDeleteToRowsTheSweepWouldTake()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var look = cluster.AsSuperuser();
        async Task<Guid[]> LeftAsync(string table) => await look.ScalarAsync<Guid[]>($"select coalesce(array_agg(id order by id), '{{}}') from account.{table}", Cancel);

        // What the team's making left, live: kept throughout.
        var live = new List<(string Table, Guid Id)>();
        foreach (var (table, _, _, _) in Bounded)
        {
            live.AddRange((await LeftAsync(table)).Select(id => (table, id)));
        }

        var due = new List<(string Table, Guid Id)>();
        var refused = new List<(string Table, Guid Id)>();
        await using (var hand = cluster.AsSuperuser())
        {
            foreach (var (expires, used, goes) in new[]
            {
                ("now() - interval '61 minutes'", "null", true),
                ("now() + interval '5 minutes'", "now() - interval '61 minutes'", true),
                ("now() - interval '2 hours'", "now() - interval '30 minutes'", true),
                ("now() - interval '59 minutes'", "null", false),
                ("now() + interval '5 minutes'", "now() - interval '59 minutes'", false),
                ("now() + interval '5 minutes'", "now()", false),
                ("now() + interval '5 minutes'", "null", false),
            })
            {
                var (ceremony, code) = await PlantAsync(hand, alpha, expires, used);
                (goes ? due : refused).AddRange([("webauthn_ceremony", ceremony), ("auth_code", code)]);
            }

            foreach (var (expires, goes) in new[]
            {
                ("now() - interval '61 minutes'", true),
                ("now() - interval '59 minutes'", false),
                ("now() + interval '5 minutes'", false),
            })
            {
                (goes ? due : refused).Add(("page_pass", await PlantPassAsync(hand, alpha, expires)));
            }
        }

        live.AddRange(refused);
        foreach (var (table, id) in refused)
        {
            Assert.Equal(
                Refused(table, id),
                await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, $"delete from account.{table} where id = @id", ("id", id))
            );
        }

        foreach (var (table, id) in due)
        {
            Assert.Equal("1 row(s)", await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, $"delete from account.{table} where id = @id", ("id", id)));
        }

        // A due row beside the live ones: the whole table's delete is refused whole.
        var beside = new List<(string Table, Guid Id)>();
        await using (var hand = cluster.AsSuperuser())
        {
            var (ceremony, code) = await PlantAsync(hand, alpha, "now() - interval '61 minutes'", "null");
            beside.AddRange([("webauthn_ceremony", ceremony), ("auth_code", code), ("page_pass", await PlantPassAsync(hand, alpha, "now() - interval '61 minutes'"))]);
        }

        foreach (var (table, _, _, _) in Bounded)
        {
            Assert.Contains(
                await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, $"delete from account.{table}"),
                live.Where(row => row.Table == table).Select(row => Refused(table, row.Id))
            );
        }

        foreach (var (table, _, _, _) in Bounded)
        {
            Assert.Equal(
                live.Concat(beside).Where(row => row.Table == table).Select(row => row.Id).Order(),
                await LeftAsync(table)
            );
        }

        await using (var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job))
        {
            Assert.Equal(
                ["ceremonies: 1 deleted, none left", "passes: 1 deleted, none left", "codes: 1 deleted, none left"],
                (await new SystemDatabase(database).SweepAsync(Cancel)).Select(kind => kind.ToString()).Take(3)
            );
        }

        foreach (var (table, _, _, _) in Bounded)
        {
            Assert.Equal(live.Where(row => row.Table == table).Select(row => row.Id).Order(), await LeftAsync(table));
        }
    }

    /// <summary>
    /// Every other role is as it was: the sign-in service deletes a live pass, as a recovery or a
    /// removal does, and an account's deletion takes its live ceremonies, passes and codes by the
    /// keys' cascade; the runner's deletion of a recovery takes its live ceremony by the key's
    /// cascade too, which runs as the tables' owner and not as the runner (the recovery itself is
    /// not bounded so).
    /// </summary>
    [Fact]
    public async Task EveryOtherRoleAndTheKeysCascadeAreAsTheyWere()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var hand = cluster.AsSuperuser();
        var pass = await PlantPassAsync(hand, alpha, "now() + interval '5 minutes'");
        Assert.Equal("1 row(s)", await AsRoleAsync(cluster, Logins.SignIn, Roles.SignIn, "delete from account.page_pass where id = @id", ("id", pass)));

        var (recovery, ceremony) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await hand.RunAsync(
            """
            insert into account.recovery (id, user_id, token_hash, expires_at) values (@recovery, @user, @hash, now() + interval '30 minutes');
            insert into account.webauthn_ceremony (id, kind, state, recovery_id, expires_at) values (@ceremony, 'recovery', 'a made-up state', @recovery, now() + interval '5 minutes');
            """,
            Cancel,
            ("recovery", recovery),
            ("ceremony", ceremony),
            ("user", alpha.User),
            ("hash", World.MadeUp())
        );
        Assert.Equal(Refused("webauthn_ceremony", ceremony), await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, "delete from account.webauthn_ceremony where id = @id", ("id", ceremony)));
        Assert.Equal("1 row(s)", await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, "delete from account.recovery where id = @id", ("id", recovery)));
        Assert.Equal(0L, await hand.ScalarAsync<long>("select count(*) from account.webauthn_ceremony where id = @id", Cancel, ("id", ceremony)));

        // Dee's account, out of alpha, deleted by the sign-in service's statement.
        var (membership, dee) = await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        var dees = alpha with { User = dee };
        var (deesCeremony, deesCode) = await PlantAsync(hand, dees, "now() + interval '5 minutes'", "null");
        await hand.RunAsync("update account.webauthn_ceremony set user_id = @user where id = @id", Cancel, ("user", dee), ("id", deesCeremony));
        var deesPass = await PlantPassAsync(hand, dees, "now() + interval '5 minutes'");
        await hand.RunAsync("delete from team.membership where id = @id", Cancel, ("id", membership));
        Assert.Equal("1 row(s)", await AsRoleAsync(cluster, Logins.SignIn, Roles.SignIn, SignInSql.DeleteAccount.Text.Replace("@Id", "@id"), ("id", dee)));
        Assert.Equal(
            "0 0 0",
            await hand.ScalarAsync<string>(
                "select format('%s %s %s', (select count(*) from account.webauthn_ceremony where id = @ceremony), (select count(*) from account.page_pass where id = @pass), (select count(*) from account.auth_code where id = @code))",
                Cancel,
                ("ceremony", deesCeremony),
                ("pass", deesPass),
                ("code", deesCode)
            )
        );
    }
}
