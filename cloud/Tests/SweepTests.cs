using InfernoCloud.Data;
using InfernoCloud.Schema;
using InfernoCloud.SignIn;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The job runner's sweep of the account tables (#434 B8), run as the job runs it: under the
/// runner's login and role, a row a transaction. Each kind goes once it is past its age and not a
/// minute before, every other row of every table is as it was, and the role can do nothing else.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class SweepTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly Logins Logins = TestCluster.Logins;

    /// <summary>A run of the sweep, as the job runs it, on a way to the database of the runner's own.</summary>
    private async Task<IReadOnlyList<Swept>> SweepAsync()
    {
        await using var database = cluster.Service(Logins.Jobs, pool: ConnectionBudget.Job);
        return await new SystemDatabase(database).SweepAsync(Cancel);
    }

    /// <summary>Every row of the account's, the team's and the operator's tables, a line each, as JSON, but for the migration's own records.</summary>
    private async Task<List<string>> EveryRowAsync()
    {
        await using var look = cluster.AsSuperuser();
        var tables = await look.ScalarAsync<string[]>(
            """
            select array_agg(c.oid::regclass::text order by c.oid::regclass::text)
            from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname in ('team', 'account', 'operator') and c.relkind = 'r'
                and c.oid not in ('operator.schema_version'::regclass, 'operator.policy_script'::regclass)
            """,
            Cancel
        );
        var rows = new List<string>();
        foreach (var table in tables)
        {
            rows.AddRange(await look.ScalarAsync<string[]>($"select coalesce(array_agg('{table} ' || to_jsonb(t)::text), '{{}}') from {table} t", Cancel));
        }

        return [.. rows.Order(StringComparer.Ordinal)];
    }

    private static string[] Said(IEnumerable<Swept> swept) => [.. swept.Select(kind => kind.ToString())];

    /// <summary>
    /// Of each kind, rows either side of its age, of one account and planted as the sign-in
    /// service would leave them: those past it go, those a minute short of it stay, and every
    /// other row of every table is as it was. The second run finds nothing.
    /// </summary>
    [Fact]
    public async Task EachKindGoesOnceItIsPastItsAgeAndNotBefore()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var gone = new List<Guid>();
        var kept = new List<Guid>();
        Guid Row(bool goes)
        {
            var id = Guid.CreateVersion7();
            (goes ? gone : kept).Add(id);
            return id;
        }

        var (recoveries, changes) = (new List<(Guid Id, string Created, string? Expires, string? Used, string? Ended)>(), new List<(Guid Id, string Created, string? Expires, string? Used, string? Ended)>());
        foreach (var list in new[] { recoveries, changes })
        {
            // Made over 48 hours ago and used, ended or expired: gone; made 47 hours ago, or still
            // open however old: kept.
            list.Add((Row(goes: true), "49 hours", "47 hours", "48 hours", null));
            list.Add((Row(goes: true), "49 hours", "47 hours", null, "48 hours"));
            list.Add((Row(goes: true), "49 hours", "48 hours", null, null));
            list.Add((Row(goes: false), "47 hours", "45 hours", "46 hours", null));
            list.Add((Row(goes: false), "47 hours", "45 hours", null, "46 hours"));
            list.Add((Row(goes: false), "47 hours", "46 hours", null, null));
            list.Add((Row(goes: false), "49 hours", null, null, null));
        }

        await using (var hand = cluster.AsSuperuser())
        {
            foreach (var (id, created, expires, used, ended) in recoveries)
            {
                await hand.RunAsync(
                    $"""
                    insert into account.recovery (id, user_id, token_hash, created_at, expires_at, used_at, ended_at)
                    values (@id, @user, @hash, now() - interval '{created}', {Ago(expires, "now() + interval '1 hour'")}, {Ago(used, "null")}, {Ago(ended, "null")})
                    """,
                    Cancel,
                    ("id", id),
                    ("user", alpha.User),
                    ("hash", World.MadeUp())
                );
            }

            foreach (var (id, created, expires, used, ended) in changes)
            {
                await hand.RunAsync(
                    $"""
                    insert into account.address_change (id, user_id, new_email, token_hash, created_at, expires_at, used_at, ended_at)
                    values (@id, @user, 'new@alpha.example', @hash, now() - interval '{created}', {Ago(expires, "now() + interval '1 hour'")}, {Ago(used, "null")}, {Ago(ended, "null")})
                    """,
                    Cancel,
                    ("id", id),
                    ("user", alpha.User),
                    ("hash", World.MadeUp())
                );
            }

            // A ceremony, a pass and a code: expired or used 61 minutes ago, gone; 59 minutes ago,
            // or open, kept. A ceremony bound to a recovery that stays goes by its own age.
            foreach (var (expires, used, goes) in new[]
            {
                ("now() - interval '61 minutes'", "null", true),
                ("now() + interval '5 minutes'", "now() - interval '61 minutes'", true),
                ("now() - interval '59 minutes'", "null", false),
                ("now() + interval '5 minutes'", "now() - interval '59 minutes'", false),
                ("now() + interval '5 minutes'", "null", false),
            })
            {
                await hand.RunAsync(
                    $"""
                    insert into account.webauthn_ceremony (id, kind, state, recovery_id, expires_at, used_at)
                    values (@ceremony, 'recovery', 'a made-up state', @recovery, {expires}, {used});
                    insert into account.auth_code (id, user_id, team_id, client, code_hash, pkce_challenge, expires_at, used_at)
                    values (@code, @user, @team, 'web', @codeHash, @codeHash, {expires}, {used});
                    """,
                    Cancel,
                    ("ceremony", Row(goes)),
                    ("recovery", recoveries[3].Id),
                    ("code", Row(goes)),
                    ("user", alpha.User),
                    ("team", alpha.Team),
                    ("codeHash", World.MadeUp())
                );
            }

            foreach (var (expires, goes) in new[] { ("61 minutes", true), ("59 minutes", false) })
            {
                await hand.RunAsync(
                    $"insert into account.page_pass (id, user_id, pass_hash, expires_at) values (@id, @user, @hash, now() - interval '{expires}')",
                    Cancel,
                    ("id", Row(goes)),
                    ("user", alpha.User),
                    ("hash", World.MadeUp())
                );
            }

            // A last use whose sign-in is gone; the owner's sign-in keeps its own.
            await hand.RunAsync(
                "insert into account.sign_in_use (sign_in_id, last_seen_at) values (@id, now() - interval '2 days')",
                Cancel,
                ("id", Row(goes: true))
            );
        }

        await using (var look = cluster.AsSuperuser())
        {
            Assert.Equal(1L, await look.ScalarAsync<long>("select count(*) from account.sign_in_use where sign_in_id = @id", Cancel, ("id", alpha.SignIn)));
        }

        var before = await EveryRowAsync();
        Assert.All(gone.Concat(kept), id => Assert.Contains(before, row => row.Contains(id.ToString("D"), StringComparison.Ordinal)));

        var swept = await SweepAsync();

        Assert.Equal(
            [
                "ceremonies: 2 deleted, none left",
                "passes: 1 deleted, none left",
                "codes: 2 deleted, none left",
                "recoveries: 3 deleted, none left",
                "changes of address: 3 deleted, none left",
                "sign-ins ended over 30 days ago: 0 deleted, none left",
                "sign-ins of a team that is gone: 0 deleted, none left",
                "uses of a sign-in that is gone: 1 deleted, none left",
            ],
            Said(swept)
        );
        Assert.Equal(before.Where(row => !gone.Any(id => row.Contains(id.ToString("D"), StringComparison.Ordinal))), await EveryRowAsync());
        Assert.Equal(
            [
                "ceremonies: 0 deleted, none left",
                "passes: 0 deleted, none left",
                "codes: 0 deleted, none left",
                "recoveries: 0 deleted, none left",
                "changes of address: 0 deleted, none left",
                "sign-ins ended over 30 days ago: 0 deleted, none left",
                "sign-ins of a team that is gone: 0 deleted, none left",
                "uses of a sign-in that is gone: 0 deleted, none left",
            ],
            Said(await SweepAsync())
        );

        static string Ago(string? ago, string otherwise) => ago is null ? otherwise : $"now() - interval '{ago}'";
    }

    /// <summary>
    /// A run sends at most so many statements of a kind, says that it stopped there, and the next
    /// run takes the rest.
    /// </summary>
    [Fact]
    public async Task ARunStopsAtTheMostOfAKindAndTheNextTakesTheRest()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into account.page_pass (user_id, pass_hash, expires_at)
                select @user, sha256(n::text::bytea), now() - interval '2 hours' from generate_series(1, @count) n
                """,
                Cancel,
                ("user", alpha.User),
                ("count", SystemDatabase.MostOfAKind + 1)
            );
        }

        var first = await SweepAsync();
        Assert.Equal(
            $"passes: {SystemDatabase.MostOfAKind} deleted, the most a run tries; the next run goes on",
            first.Single(kind => kind.Kind == "passes").ToString()
        );
        Assert.Equal("passes: 1 deleted, none left", (await SweepAsync()).Single(kind => kind.Kind == "passes").ToString());
    }

    /// <summary>
    /// Ceremonies, which anyone may make by begin, are taken up to their own most in a run, past
    /// every other kind's, and the next run takes the rest.
    /// </summary>
    [Fact]
    public async Task ARunTakesCeremoniesUpToTheirOwnMost()
    {
        await World.DeployAsync(cluster, Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                """
                insert into account.webauthn_ceremony (kind, state, expires_at)
                select 'authentication', 'a test''s state', now() - interval '2 hours' from generate_series(1, @count) n
                """,
                Cancel,
                ("count", SystemDatabase.MostCeremonies + 1)
            );
        }

        Assert.True(SystemDatabase.MostCeremonies > SystemDatabase.MostOfAKind);
        Assert.Equal(
            $"ceremonies: {SystemDatabase.MostCeremonies} deleted, the most a run tries; the next run goes on",
            (await SweepAsync()).Single(kind => kind.Kind == "ceremonies").ToString()
        );
        Assert.Equal("ceremonies: 1 deleted, none left", (await SweepAsync()).Single(kind => kind.Kind == "ceremonies").ToString());
    }

    /// <summary>
    /// What one run may delete of ceremonies is more than begin lets the sign-in service make in
    /// the hour between two runs: its two instances (infra/modules/platform/sign_in.tf, whose most
    /// is written here), each at its rate for the hour and its burst once, by begin's own numbers.
    /// </summary>
    [Fact]
    public void ARunTakesMoreCeremoniesThanBeginMakesInAnHour()
    {
        const int Instances = 2;
        const int BeginsInAnHour = Instances * ((Begins.PerSecond * 3600) + Begins.Burst);
        Assert.True(SystemDatabase.MostCeremonies > BeginsInAnHour, $"a run deletes at most {SystemDatabase.MostCeremonies} ceremonies, and begin makes {BeginsInAnHour} an hour");
    }

    /// <summary>
    /// A kind that fails is told, with why, and the kinds after it are still swept: here the
    /// role's delete on passes taken away by hand.
    /// </summary>
    [Fact]
    public async Task AKindThatFailsIsToldAndTheNextStillRuns()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using (var hand = cluster.AsSuperuser())
        {
            await hand.RunAsync(
                $"""
                insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @pass, now() - interval '2 hours');
                insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at)
                values (@user, @team, 'web', @code, @code, now() - interval '2 hours');
                revoke delete on account.page_pass from {SystemDatabase.Role};
                """,
                Cancel,
                ("user", alpha.User),
                ("team", alpha.Team),
                ("pass", World.MadeUp()),
                ("code", World.MadeUp())
            );
        }

        var swept = await SweepAsync();

        var passes = swept.Single(kind => kind.Kind == "passes");
        Assert.Equal(SweepEnd.Failed, passes.End);
        Assert.StartsWith("passes: 0 deleted, then failed: the database refused (42501 ", passes.ToString(), StringComparison.Ordinal);
        Assert.Equal("codes: 1 deleted, none left", swept.Single(kind => kind.Kind == "codes").ToString());
        Assert.Single(swept, kind => kind.End != SweepEnd.NoneLeft);
    }

    /// <summary>
    /// The runner's role reads, of the rows its sweep deletes, only the columns its statements
    /// test, and deletes them, and reads of a sign-in its id, when it was revoked, when it ends and
    /// its team, and the id of a team; of what its purge deletes, the registry's ids and marks and
    /// a row's team (PurgeTests holds the purge's own rights); no pending address, hash or owner of
    /// a row, nothing else of any table but a closed invitation (ClearAddressTests) and an audit
    /// entry past its 180 days (AuditAgeTests), no function of the guard's but the deletions of the
    /// support reader's entries past theirs (SupportAgeTests) and of the operator's records past
    /// their ages (OperatorAgeTests), and no row written but by a deletion, a closed invitation's
    /// address cleared, and the purge's event and audit row. It deletes no sign-in but one ended
    /// over 30 days ago (SignInAgeTests) or one of a team being purged or gone (PurgeTests). Its
    /// login, without the role, can do nothing of it.
    /// </summary>
    [Fact]
    public async Task TheRunnersRoleCanDoNothingElse()
    {
        await World.DeployAsync(cluster, Cancel);
        var alpha = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        await using var look = cluster.AsSuperuser();
        string[] teamTables = [.. (await World.TeamTablesAsync(look, Cancel)).Select(table => $"team.{table}")];
        Assert.Contains("team.membership", teamTables);
        await using var runner = cluster.As(Logins.Jobs);

        async Task<PostgresException?> AsRole(string statement, bool role = true)
        {
            await using var connection = await runner.OpenConnectionAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            try
            {
                if (role)
                {
                    await connection.RunAsync($"set local role {SystemDatabase.Role}", Cancel);
                }

                (string, object)[] named = [("user", alpha.User), ("hash", World.MadeUp())];
                await connection.RunAsync(statement, Cancel, [.. named.Where(parameter => statement.Contains($"@{parameter.Item1}", StringComparison.Ordinal))]);
                return null;
            }
            catch (PostgresException refused)
            {
                return refused;
            }
        }

        string[] refused =
        [
            "select email from account.user_account",
            "select new_email from account.address_change",
            "select token_hash from account.address_change",
            "select user_id from account.address_change",
            "select * from account.address_change",
            "select token_hash from account.recovery",
            "select user_id from account.recovery",
            "select pass_hash from account.page_pass",
            "select user_id from account.page_pass",
            "select code_hash from account.auth_code",
            "select pkce_challenge from account.auth_code",
            "select user_id from account.auth_code",
            "select state from account.webauthn_ceremony",
            "select recovery_id from account.webauthn_ceremony",
            "select created_at from account.page_pass",
            "select last_seen_at from account.sign_in_use",
            "select from account.credential",
            "select from account.user_security_event",
            "select user_id from account.sign_in",
            "select credential_hash from account.sign_in",
            "update account.sign_in set revoked_at = now() - interval '31 days'",
            "update account.sign_in set expires_at = now() - interval '31 days'",
            "select created_at from account.sign_in",
            // Held by the trigger on the table to sign-ins ended over 30 days ago (SignInAgeTests) and
            // those of a team being purged or gone (PurgeTests).
            "delete from account.sign_in",
            "delete from account.user_account",
            "insert into account.page_pass (user_id, pass_hash, expires_at) values (@user, @hash, now())",
            "update account.page_pass set expires_at = now()",
            "update account.webauthn_ceremony set used_at = now()",
            "update account.auth_code set used_at = now()",
            "update account.recovery set ended_at = now()",
            "update account.address_change set ended_at = now()",
            "update account.sign_in_use set last_seen_at = now()",
            "insert into account.sign_in_use (sign_in_id, last_seen_at) values (@user, now())",
            "select id from account.page_pass for update skip locked",
            "select name from operator.team",
            "select status_reason from operator.team",
            "update operator.team set name = 'x'",
            "select from operator.support_entry",
            "select from operator.schema_version",
            "select from operator.policy_script",
            "select guard.team_id()",
            "select role from team.membership",
            "select support_reason from team.membership",
            "select name from team.person",
            "update team.membership set ends_at = now()",
            "delete from team.membership",
            "insert into team.audit_outbox (team_id, action, at) values (@user, 'team taken for the purge', now())",
            // Of the team tables it reads only closed invitations (ClearAddressTests), old audit
            // entries (AuditAgeTests), and what the purge reads of a team being purged (PurgeTests).
            .. teamTables.Where(table => table is not ("team.team" or "team.membership" or "team.person" or "team.invitation" or "team.audit_outbox")).Select(table => $"select from {table}"),
        ];
        foreach (var statement in refused)
        {
            Assert.True((await AsRole(statement))?.SqlState is PostgresErrorCodes.InsufficientPrivilege, statement);
        }

        string[] allowed =
        [
            "select id, revoked_at, expires_at from account.sign_in",
            "select id from operator.team",
            "select id, expires_at, used_at from account.webauthn_ceremony",
            "select id, expires_at from account.page_pass",
            "select id, expires_at, used_at from account.auth_code",
            "select id, created_at, expires_at, used_at, ended_at from account.recovery",
            "select id, created_at, expires_at, used_at, ended_at from account.address_change",
            "select sign_in_id from account.sign_in_use",
            "delete from account.page_pass where false",
            "select id, team_id from account.sign_in",
            "select team_id from account.page_pass",
            "select team_id from account.auth_code",
            "select team_id from account.webauthn_ceremony",
            "select id from account.user_account",
            "select id, status, deleted_at, purge_after, deleted_by from operator.team",
            "select team_id from team.team",
            "select team_id, id, person_id, user_id, by_operator, ends_at from team.membership",
            "select team_id, id, support_person_id from team.person",
        ];
        foreach (var statement in allowed)
        {
            Assert.Null(await AsRole(statement));
        }

        // The login itself inherits nothing from its role.
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await AsRole("select from account.page_pass", role: false))?.SqlState);
    }
}
