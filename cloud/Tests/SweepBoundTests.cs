using System.Globalization;
using System.Text.RegularExpressions;
using InfernoCloud.Data;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The bounds of the job runner's deletes (#702, #709): of ceremonies, passes, codes, recoveries,
/// changes of address and sign-ins' last uses. Its delete right is on the whole of each table, and
/// a trigger on each refuses its role any row the sweep would not take, whatever it sends, by the
/// sweep's own condition; the sweep still takes every row due, and every other role is as it was.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SweepBoundTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>Each table bounded, what its trigger says of a row it refuses (the row's key for {0}), and the sweep's statement for it.</summary>
    internal static readonly (string Table, string Says, Statement<None, SweptRow> Sweep)[] Bounded =
    [
        ("webauthn_ceremony", "ceremony {0}: not expired or used over an hour ago, nor of a team being purged", SystemSql.SweepCeremony),
        ("page_pass", "pass {0}: not expired over an hour ago, nor of a team being purged", SystemSql.SweepPass),
        ("auth_code", "code {0}: not expired or used over an hour ago, nor of a team being purged", SystemSql.SweepCode),
        ("recovery", "recovery {0}: not used, ended or expired and made over 48 hours ago", SystemSql.SweepRecovery),
        ("address_change", "change of address {0}: not used, ended or expired and asked for over 48 hours ago", SystemSql.SweepAddressChange),
        ("sign_in_use", "last use of sign-in {0}: its sign-in is still there", SystemSql.SweepSignInUse),
    ];

    /// <summary>The tables whose rows go an hour after their end, and with a team the purge takes (<see cref="PurgingArm"/>).</summary>
    private static readonly string[] Hourly = ["webauthn_ceremony", "page_pass", "auth_code"];

    /// <summary>
    /// The arm of the hourly tables' triggers that lets the purge delete a row of a team being
    /// purged (#434 B8): that team's rows, and nothing wider (PurgeTests holds it).
    /// </summary>
    internal const string PurgingArm = "and not exists (select from operator.team o where o.id = old.team_id and o.status = 'purging') ";

    /// <summary>What the trigger says as it refuses the runner a row.</summary>
    internal static string Refused(string table, Guid id) =>
        $"{PostgresErrorCodes.InsufficientPrivilege} {string.Format(CultureInfo.InvariantCulture, Bounded.Single(bounded => bounded.Table == table).Says, id)}, so not the job runner's to delete";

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

        foreach (var (table, says, sweep) in Bounded)
        {
            var text = Flat(sweep.Text);
            var picked = Regex.Match(text, @"^with picked as \( select (?:u\.)?(\w+) from account\.(\w+)(?: u)? where (.+?) order by (?:u\.)?\1 limit 1 \)");
            var gone = Regex.Match(text, @"gone as \( delete from account\.(\w+)(?: u)? where (?:u\.)?(\w+) = \(select \2 from picked\) and (.+?) returning (?:u\.)?\2 \)");
            Assert.True(picked.Success && gone.Success, text);
            Assert.Equal([table, table], new[] { picked.Groups[2].Value, gone.Groups[1].Value });
            var key = gone.Groups[2].Value;
            var condition = gone.Groups[3].Value;
            if (condition.StartsWith('(') && condition.EndsWith(')'))
            {
                condition = condition[1..^1];
            }

            Assert.Equal(picked.Groups[3].Value, condition);
            var onOld = Regex.Replace(Regex.Replace(condition, @"\bu\.(\w+)", "old.$1"), @"(?<![.\w])(expires_at|used_at|created_at|ended_at)\b", "old.$1");

            var function = Function.All.Single(function => function.Schema == Roles.AccountSchema && function.Name == $"{table}_delete");
            var body = Flat(function.Body);
            Assert.Contains(
                $"if current_user = '{Roles.System}' and not coalesce({onOld}, false) {(Hourly.Contains(table) ? PurgingArm : "")}then "
                    + $"raise exception '{string.Format(CultureInfo.InvariantCulture, says, "%")}, so not the job runner''s to delete', old.{key} using errcode = '42501';",
                body,
                StringComparison.Ordinal
            );
            Assert.Single(Regex.Matches(body, @"(?<!end )\bif\b"));
            Assert.Equal(("trigger", false), (function.Result, function.Definer));

            var trigger = Trigger.All.Single(trigger => trigger.Name == $"{table}_delete");
            Assert.Equal((Roles.AccountSchema, table), (trigger.Schema, trigger.Table));
            Assert.Equal($"CREATE TRIGGER {table}_delete BEFORE DELETE ON account.{table} FOR EACH ROW EXECUTE FUNCTION account.{table}_delete()", trigger.Printed);
        }

        Assert.Equal(
            Bounded.Select(bounded => $"{bounded.Table}_delete").Order(),
            Trigger.All.Where(trigger => trigger.Schema == Roles.AccountSchema && trigger.Name.EndsWith("_delete", StringComparison.Ordinal) && trigger.Table != "sign_in").Select(trigger => trigger.Name).Order()
        );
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
        foreach (var table in Hourly)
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

        foreach (var table in Hourly)
        {
            Assert.Contains(
                await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, $"delete from account.{table}"),
                live.Where(row => row.Table == table).Select(row => Refused(table, row.Id))
            );
        }

        foreach (var table in Hourly)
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

        foreach (var table in Hourly)
        {
            Assert.Equal(live.Where(row => row.Table == table).Select(row => row.Id).Order(), await LeftAsync(table));
        }
    }

    /// <summary>
    /// Every other role is as it was: the sign-in service deletes a live pass, as a recovery or a
    /// removal does, and a live sign-in's last use, as an account's deletion does; and an account's
    /// deletion takes its live ceremonies, passes, codes, recoveries and changes of address by the
    /// keys' cascade. The runner is refused a live recovery, and so its live ceremony stays; the
    /// runner's deletion of a recovery the sweep takes takes its ceremony by the key's cascade,
    /// which runs as the tables' owner and not as the runner.
    /// </summary>
    [Fact]
    public async Task EveryOtherRoleAndTheKeysCascadeAreAsTheyWere()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var hand = cluster.AsSuperuser();
        var pass = await PlantPassAsync(hand, alpha, "now() + interval '5 minutes'");
        Assert.Equal("1 row(s)", await AsRoleAsync(cluster, Logins.SignIn, Roles.SignIn, "delete from account.page_pass where id = @id", ("id", pass)));

        async Task<(Guid Recovery, Guid Ceremony)> RecoveryWithCeremonyAsync(string created, string used)
        {
            var (recovery, ceremony) = (Guid.CreateVersion7(), Guid.CreateVersion7());
            await hand.RunAsync(
                $"""
                insert into account.recovery (id, user_id, token_hash, created_at, expires_at, used_at) values (@recovery, @user, @hash, {created}, now() + interval '30 minutes', {used});
                insert into account.webauthn_ceremony (id, kind, state, recovery_id, expires_at) values (@ceremony, 'recovery', 'a made-up state', @recovery, now() + interval '5 minutes');
                """,
                Cancel,
                ("recovery", recovery),
                ("ceremony", ceremony),
                ("user", alpha.User),
                ("hash", World.MadeUp())
            );
            return (recovery, ceremony);
        }

        async Task<long> CeremoniesAsync(Guid id) => await hand.ScalarAsync<long>("select count(*) from account.webauthn_ceremony where id = @id", Cancel, ("id", id));

        var (live, livesCeremony) = await RecoveryWithCeremonyAsync("now()", "null");
        Assert.Equal(Refused("webauthn_ceremony", livesCeremony), await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, "delete from account.webauthn_ceremony where id = @id", ("id", livesCeremony)));
        Assert.Equal(Refused("recovery", live), await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, "delete from account.recovery where id = @id", ("id", live)));
        Assert.Equal(1L, await CeremoniesAsync(livesCeremony));

        var (due, duesCeremony) = await RecoveryWithCeremonyAsync("now() - interval '49 hours'", "now() - interval '48 hours'");
        Assert.Equal("1 row(s)", await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, "delete from account.recovery where id = @id", ("id", due)));
        Assert.Equal(0L, await CeremoniesAsync(duesCeremony));

        // Dee's account, out of alpha, deleted by the sign-in service's statements.
        var (membership, dee) = await World.AddMemberAsync(cluster, alpha, "Dee Driver", "driver", Cancel);
        var dees = alpha with { User = dee };
        var (deesCeremony, deesCode) = await PlantAsync(hand, dees, "now() + interval '5 minutes'", "null");
        await hand.RunAsync("update account.webauthn_ceremony set user_id = @user where id = @id", Cancel, ("user", dee), ("id", deesCeremony));
        var deesPass = await PlantPassAsync(hand, dees, "now() + interval '5 minutes'");
        var (deesRecovery, deesChange) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await hand.RunAsync(
            """
            insert into account.recovery (id, user_id, token_hash, expires_at) values (@recovery, @user, @hash, now() + interval '30 minutes');
            insert into account.address_change (id, user_id, new_email, token_hash, expires_at) values (@change, @user, 'new@dee.example', @other, now() + interval '30 minutes');
            delete from team.membership where id = @membership;
            """,
            Cancel,
            ("recovery", deesRecovery),
            ("change", deesChange),
            ("user", dee),
            ("hash", World.MadeUp()),
            ("other", World.MadeUp()),
            ("membership", membership)
        );
        Assert.Equal("1 row(s)", await AsRoleAsync(cluster, Logins.SignIn, Roles.SignIn, SignInSql.DeleteAccount.Text.Replace("@Id", "@id"), ("id", dee)));
        Assert.Equal(
            "0 0 0 0 0",
            await hand.ScalarAsync<string>(
                """
                select format('%s %s %s %s %s', (select count(*) from account.webauthn_ceremony where id = @ceremony), (select count(*) from account.page_pass where id = @pass),
                    (select count(*) from account.auth_code where id = @code), (select count(*) from account.recovery where id = @recovery), (select count(*) from account.address_change where id = @change))
                """,
                Cancel,
                ("ceremony", deesCeremony),
                ("pass", deesPass),
                ("code", deesCode),
                ("recovery", deesRecovery),
                ("change", deesChange)
            )
        );

        Assert.Equal("1 row(s)", await AsRoleAsync(cluster, Logins.SignIn, Roles.SignIn, "delete from account.sign_in_use where sign_in_id = @id", ("id", alpha.SignIn)));
    }

    /// <summary>
    /// Recoveries and changes of address, either side of the sweep's rule: used, ended or expired
    /// 48 hours ago and made 49 hours ago, the runner's to delete; the same made 47 hours ago,
    /// one made 49 hours ago and still open, and one made now, refused, each with why. A delete of
    /// the whole table, a due row beside live ones, is refused whole; the sweep then takes the due
    /// one and leaves the live ones.
    /// </summary>
    [Fact]
    public async Task TheTriggersHoldTheRunnersDeleteToRecoveriesAndChangesTheSweepWouldTake()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var hand = cluster.AsSuperuser();
        string[] tables = ["recovery", "address_change"];
        async Task<Guid[]> LeftAsync(string table) => await hand.ScalarAsync<Guid[]>($"select coalesce(array_agg(id order by id), '{{}}') from account.{table}", Cancel);
        async Task<Guid> PlantAsync(string table, string created, string expires, string used, string ended)
        {
            var id = Guid.CreateVersion7();
            await hand.RunAsync(
                $"""
                insert into account.{table} (id, user_id, token_hash, created_at, expires_at, used_at, ended_at{(table == "address_change" ? ", new_email" : "")})
                values (@id, @user, @hash, {created}, {expires}, {used}, {ended}{(table == "address_change" ? ", 'new@alpha.example'" : "")})
                """,
                Cancel,
                ("id", id),
                ("user", alpha.User),
                ("hash", World.MadeUp())
            );
            return id;
        }

        static string Ago(string ago) => $"now() - interval '{ago}'";
        var live = new List<(string Table, Guid Id)>();
        foreach (var table in tables)
        {
            live.AddRange((await LeftAsync(table)).Select(id => (table, id)));
        }

        var due = new List<(string Table, Guid Id)>();
        var refused = new List<(string Table, Guid Id)>();
        foreach (var table in tables)
        {
            // Each arm alone: used, or ended, with its end not yet come; or expired.
            due.Add((table, await PlantAsync(table, Ago("49 hours"), "now() + interval '30 minutes'", Ago("48 hours"), "null")));
            due.Add((table, await PlantAsync(table, Ago("49 hours"), "now() + interval '30 minutes'", "null", Ago("48 hours"))));
            due.Add((table, await PlantAsync(table, Ago("49 hours"), Ago("48 hours"), "null", "null")));
            refused.Add((table, await PlantAsync(table, Ago("47 hours"), "now() + interval '30 minutes'", Ago("46 hours"), "null")));
            refused.Add((table, await PlantAsync(table, Ago("47 hours"), "now() + interval '30 minutes'", "null", Ago("46 hours"))));
            refused.Add((table, await PlantAsync(table, Ago("47 hours"), Ago("46 hours"), "null", "null")));
            refused.Add((table, await PlantAsync(table, Ago("49 hours"), "now() + interval '30 minutes'", "null", "null")));
            refused.Add((table, await PlantAsync(table, "now()", "now() + interval '30 minutes'", "null", "null")));
        }

        foreach (var (table, id) in refused)
        {
            Assert.Equal(Refused(table, id), await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, $"delete from account.{table} where id = @id", ("id", id)));
        }

        foreach (var (table, id) in due)
        {
            Assert.Equal("1 row(s)", await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, $"delete from account.{table} where id = @id", ("id", id)));
        }

        live.AddRange(refused);
        var beside = new List<(string Table, Guid Id)>();
        foreach (var table in tables)
        {
            beside.Add((table, await PlantAsync(table, Ago("49 hours"), Ago("48 hours"), "null", "null")));
            Assert.Contains(
                await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, $"delete from account.{table}"),
                live.Where(row => row.Table == table).Select(row => Refused(table, row.Id))
            );
            Assert.Equal(live.Concat(beside).Where(row => row.Table == table).Select(row => row.Id).Order(), await LeftAsync(table));
        }

        await using (var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job))
        {
            Assert.Equal(
                ["recoveries: 1 deleted, none left", "changes of address: 1 deleted, none left"],
                (await new SystemDatabase(database).SweepAsync(Cancel)).Select(kind => kind.ToString()).Skip(3).Take(2)
            );
        }

        foreach (var table in tables)
        {
            Assert.Equal(live.Where(row => row.Table == table).Select(row => row.Id).Order(), await LeftAsync(table));
        }
    }

    /// <summary>
    /// A sign-in's last use is the runner's to delete only once its sign-in is gone: the owner's
    /// live sign-in keeps its use, with why, and so its browser stays signed in; a use whose
    /// sign-in is gone goes. A delete of the whole table is refused whole, and the sweep then takes
    /// the use whose sign-in is gone and leaves the live one.
    /// </summary>
    [Fact]
    public async Task TheTriggerHoldsTheRunnersDeleteToLastUsesWhoseSignInIsGone()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var hand = cluster.AsSuperuser();
        async Task<Guid> OrphanAsync()
        {
            var id = Guid.CreateVersion7();
            await hand.RunAsync("insert into account.sign_in_use (sign_in_id, last_seen_at) values (@id, now() - interval '2 days')", Cancel, ("id", id));
            return id;
        }

        const string Delete = "delete from account.sign_in_use where sign_in_id = @id";
        Assert.Equal(Refused("sign_in_use", alpha.SignIn), await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, Delete, ("id", alpha.SignIn)));
        Assert.Equal("1 row(s)", await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, Delete, ("id", await OrphanAsync())));

        await OrphanAsync();
        Assert.Equal(Refused("sign_in_use", alpha.SignIn), await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, "delete from account.sign_in_use"));
        Assert.Equal(2L, await hand.ScalarAsync<long>("select count(*) from account.sign_in_use", Cancel));

        await using (var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job))
        {
            Assert.Equal(
                "uses of a sign-in that is gone: 1 deleted, none left",
                (await new SystemDatabase(database).SweepAsync(Cancel)).Select(kind => kind.ToString()).Last()
            );
        }

        Assert.Equal([alpha.SignIn], await hand.ScalarAsync<Guid[]>("select array_agg(sign_in_id) from account.sign_in_use", Cancel));
    }

    /// <summary>
    /// The runner's every attempt on the last uses, each alone and the whole table, leaves every
    /// live sitting entering its team: the guard still finds each sign-in with its use, and
    /// answers its team, after the runner has tried.
    /// </summary>
    [Fact]
    public async Task EveryUseTheRunnerTriesToDeleteLeavesEveryLiveSittingEnteringItsTeam()
    {
        await World.DeployAsync(cluster, Cancel);
        TeamOf[] teams = [await World.MakeTeamAsync(cluster, "alpha", Cancel), await World.MakeTeamAsync(cluster, "beta", Cancel)];
        await using var hand = cluster.AsSuperuser();
        Assert.Equal(teams.Length, await hand.ScalarAsync<long>("select count(*) from account.sign_in_use", Cancel));

        foreach (var team in teams)
        {
            Assert.Equal(team.Team, await World.AsServerAsync(cluster, team.Hash, connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel), Cancel));
            Assert.Equal(
                Refused("sign_in_use", team.SignIn),
                await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, "delete from account.sign_in_use where sign_in_id = @id", ("id", team.SignIn))
            );
        }

        Assert.StartsWith($"{PostgresErrorCodes.InsufficientPrivilege} last use of sign-in ", await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, "delete from account.sign_in_use"), StringComparison.Ordinal);
        Assert.StartsWith(
            $"{PostgresErrorCodes.InsufficientPrivilege} last use of sign-in ",
            await AsRoleAsync(cluster, Logins.Jobs, SystemDatabase.Role, "delete from account.sign_in_use u using account.sign_in s where s.id = u.sign_in_id"),
            StringComparison.Ordinal
        );

        Assert.Equal(teams.Length, await hand.ScalarAsync<long>("select count(*) from account.sign_in_use", Cancel));
        foreach (var team in teams)
        {
            Assert.Equal(team.Team, await World.AsServerAsync(cluster, team.Hash, connection => connection.ScalarAsync<Guid>("select guard.team_id()", Cancel), Cancel));
        }
    }
}
