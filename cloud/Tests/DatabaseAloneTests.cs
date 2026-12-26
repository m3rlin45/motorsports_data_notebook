using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

// The database alone (#443 K10.4, the third check): what keeps one team's rows from another is in the database,
// and holds with no statement of the web server's. Each check is a transaction under the web server's own login
// and role that hands the guard a token's hash and then does what a careless or a hostile server might; every team
// table is asked, by name from the catalog, so a table added later is covered with no line written here.
[Collection(DatabaseCollection.Name)]
public sealed class DatabaseAloneTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private async Task<(TeamOf A, TeamOf B)> TwoTeams()
    {
        await World.DeployAsync(cluster, Cancel);
        var a = await World.MakeTeamAsync(cluster, "alpha", Cancel);
        var b = await World.MakeTeamAsync(cluster, "bravo", Cancel);
        await World.PlantRawFileAsync(cluster, a, Cancel);
        await World.PlantRawFileAsync(cluster, b, Cancel);
        return (a, b);
    }

    private static async Task<(long Own, long Others)> Rows(NpgsqlConnection connection, string table, Guid team)
    {
        await using var command = new NpgsqlCommand(
            $"select count(*) filter (where team_id = @team), count(*) filter (where team_id <> @team) from team.{table}",
            connection
        );
        command.Parameters.AddWithValue("team", team);
        await using var reader = await command.ExecuteReaderAsync(Cancel);
        await reader.ReadAsync(Cancel);
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private static Task<string> Print(NpgsqlDataSource look, string table, Guid team) =>
        look.ScalarAsync<string>(
            $"select coalesce(string_agg(t::text, E'\\n' order by t::text), '') from team.{table} t where team_id = @team",
            Cancel,
            ("team", team)
        );

    [Fact]
    public async Task EnteredForATeamEveryTeamTableShowsThatTeamsRowsAndNoOther()
    {
        var (a, b) = await TwoTeams();
        await using var look = cluster.AsSuperuser();
        var tables = await World.TeamTablesAsync(look, Cancel);
        Assert.Contains("membership", tables);

        foreach (var table in tables)
        {
            // The test means something only where both teams have rows: a new team table adds
            // its rows to what World makes.
            await using (var all = await look.OpenConnectionAsync(Cancel))
            {
                var (ofA, others) = await Rows(all, table, a.Team);
                Assert.True(ofA > 0 && others > 0, $"team.{table} needs rows of both teams for this test.");
            }

            if (table == "device")
            {
                var denied = await Assert.ThrowsAsync<PostgresException>(() =>
                    World.AsServerAsync(cluster, a.Hash, connection => Rows(connection, table, a.Team), Cancel)
                );
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
                continue;
            }

            var seen = await World.AsServerAsync(cluster, a.Hash, connection => Rows(connection, table, a.Team), Cancel);
            Assert.True(seen.Own > 0, $"team.{table}: an entered request sees none of its own team's rows.");
            Assert.Equal(0, seen.Others);

            var other = await World.AsServerAsync(cluster, b.Hash, connection => Rows(connection, table, b.Team), Cancel);
            Assert.True(other.Own > 0);
            Assert.Equal(0, other.Others);
        }
    }

    // What a linked client's commands need. Every other table the web server's role holds a right on, in any schema,
    // is closed to a client: one opened to it and not named here fails.
    private static readonly string[] OpenToAClient =
    [
        "team.audit_outbox insert", "team.device_upload read", "team.person read", "team.raw_file insert", "team.raw_file lock", "team.raw_file read",
        "team.raw_file update", "team.raw_purge delete", "team.raw_purge read", "team.recording read", "team.recording_source read", "team.team lock", "team.team read",
    ];

    private static readonly string[] OpenToAnUploader =
    [
        "team.device_upload read", "team.raw_file insert", "team.raw_file lock", "team.raw_file read", "team.raw_file update", "team.raw_purge read",
        "team.team lock", "team.team read",
    ];

    // Every command the role holds on every table, by the catalog and by its effect: a closed read, update or delete
    // touches nothing and says nothing. No statement but a read or a lock reads a column, so each meets its own policy
    // alone. The entry is passed over, so no transaction here is read-only. A browser's shows that each would be seen.
    // Then the rows an open update or delete comes to (#1195): the team's own, and of an uploader's only uploads under way.
    [Theory]
    [InlineData("browser", "", false)]
    [InlineData("cli", "cli|", false)]
    [InlineData("cli", "cli|", true)]
    [InlineData("uploader", "uploader|", false)]
    public async Task AClientReachesWhatItsCommandsNeedAndOneThatOnlyReadsWritesNothing(string kind, string mark, bool readOnly)
    {
        var (a, b) = await TwoTeams();
        var hash = await World.SignInAsync(cluster, a.Team, a.User, Cancel, kind, readOnly);
        await using var look = cluster.AsSuperuser();
        await look.RunAsync(
            """
            insert into team.raw_file (team_id, id, sha256, size, name, person_id, created_at, expires_at, state, stored_at, deleted_at)
            select team_id, uuidv7(), repeat(c.digit, 64), size, name, person_id, created_at, expires_at, 'stored', now(), c.deleted_at
            from team.raw_file cross join (values ('1', null), ('2', now())) c (digit, deleted_at)
            """, Cancel);
        var held = await look.ScalarAsync<string[]>(
            $"""
            select array_agg(t.name || ' ' || c.command || '|' || c.statement)
            from (select oid, format('%I.%I', relnamespace::regnamespace, relname) as name from pg_class
                where relkind in ('r', 'p', 'v', 'm', 'f') and relnamespace::regnamespace::text !~ '^(pg_|information_schema)') t
            cross join lateral (values
                ('read', has_any_column_privilege('{Roles.Team}', t.oid, 'select'), format('select team_id from %s', t.name)),
                ('lock', has_any_column_privilege('{Roles.Team}', t.oid, 'update'), format('select team_id from %s for no key update', t.name)),
                ('insert', has_any_column_privilege('{Roles.Team}', t.oid, 'insert'), format('insert into %s (team_id) values (@team)', t.name)),
                ('update', has_any_column_privilege('{Roles.Team}', t.oid, 'update'), format('update %s set %s = null', t.name, (
                    select quote_ident(attname) from pg_attribute where attrelid = t.oid and attnum > 0 and has_column_privilege('{Roles.Team}', t.oid, attnum, 'update') order by attnum limit 1))),
                ('delete', has_table_privilege('{Roles.Team}', t.oid, 'delete'), format('delete from %s', t.name))
            ) c (command, held, statement)
            where c.held
            """,
            Cancel
        );
        var open = new List<string>();
        foreach (var (what, statement) in held.Select(each => each.Split('|')).Select(each => (each[0], each[1])))
        {
            if (await IsOpen(statement, a.Team))
            {
                open.Add(what);
            }

            Assert.False(what.EndsWith(" insert", StringComparison.Ordinal) && await IsOpen(statement, b.Team), $"{what}: a row of the other team's.");

            Task<bool> IsOpen(string statement, Guid team) =>
                World.AsServerAsync(cluster, null, async connection =>
                {
                    await World.KeepAsync(connection, mark, hash, Cancel);
                    await using var command = new NpgsqlCommand(statement, connection);
                    command.Parameters.AddWithValue("team", team);
                    try
                    {
                        await using var reader = await command.ExecuteReaderAsync(Cancel);
                        var rows = Math.Max(reader.RecordsAffected, 0);
                        for (; await reader.ReadAsync(Cancel); rows++)
                        {
                            Assert.Equal(a.Team, reader.GetGuid(0));
                        }

                        return rows > 0;
                    }
                    catch (PostgresException refused) when (refused.SqlState.StartsWith("23", StringComparison.Ordinal))
                    {
                        // Past the policy, to a key or a check of the row's.
                        return true;
                    }
                    catch (PostgresException refused) when (refused.MessageText.Contains("violates row-level security policy", StringComparison.Ordinal))
                    {
                        return false;
                    }
                }, Cancel);
        }

        var expected = kind == "browser" ? held.Select(each => each.Split('|')[0]) : kind == "uploader" ? OpenToAnUploader : OpenToAClient.Where(what => !readOnly || what.EndsWith(" read", StringComparison.Ordinal));
        Assert.Equal(expected.Order(StringComparer.Ordinal), open.Order(StringComparer.Ordinal));

        // Before a check or a key can refuse a row, a trigger notes it and passes it over, so every row is seen.
        await look.RunAsync(
            """
            create function public.note_row() returns trigger language plpgsql as $$
            begin
                perform set_config('probe.rows', concat(current_setting('probe.rows', true), old.team_id, ' ',
                    case when to_jsonb(old) ->> 'deleted_at' is not null then 'deleted' else to_jsonb(old) ->> 'state' end, '|'), true);
                return null;
            end $$
            """, Cancel);
        foreach (var table in await World.TeamTablesAsync(look, Cancel))
        {
            await look.RunAsync($"create trigger a_note before update or delete on team.{table} for each row execute function public.note_row()", Cancel);
        }

        foreach (var (what, statement) in held.Select(each => each.Split('|')).Select(each => (each[0], each[1])))
        {
            if (!open.Contains(what) || !(what.EndsWith(" update", StringComparison.Ordinal) || what.EndsWith(" delete", StringComparison.Ordinal)))
            {
                continue;
            }

            var rows = (await World.AsServerAsync(cluster, null, async connection =>
            {
                await World.KeepAsync(connection, mark, hash, Cancel);
                await connection.RunAsync(statement, Cancel);
                return await connection.ScalarAsync<string>("select current_setting('probe.rows')", Cancel);
            }, Cancel)).Split('|', StringSplitOptions.RemoveEmptyEntries);
            Assert.All(rows, row => Assert.True(row.StartsWith($"{a.Team} ", StringComparison.Ordinal), $"{what}: a row of the other team's."));
            if (what == "team.raw_file update")
            {
                Assert.Equal(kind == "uploader" ? ["uploading"] : ["deleted", "stored", "uploading"], rows.Select(row => row.Split(' ')[1]).Order(StringComparer.Ordinal));
            }
        }
    }

    [Fact]
    public async Task AnUploaderMarksNoFileDeleted()
    {
        var (a, _) = await TwoTeams();
        var uploader = await World.SignInAsync(cluster, a.Team, a.User, Cancel, "uploader");
        Task<int> Set(string what) => World.AsServerAsync(cluster, uploader, connection => connection.RunAsync($"update team.raw_file set {what}", Cancel), Cancel, "enter_uploader");

        Assert.Equal(1, await Set("state = 'closed'"));
        Assert.Contains("violates row-level security policy", (await Assert.ThrowsAsync<PostgresException>(() => Set("deleted_at = now()"))).MessageText);
    }

    // No policy binds a function that runs with its owner's rights, so each the role may run is named here: the entries
    // answer who entered, and the others ask the guard which team.
    [Fact]
    public async Task NoFunctionTheWebServerMayRunGivesAClientMoreThanItsTeam()
    {
        var (a, _) = await TwoTeams();
        var (client, uploader) = (await World.SignInAsync(cluster, a.Team, a.User, Cancel, "cli"), await World.SignInAsync(cluster, a.Team, a.User, Cancel, "uploader"));
        await using var look = cluster.AsSuperuser();
        Assert.Equal(
            "cli_team_id, enter, enter_cli, enter_uploader, entered_commit, team_id, team_name, uploader_team_id",
            await look.ScalarAsync<string>(
                $"select string_agg(proname, ', ' order by proname) from pg_proc where pronamespace::regnamespace::text !~ '^(pg_|information_schema)' and has_function_privilege('{Roles.Team}', oid, 'execute')",
                Cancel));

        // The entered records' copy, whole, which a page's write of a race day answers.
        const string Asked = "select concat_ws(' ', guard.team_id() is null, guard.team_name(), guard.entered_commit('all') = '[]')";
        Task<string> Answered(byte[] hash, string entry) => World.AsServerAsync(cluster, hash, connection => connection.ScalarAsync<string>(Asked, Cancel), Cancel, entry);
        Assert.Equal(("f alpha f", "t alpha t", "t alpha t"), (await Answered(a.Hash, "enter"), await Answered(client, "enter_cli"), await Answered(uploader, "enter_uploader")));
    }

    public static readonly TheoryData<string, string> Toward = new()
    {
        { "delete the other team's rows", "delete from team.{0} where team_id = @b" },
        { "delete every row", "delete from team.{0}" },
        { "move its own rows to the other team", "update team.{0} set team_id = @b where team_id = @a" },
        { "claim the other team's rows", "update team.{0} set team_id = @a where team_id = @b" },
        {
            "write a row of its own under the other team",
            """
            insert into team.{0}
            select (jsonb_populate_record(null::team.{0}, to_jsonb(t) || jsonb_build_object('team_id', @b, 'id', uuidv7()))).*
            from team.{0} t limit 1
            """
        },
        { "lock the other team's rows", "select 1 from team.{0} where team_id = @b for update" },
    };

    [Theory]
    [MemberData(nameof(Toward))]
    public async Task EnteredForATeamNoStatementReachesAnotherTeamsRows(string what, string statement)
    {
        var (a, b) = await TwoTeams();
        await using var look = cluster.AsSuperuser();

        foreach (var table in await World.TeamTablesAsync(look, Cancel))
        {
            var before = await Print(look, table, b.Team);
            Assert.NotEqual("", before);

            await using (var database = cluster.As(TestCluster.Logins.Server, errorDetail: true))
            await using (var connection = await database.OpenConnectionAsync(Cancel))
            await using (var transaction = await connection.BeginTransactionAsync(Cancel))
            {
                await World.EnterAsync(connection, a.Hash, Cancel);
                try
                {
                    // Contents do not show a lock, and the commit releases it: so no row of the other
                    // team's comes back, and before the commit a second connection can lock them all.
                    Assert.Null(
                        await connection.ScalarAsync<object?>(string.Format(statement, table), Cancel, ("a", a.Team), ("b", b.Team))
                    );
                    var locked = await look.ScalarAsync<long>(
                        $"""
                        select (select count(*) from team.{table} where team_id = @b)
                             - (select count(*) from (select from team.{table} where team_id = @b for update skip locked) free)
                        """,
                        Cancel,
                        ("b", b.Team)
                    );
                    Assert.True(locked == 0, $"team.{table}, to {what}: {locked} of the other team's rows are locked.");
                    await transaction.CommitAsync(Cancel);
                }
                catch (PostgresException refused)
                {
                    // Refused for want of the right or by the policy's check; or, where the
                    // statement is allowed on the request's own rows, by a key of theirs (a
                    // person a membership points at is not deleted). Never for another reason,
                    // which would be the statement's own mistake.
                    Assert.True(
                        refused.SqlState is PostgresErrorCodes.InsufficientPrivilege or PostgresErrorCodes.RestrictViolation,
                        $"team.{table}, to {what}: {refused.SqlState} {refused.MessageText}"
                    );
                }
            }

            Assert.Equal(before, await Print(look, table, b.Team));
        }
    }

    [Fact]
    public async Task EnteredForATeamARowsTeamCannotBeWrittenInAnyTable()
    {
        var (a, _) = await TwoTeams();
        await using var look = cluster.AsSuperuser();

        foreach (var table in await World.TeamTablesAsync(look, Cancel))
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                World.AsServerAsync(
                    cluster,
                    a.Hash,
                    connection => connection.RunAsync($"update team.{table} set team_id = team_id", Cancel),
                    Cancel
                )
            );
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }

    [Fact]
    public async Task WithNothingEnteredEveryTeamTableIsEmptyAndTakesNoRow()
    {
        var (a, _) = await TwoTeams();
        await using var look = cluster.AsSuperuser();

        foreach (var table in await World.TeamTablesAsync(look, Cancel))
        {
            if (table == "device")
            {
                var denied = await Assert.ThrowsAsync<PostgresException>(() =>
                    World.AsServerAsync(cluster, null, connection => Rows(connection, table, a.Team), Cancel)
                );
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
                continue;
            }

            var seen = await World.AsServerAsync(cluster, null, connection => Rows(connection, table, a.Team), Cancel);
            Assert.Equal((0, 0), seen);
        }

        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            World.AsServerAsync(
                cluster,
                null,
                connection =>
                    connection.RunAsync(
                        "insert into team.person (team_id, name) values (@team, 'nobody')",
                        Cancel,
                        ("team", a.Team)
                    ),
                Cancel
            )
        );
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
    }

    [Fact]
    public async Task TheWebServersLoginReachesNothingUntilItTakesItsRoleAndCanTakeNoOther()
    {
        await TwoTeams();
        await using var database = cluster.As(TestCluster.Logins.Server);

        foreach (
            var statement in new[]
            {
                "select count(*) from team.person",
                "select * from guard.enter(sha256('x'))",
                "select * from guard.enter_cli(sha256('x'))",
                "select * from guard.enter_uploader(sha256('x'))",
                $"set role {Roles.SignIn}",
                $"set role {Roles.Migrator}",
                $"set role {Roles.GuardOwner}",
            }
        )
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() => database.RunAsync(statement, Cancel));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }

    [Fact]
    public async Task TheWebServersRoleIsRefusedWhatIsNotItsOwn()
    {
        string[] statements =
        [
            "select count(*) from account.sign_in",
            "select count(*) from account.user_account",
            "select count(*) from operator.team",
            "select count(*) from account.credential",
            "select count(*) from account.webauthn_ceremony",
            "select count(*) from account.page_pass",
            "select count(*) from account.auth_code",
            "select count(*) from account.user_security_event",
            "select count(*) from account.recovery",
            "select count(*) from account.address_change",
            "select birth_date from account.user_account",
            "select country from account.user_account",
            // An invitation it reads without its token's hash, and writes none (#434 B4).
            "select token_hash from team.device",
            "select session_url from team.device_upload",
            "select sha256 from team.device_upload",
            "select token_hash from team.invitation",
            "select * from team.invitation",
            "select count(*) from team.invitation where token_hash = sha256('x')",
            "insert into team.invitation (team_id, email, role, token_hash, expires_at) "
                + "values (guard.team_id(), 'friend@example.com', 'owner', sha256('x'), now() + interval '1 day')",
            "update team.invitation set expires_at = now() + interval '1 year'",
            "update team.invitation set accepted_at = null",
            "update team.invitation set revoked_at = now()",
            "update team.invitation set scoped = true",
            "update team.invitation set invited_by = person_id",
            "update team.invitation set guardian_consent_at = now()",
            "delete from team.invitation",
            "select * from guard.resolve(sha256('x'))",
            "select guard.touch(uuidv7())",
            "select guard.stamp()",
            "insert into team.membership select * from team.membership",
            "update team.membership set role = 'owner'",
            "update team.membership set guardian_consent_at = now(), guardian_consent_by = person_id",
            "delete from team.membership",
            "insert into team.team values (uuidv7())",
            "delete from team.team",
            "update team.audit_outbox set detail = 'nothing happened'",
            "delete from team.audit_outbox",
            "truncate team.person",
            "create table team.mine (id integer)",
            "alter table team.person disable row level security",
        ];

        var (a, _) = await TwoTeams();

        await Assert.AllAsync(statements, async statement =>
        {
            var refused = await World.AsServerAsync(
                cluster,
                a.Hash,
                connection => Assert.ThrowsAsync<PostgresException>(() => connection.RunAsync(statement, Cancel)),
                Cancel
            );
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        });
    }

    [Fact]
    public async Task TheWebServersRoleReadsItsTeamsInvitationsWithoutTheirHash()
    {
        var (a, _) = await TwoTeams();

        var seen = await World.AsServerAsync(
            cluster,
            a.Hash,
            connection =>
                connection.ScalarAsync<string>(
                    """
                    select string_agg(
                        format('%s %s %s %s %s %s %s %s %s', id, role, person_id, email is null, accepted_at is not null,
                            invited_by is null, revoked_at is null, scoped, guardian_consent_at is null), ',')
                    from team.invitation
                    """,
                    Cancel
                ),
            Cancel
        );

        Assert.Equal($"{a.Invitation} owner {a.Person} t t t t f t", seen);
    }

    [Fact]
    public async Task TheWebServersRoleWritesItsOwnTeamsOrdinaryRowsAndAddsToTheAuditOutbox()
    {
        var (a, _) = await TwoTeams();

        var written = await World.AsServerAsync(
            cluster,
            a.Hash,
            async connection =>
            {
                var made = await connection.RunAsync(
                    "insert into team.person (team_id, name) values (@team, 'A driver')",
                    Cancel,
                    ("team", a.Team)
                );
                var renamed = await connection.RunAsync("update team.person set name = 'The driver' where name = 'A driver'", Cancel);
                var removed = await connection.RunAsync("delete from team.person where name = 'The driver'", Cancel);
                var told = await connection.RunAsync(
                    "insert into team.audit_outbox (team_id, actor_kind, action) values (@team, 'user', 'a thing done')",
                    Cancel,
                    ("team", a.Team)
                );
                return (made, renamed, removed, told);
            },
            Cancel
        );

        Assert.Equal((1, 1, 1, 1), written);
    }

    [Fact]
    public async Task TheSignInServicesRoleCannotEnterATeamOrReadItsOrdinaryRowsBeyondPeople()
    {
        var (a, _) = await TwoTeams();

        long read = 0;
        await World.AsSignInAsync(cluster, async connection => read = await connection.ScalarAsync<long>("select count(*) from team.audit_outbox", Cancel), Cancel);
        Assert.True(read >= 2);
        foreach (
            var statement in new[]
            {
                "select * from guard.enter(@hash)",
                "select * from guard.enter_cli(@hash)",
                "select guard.team_id()",
                "update team.audit_outbox set detail = 'nothing happened'",
                "delete from team.audit_outbox",
            }
        )
        {
            var refused = await Assert.ThrowsAsync<PostgresException>(() =>
                World.AsSignInAsync(cluster, connection => connection.RunAsync(statement, Cancel, ("hash", a.Hash)), Cancel)
            );
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
    }
}
