using System.Text;
using System.Text.RegularExpressions;
using InfernoCloud.Schema;
using Npgsql;

namespace InfernoCloud.Tests;

/// <summary>
/// The text gate on a real PostgreSQL 18 (#443 K10.5): a migration file makes and alters tables
/// and nothing else, and changes no row. Each statement of a file, split as PostgreSQL splits
/// them, must begin with the words of an allowed command, and each must start exactly that one
/// command, in order, as an event trigger sees them: a statement read wrongly shows as a
/// difference. Each file is run as the runner runs it, as the migrator's role inside a block, on
/// a database where every table a file made holds rows, in a transaction that is rolled back;
/// the runner then applies it for the next file. What the file did is read from PostgreSQL
/// itself: the commands the event trigger sees, the tables it rewrote, a hash of every table's
/// rows before and after, and the rows the transaction inserted, updated and deleted. A data
/// change is never a migration: it runs as a job after the deploy, team by team (K10.5, no
/// backfill in a deploy).
/// </summary>
/// <remarks>
/// Two changes a file may make carry the tag ALTER TABLE and are left to others: row-level
/// security un-forced, which the policy script's rule forces again on each of migrate's passes
/// (<see cref="PolicyTests.AChangeToTeamAccessByHandIsPutBackByTheGuardAndFailsTheRun"/>), and a trigger
/// switched off, which the catalog test refuses
/// (<see cref="CatalogTests.ATriggerSwitchedOffKeepsTheReleaseFromBeingCommitted"/>).
/// </remarks>
[Collection(DatabaseCollection.Name)]
public sealed partial class MigrationTextTests(TestCluster cluster)
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>The commands a file may run.</summary>
    private static readonly string[] Allowed = ["CREATE TABLE", "ALTER TABLE", "CREATE INDEX", "COMMENT"];

    /// <summary>
    /// The rows written after the files up to each number: each table a file makes gets at least
    /// one, and a column a file adds is filled on a later row, so that a later file's change to
    /// any of them is seen. Every row is one the release of its day could write and holds every
    /// later file's checks. A file that makes a table adds its rows here, or the test stops.
    /// </summary>
    private static readonly Dictionary<int, string> Seeds = new()
    {
        [1] = """
            insert into account.user_account (id, email, email_verified_at, name)
                values ('00000000-0000-7000-8000-0000000000a1', 'seeded-owner@example.com', '2026-01-01 00:00+00', 'Seeded Owner');
            insert into operator.team (id, name) values ('00000000-0000-7000-8000-0000000000e1', 'Seeded team');
            insert into team.team (team_id) values ('00000000-0000-7000-8000-0000000000e1');
            insert into team.person (team_id, id, name)
                values ('00000000-0000-7000-8000-0000000000e1', '00000000-0000-7000-8000-0000000000b1', 'Seeded Owner');
            insert into team.membership (team_id, id, person_id, user_id, role)
                values ('00000000-0000-7000-8000-0000000000e1', '00000000-0000-7000-8000-0000000000c1',
                    '00000000-0000-7000-8000-0000000000b1', '00000000-0000-7000-8000-0000000000a1', 'owner');
            insert into account.sign_in (id, user_id, team_id, kind, credential_hash, expires_at)
                values ('00000000-0000-7000-8000-0000000000d1', '00000000-0000-7000-8000-0000000000a1',
                    '00000000-0000-7000-8000-0000000000e1', 'web', decode(repeat('01', 32), 'hex'), '2026-02-01 00:00+00');
            insert into account.sign_in_use (sign_in_id, last_seen_at)
                values ('00000000-0000-7000-8000-0000000000d1', '2026-01-02 00:00+00');
            insert into team.audit_outbox (team_id, actor_kind, action, target_id, target_kind)
                values ('00000000-0000-7000-8000-0000000000e1', 'operator', 'team.made',
                    '00000000-0000-7000-8000-0000000000e1', 'team');
            """,
        [2] = """
            insert into operator.support_entry (team_id, reason, login, entered_at, ends_at)
                values ('00000000-0000-7000-8000-0000000000e1', 'A seeded entry for support.', 'reader@example.com',
                    '2026-01-03 00:00+00', '2026-01-03 01:00+00');
            """,
        [3] = """
            insert into account.credential (user_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
                values ('00000000-0000-7000-8000-0000000000a1', 1, decode(repeat('02', 16), 'hex'), decode(repeat('03', 64), 'hex'),
                    0, true, '{internal}');
            insert into team.invitation (team_id, id, email, role, person_id, token_hash, expires_at, accepted_at)
                values ('00000000-0000-7000-8000-0000000000e1', '00000000-0000-7000-8000-0000000000f1', null, 'owner',
                    '00000000-0000-7000-8000-0000000000b1', decode(repeat('04', 32), 'hex'), '2026-01-08 00:00+00',
                    '2026-01-01 00:00+00');
            insert into account.webauthn_ceremony (kind, state, team_id, invitation_id, expires_at)
                values ('enrol', '{}', '00000000-0000-7000-8000-0000000000e1', '00000000-0000-7000-8000-0000000000f1',
                    '2026-01-01 00:05+00');
            insert into account.page_pass (user_id, team_id, pass_hash, expires_at)
                values ('00000000-0000-7000-8000-0000000000a1', '00000000-0000-7000-8000-0000000000e1',
                    decode(repeat('05', 32), 'hex'), '2026-01-01 00:05+00');
            insert into account.auth_code (user_id, team_id, client, code_hash, pkce_challenge, expires_at)
                values ('00000000-0000-7000-8000-0000000000a1', '00000000-0000-7000-8000-0000000000e1', 'app',
                    decode(repeat('06', 32), 'hex'), decode(repeat('07', 32), 'hex'), '2026-01-01 00:05+00');
            insert into account.user_security_event (user_id, kind, at)
                values ('00000000-0000-7000-8000-0000000000a1', 'passkey.added', '2026-01-01 00:00+00');
            """,
        [4] = """
            insert into account.recovery (id, user_id, token_hash, expires_at)
                values ('00000000-0000-7000-8000-0000000000f2', '00000000-0000-7000-8000-0000000000a1',
                    decode(repeat('08', 32), 'hex'), '2026-01-04 00:00+00');
            insert into account.webauthn_ceremony (kind, state, recovery_id, expires_at)
                values ('recover', '{}', '00000000-0000-7000-8000-0000000000f2', '2026-01-04 00:05+00');
            """,
        [5] = """
            insert into account.address_change (user_id, new_email, token_hash, expires_at)
                values ('00000000-0000-7000-8000-0000000000a1', 'seeded-new@example.com', decode(repeat('09', 32), 'hex'),
                    '2026-01-05 00:00+00');
            """,
        [6] = """
            insert into account.user_account (id, email, email_verified_at, name, birth_date, country)
                values ('00000000-0000-7000-8000-0000000000a2', 'seeded-driver@example.com', '2026-01-06 00:00+00',
                    'Seeded Driver', '2010-05-01', 'JP');
            insert into team.person (team_id, id, name)
                values ('00000000-0000-7000-8000-0000000000e1', '00000000-0000-7000-8000-0000000000b2', 'Seeded Driver');
            insert into team.membership (team_id, person_id, user_id, role, scoped, guardian_consent_at, guardian_consent_by)
                values ('00000000-0000-7000-8000-0000000000e1', '00000000-0000-7000-8000-0000000000b2',
                    '00000000-0000-7000-8000-0000000000a2', 'driver', true, '2026-01-06 00:00+00',
                    '00000000-0000-7000-8000-0000000000b1');
            insert into team.invitation (team_id, email, role, token_hash, expires_at, invited_by, scoped, guardian_consent_at)
                values ('00000000-0000-7000-8000-0000000000e1', 'seeded-invited@example.com', 'driver',
                    decode(repeat('0a', 32), 'hex'), '2026-01-13 00:00+00', '00000000-0000-7000-8000-0000000000b1', true,
                    '2026-01-06 00:00+00');
            insert into team.invitation (team_id, email, role, token_hash, expires_at, invited_by, revoked_at)
                values ('00000000-0000-7000-8000-0000000000e1', 'seeded-revoked@example.com', 'engineer',
                    decode(repeat('0b', 32), 'hex'), '2026-01-13 00:00+00', '00000000-0000-7000-8000-0000000000b1',
                    '2026-01-07 00:00+00');
            """,
        [8] = """
            insert into account.user_account (id, email, email_verified_at, name, birth_date, country)
                values ('00000000-0000-7000-8000-0000000000a3', 'seeded-support@example.com', '2026-01-08 00:00+00',
                    'Seeded Support', '1990-03-01', 'JP');
            insert into operator.support_person (id, user_id, name, added_at)
                values ('00000000-0000-7000-8000-0000000000f3', '00000000-0000-7000-8000-0000000000a3', 'Seeded Support',
                    '2026-01-08 00:00+00');
            insert into team.person (team_id, id, name, support_person_id)
                values ('00000000-0000-7000-8000-0000000000e1', '00000000-0000-7000-8000-0000000000b3',
                    'Inferno Racing support (Seeded Support)', '00000000-0000-7000-8000-0000000000f3');
            insert into team.membership (team_id, person_id, user_id, role, created_at, support_reason, ends_at)
                values ('00000000-0000-7000-8000-0000000000e1', '00000000-0000-7000-8000-0000000000b3',
                    '00000000-0000-7000-8000-0000000000a3', 'viewer', '2026-01-08 00:00+00',
                    'A seeded look at the lap times.', '2026-01-09 00:00+00');
            """,
        [9] = """
            insert into account.credential (user_id, place, label, credential_id, public_key, sign_count, is_backup_eligible, transports)
                values ('00000000-0000-7000-8000-0000000000a1', 2, 'Seeded key', decode(repeat('0c', 16), 'hex'),
                    decode(repeat('0d', 64), 'hex'), 0, true, '{hybrid}');
            insert into account.webauthn_ceremony (kind, state, user_id, expires_at)
                values ('new passkey', '{}', '00000000-0000-7000-8000-0000000000a1', '2026-01-09 00:05+00');
            """,
        [10] = """
            insert into operator.team (id, name, status, deleted_at, purge_after, deleted_by)
                values ('00000000-0000-7000-8000-0000000000e2', 'Seeded deleted team', 'deleted', '2026-01-10 00:00+00',
                    '2026-01-24 00:00+00', '00000000-0000-7000-8000-0000000000a1');
            insert into team.team (team_id) values ('00000000-0000-7000-8000-0000000000e2');
            """,
        [11] = """
            insert into operator.operator_account (id, name) values ('00000000-0000-7000-8000-0000000000a3', 'Seeded operator');
            insert into operator.operator_credential (operator_id, place, credential_id, public_key, sign_count, is_backup_eligible, transports)
                values ('00000000-0000-7000-8000-0000000000a3', 1, decode(repeat('0c', 16), 'hex'), decode(repeat('0d', 64), 'hex'),
                    0, false, '{usb}');
            insert into operator.operator_enrolment (id, operator_id, token_hash, replaces_keys, created_at, expires_at, used_at)
                values ('00000000-0000-7000-8000-0000000000f3', '00000000-0000-7000-8000-0000000000a3', decode(repeat('0e', 32), 'hex'),
                    false, '2026-01-11 00:00+00', '2026-01-11 00:15+00', '2026-01-11 00:01+00');
            insert into operator.operator_session (id, operator_id, token_hash, created_at, expires_at)
                values ('00000000-0000-7000-8000-0000000000f4', '00000000-0000-7000-8000-0000000000a3', decode(repeat('0f', 32), 'hex'),
                    '2026-01-11 00:01+00', '2026-01-11 00:11+00');
            insert into operator.operator_ceremony (id, kind, state, operator_id, enrolment_id, created_at, expires_at, used_at)
                values ('00000000-0000-7000-8000-0000000000f5', 'enrolment', '{}', '00000000-0000-7000-8000-0000000000a3',
                    '00000000-0000-7000-8000-0000000000f3', '2026-01-11 00:00+00', '2026-01-11 00:05+00', '2026-01-11 00:01+00');
            insert into operator.operator_ceremony (id, kind, state, operator_id, session_id, created_at, expires_at)
                values ('00000000-0000-7000-8000-0000000000f6', 'key approval', '{}', '00000000-0000-7000-8000-0000000000a3',
                    '00000000-0000-7000-8000-0000000000f4', '2026-01-11 00:02+00', '2026-01-11 00:07+00');
            insert into operator.operator_ceremony (kind, state, operator_id, session_id, approval_id, created_at, expires_at)
                values ('key registration', '{}', '00000000-0000-7000-8000-0000000000a3', '00000000-0000-7000-8000-0000000000f4',
                    '00000000-0000-7000-8000-0000000000f6', '2026-01-11 00:03+00', '2026-01-11 00:08+00');
            """,
        [12] = """
            insert into operator.operator_action (id, operator_id, session_id, kind, name, state, asked_at,
                    approved_at, approved_with, execution, started_at, ended_at, outcome)
                values ('00000000-0000-7000-8000-0000000000f7', '00000000-0000-7000-8000-0000000000a3', '00000000-0000-7000-8000-0000000000f4',
                    'make team', 'Seeded Team', '{}', '2026-01-12 00:00+00', '2026-01-12 00:01+00',
                    uuidv7(), 'seeded-execution', '2026-01-12 00:02+00', '2026-01-12 00:03+00', 'make-team: made team.');
            insert into operator.operator_action (id, operator_id, session_id, kind, support_person_id, state, asked_at)
                values ('00000000-0000-7000-8000-0000000000f8', '00000000-0000-7000-8000-0000000000a3', '00000000-0000-7000-8000-0000000000f4',
                    'support person remove', '00000000-0000-7000-8000-0000000000f3', '{}', '2026-01-12 00:04+00');
            insert into operator.operator_action (id, operator_id, session_id, kind, name, state, asked_at)
                values ('00000000-0000-7000-8000-0000000000f9', '00000000-0000-7000-8000-0000000000a3', '00000000-0000-7000-8000-0000000000f4',
                    'support person add', 'Seeded Support', '{}', '2026-01-12 00:05+00');
            insert into operator.operator_action_address (action_id, email)
                values ('00000000-0000-7000-8000-0000000000f9', 'seeded-support@example.com');
            """,
    };

    /// <summary>
    /// What the gate makes, as the server's superuser, before a file runs, and takes away after:
    /// a record of what the event triggers saw, two functions that read a table's rows past its
    /// row-level security, and the triggers, made last so that nothing of the gate's own is
    /// recorded. All of it is the superuser's, out of the file's reach: the file runs as the
    /// migrator's login. A command is recorded as it starts, which a drop is seen at too; a
    /// rewrite is the table whose every row PostgreSQL writes again, as a default computed per row
    /// or a changed type makes it.
    /// </summary>
    private const string Watch = """
        create schema text_gate;
        create table text_gate.seen (
            n bigint generated always as identity,
            event text not null,
            tag text not null,
            relation text
        );
        create function text_gate.command() returns event_trigger language plpgsql security definer set search_path = '' as $$
        begin
            insert into text_gate.seen (event, tag) values ('command', tg_tag);
        end $$;
        create function text_gate.rewrite() returns event_trigger language plpgsql security definer set search_path = '' as $$
        begin
            insert into text_gate.seen (event, tag, relation)
                values ('rewrite', tg_tag, pg_event_trigger_table_rewrite_oid()::regclass::text);
        end $$;
        -- A hash of a table's rows over the given columns, in an order of their own; null when one
        -- of the columns is gone.
        create function text_gate.hash(t regclass, columns smallint[]) returns text language plpgsql security definer set search_path = '' as $$
        declare
            names text;
            found integer;
            result text;
        begin
            select string_agg(format('%I', attname), ', ' order by attnum), count(*) into names, found
            from pg_attribute where attrelid = t and attnum = any (columns) and not attisdropped;
            if found < cardinality(columns) then
                return null;
            end if;
            execute format(
                'select md5(coalesce(string_agg(r, E''\n'' order by r collate "C"), '''')) '
                    || 'from (select row(%s)::text as r from only %s) s',
                names, t
            ) into result;
            return result;
        end $$;
        create function text_gate.rows(t regclass) returns bigint language plpgsql security definer set search_path = '' as $$
        declare
            result bigint;
        begin
            execute format('select count(*) from only %s', t) into result;
            return result;
        end $$;
        grant usage on schema text_gate to public;
        grant select on text_gate.seen to public;
        grant execute on all functions in schema text_gate to public;
        create event trigger text_gate_command on ddl_command_start execute function text_gate.command();
        create event trigger text_gate_rewrite on table_rewrite execute function text_gate.rewrite();
        """;

    /// <summary>The gate's watch taken away, so that the runner and its catalog test never see it.</summary>
    private const string Unwatch = """
        drop event trigger text_gate_command;
        drop event trigger text_gate_rewrite;
        drop schema text_gate cascade;
        """;

    /// <summary>Every table but PostgreSQL's own and the gate's.</summary>
    private const string Ours = """
        from pg_class c join pg_namespace n on n.oid = c.relnamespace
        where c.relkind in ('r', 'p') and n.nspname not in ('pg_catalog', 'information_schema', 'pg_toast', 'text_gate')
        """;

    private sealed record Table(long Oid, string Name, short[] Columns, string Hash);

    private async Task StartAsync()
    {
        await cluster.ResetAsync(Cancel);
        await using var setup = cluster.As(TestCluster.Logins.Setup);
        Assert.True(await Guard.RunAsync(setup, TestCluster.Logins, TestCluster.Admin, _ => { }, Cancel));
    }

    /// <summary>The database brought to the given files by the runner, and their rows written.</summary>
    private async Task AdvanceAsync(IReadOnlyList<MigrationFile> files, IEnumerable<int> seeded)
    {
        await using (var migrator = cluster.As(TestCluster.Logins.Migrator, TimeSpan.Zero, errorDetail: true))
        {
            await Migrator.RunAsync(migrator, files, TestCluster.Logins, TestCluster.Admin, _ => { }, Cancel);
        }

        // Written with the triggers off: the policy script's are written for the newest tables,
        // and a row here is written as the tables stand at its file.
        await using var look = cluster.AsSuperuser();
        await using var connection = await look.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        await RunAsync(connection, "set local session_replication_role = replica");
        foreach (var version in seeded)
        {
            if (Seeds.TryGetValue(version, out var rows))
            {
                await RunAsync(connection, rows);
            }
        }

        await transaction.CommitAsync(Cancel);
    }

    /// <summary>The tables a file made that hold no row: the gate would not see a change to them.</summary>
    private async Task<string> EmptyAsync(IReadOnlySet<string> before)
    {
        await using var look = cluster.AsSuperuser();
        await using var connection = await look.OpenConnectionAsync(Cancel);
        var empty = new List<string>();
        foreach (var table in await ListAsync(connection, hashed: false))
        {
            if (!before.Contains(table.Name) && await ScalarAsync<long>(connection, "select count(*) from only " + table.Name) == 0)
            {
                empty.Add(table.Name);
            }
        }

        return string.Join(", ", empty);
    }

    /// <summary>A new instance with every shipped file applied, one release each, and each file's rows.</summary>
    private async Task<IReadOnlyList<MigrationFile>> DeployAsync()
    {
        var shipped = MigrationFile.Shipped();
        await StartAsync();
        await AdvanceAsync(shipped, Enumerable.Range(1, shipped.Count));
        return shipped;
    }

    /// <summary>
    /// What the file did that a migration file may not, as the gate words it; none for a file that
    /// only makes and alters tables. Nothing of the file or the gate is left.
    /// </summary>
    private async Task<List<string>> JudgeAsync(MigrationFile file)
    {
        var (statements, unread) = Split(file.Text);
        var findings = new List<string>();
        if (unread is not null)
        {
            findings.Add(unread);
        }

        foreach (var statement in statements.Where(statement => TagOf(statement) is null))
        {
            var finding = $"has a statement that begins {Opening(statement)}";
            if (!findings.Contains(finding))
            {
                findings.Add(finding);
            }
        }

        await using var superuser = cluster.AsSuperuser();
        await superuser.RunAsync(Watch, Cancel);
        try
        {
            return await WatchedAsync(file, statements, unread, findings);
        }
        finally
        {
            await superuser.RunAsync(Unwatch, Cancel);
        }
    }

    /// <summary>
    /// The file run as the runner runs it (Migrator.Contained), under the gate's watch: the
    /// migrator's login and role, the runner's lock timeout, no search path, and the file inside a
    /// block, in a transaction that is rolled back.
    /// </summary>
    private async Task<List<string>> WatchedAsync(
        MigrationFile file,
        List<string> statements,
        string? unread,
        List<string> findings
    )
    {
        await using var migrator = cluster.As(TestCluster.Logins.Migrator, TimeSpan.Zero, errorDetail: true);
        await using var connection = await migrator.OpenConnectionAsync(Cancel);
        await using var transaction = await connection.BeginTransactionAsync(Cancel);
        await RunAsync(connection, $"set local role {Roles.Migrator}; set local lock_timeout = '10s'; set local search_path = ''");
        var before = await ListAsync(connection, hashed: true);
        var written = await WrittenAsync(connection);

        var quote = $"$file_{file.Hash[..16]}$";
        try
        {
            await RunAsync(connection, $"do $run$ begin execute {quote}{file.Text}{quote}; end $run$");
        }
        catch (PostgresException failed)
        {
            findings.Add($"fails ({failed.SqlState} {failed.MessageText})");
            return findings;
        }

        var commands = new List<string>();
        await using (
            var command = new NpgsqlCommand(
                "select event, tag, relation from text_gate.seen order by n",
                connection
            )
        )
        await using (var reader = await command.ExecuteReaderAsync(Cancel))
        {
            while (await reader.ReadAsync(Cancel))
            {
                if (reader.GetString(0) == "command")
                {
                    commands.Add(reader.GetString(1));
                }

                var finding = reader.GetString(0) == "rewrite"
                    ? $"rewrites the rows of {reader.GetString(2)}"
                    : Allowed.Contains(reader.GetString(1)) ? null : $"runs {reader.GetString(1)}";
                if (finding is not null && !findings.Contains(finding))
                {
                    findings.Add(finding);
                }
            }
        }

        // Each statement whose first words are allowed starts exactly one command, with the tag
        // they say: a statement read wrongly, or a command the reading missed, shows here.
        var said = statements.Select(TagOf).ToList();
        if (unread is null && said.All(tag => tag is not null) && !said.SequenceEqual(commands))
        {
            findings.Add(
                $"has {said.Count} statement(s) ({string.Join(", ", said)}), and PostgreSQL started "
                    + $"{commands.Count} command(s) ({string.Join(", ", commands)})"
            );
        }

        var after = await ListAsync(connection, hashed: false);
        foreach (var table in before)
        {
            if (!after.Any(now => now.Oid == table.Oid))
            {
                findings.Add($"drops {table.Name} and its rows");
                continue;
            }

            var hash = await ScalarAsync<string?>(
                connection,
                "select text_gate.hash(@oid::oid::regclass, @columns)",
                ("oid", table.Oid),
                ("columns", table.Columns)
            );
            if (hash is null)
            {
                findings.Add($"drops a column of {table.Name}, and its values");
            }
            else if (hash != table.Hash)
            {
                findings.Add($"changes the rows of {table.Name}");
            }
        }

        foreach (var table in after.Where(now => !before.Any(then => then.Oid == now.Oid)))
        {
            if (await ScalarAsync<long>(connection, "select text_gate.rows(@oid::oid::regclass)", ("oid", table.Oid)) > 0)
            {
                findings.Add($"leaves rows in {table.Name}, which it makes");
            }
        }

        var names = after.ToDictionary(table => table.Oid, table => table.Name);
        foreach (var (oid, (inserted, updated, deleted)) in await WrittenAsync(connection))
        {
            var (insertedBefore, updatedBefore, deletedBefore) = written.GetValueOrDefault(oid);
            var name = names.GetValueOrDefault(oid, $"table {oid}");
            if (inserted > insertedBefore)
            {
                findings.Add($"inserts into {name}");
            }

            if (updated > updatedBefore)
            {
                findings.Add($"updates {name}");
            }

            if (deleted > deletedBefore)
            {
                findings.Add($"deletes from {name}");
            }
        }

        await transaction.RollbackAsync(Cancel);
        return findings;
    }

    /// <summary>
    /// The file's statements, split as PostgreSQL's lexer splits them (scan.l): at each semicolon
    /// outside a string, a quoted name, a dollar quote and a comment, which may nest. Comments are
    /// left out. Where the reading and PostgreSQL's could part, the file is refused rather than the
    /// reading taught, with the reason: a carriage return or another control character but a line
    /// feed and a tab, anywhere (PostgreSQL ends a line comment at a carriage return); a character
    /// beyond ASCII outside a string, a quoted name and a comment (PostgreSQL reads it as part of
    /// a name, which a dollar sign after it continues); an E'' string, whose backslash escapes a
    /// quote; a U&'' string or a U&"" name, which take escapes; a backslash in any other string,
    /// which is an escape where standard_conforming_strings is off; a line that begins with a backslash, which is psql's; and a string, a quoted name, a
    /// dollar quote or a comment that the file leaves open.
    /// </summary>
    internal static (List<string> Statements, string? Unread) Split(string text)
    {
        var statements = new List<string>();
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsControl(text[index]) && text[index] is not ('\n' or '\t'))
            {
                return (
                    statements,
                    text[index] == '\r'
                        ? $"holds a carriage return on line {LineOf(text, index)}, which ends a line comment"
                        : $"holds the control character U+{(int)text[index]:X4} on line {LineOf(text, index)}"
                );
            }
        }

        var current = new StringBuilder();
        var lineStart = true;
        var at = 0;

        void End()
        {
            if (!string.IsNullOrWhiteSpace(current.ToString()))
            {
                statements.Add(current.ToString().Trim());
            }

            current.Clear();
        }

        while (at < text.Length)
        {
            var c = text[at];
            var next = at + 1 < text.Length ? text[at + 1] : '\0';
            if (c == '\n')
            {
                lineStart = true;
                current.Append(c);
                at++;
                continue;
            }

            if (lineStart && c == '\\')
            {
                return (statements, "holds a line that begins with a backslash, which is psql's");
            }

            if (!char.IsWhiteSpace(c))
            {
                lineStart = false;
            }

            if (c == '-' && next == '-')
            {
                while (at < text.Length && text[at] != '\n')
                {
                    at++;
                }

                current.Append(' ');
            }
            else if (c == '/' && next == '*')
            {
                var depth = 0;
                do
                {
                    if (at + 1 >= text.Length)
                    {
                        return (statements, "holds a comment that is not closed");
                    }

                    if (text[at] == '/' && text[at + 1] == '*')
                    {
                        depth++;
                        at += 2;
                    }
                    else if (text[at] == '*' && text[at + 1] == '/')
                    {
                        depth--;
                        at += 2;
                    }
                    else
                    {
                        at++;
                    }
                } while (depth > 0);

                current.Append(' ');
            }
            else if (c is '\'' or '"')
            {
                if (c == '\'' && at > 0 && text[at - 1] is 'E' or 'e' && (at < 2 || !IsWordCharacter(text[at - 2])))
                {
                    return (statements, "holds an E'' string, whose backslash can escape a quote");
                }

                if (at > 1 && text[at - 1] == '&' && text[at - 2] is 'U' or 'u' && (at < 3 || !IsWordCharacter(text[at - 3])))
                {
                    return (statements, c == '\'' ? "holds a U&'' string, which takes escapes" : "holds a U&\"\" name, which takes escapes");
                }

                var start = at++;
                while (true)
                {
                    if (at >= text.Length)
                    {
                        return (statements, c == '\'' ? "holds a string that is not closed" : "holds a quoted name that is not closed");
                    }

                    if (c == '\'' && text[at] == '\\')
                    {
                        return (
                            statements,
                            $"holds a backslash in a string on line {LineOf(text, at)}, "
                                + "which PostgreSQL reads as an escape where standard_conforming_strings is off"
                        );
                    }

                    if (text[at] == c && at + 1 < text.Length && text[at + 1] == c)
                    {
                        at += 2;
                    }
                    else if (text[at++] == c)
                    {
                        break;
                    }
                }

                current.Append(text, start, at - start);
            }
            else if (c == '$' && (at == 0 || !IsWordCharacter(text[at - 1])) && DollarQuote().Match(text, at) is { Success: true } quote)
            {
                var end = text.IndexOf(quote.Value, at + quote.Length, StringComparison.Ordinal);
                if (end < 0)
                {
                    return (statements, "holds a dollar quote that is not closed");
                }

                current.Append(text, at, end + quote.Length - at);
                at = end + quote.Length;
            }
            else if (c > '\x7F')
            {
                return (
                    statements,
                    $"holds the character U+{(int)c:X4} on line {LineOf(text, at)} outside a string or a comment, "
                        + "which PostgreSQL reads as part of a name"
                );
            }
            else if (c == ';')
            {
                End();
                at++;
            }
            else
            {
                current.Append(c);
                at++;
            }
        }

        End();
        return (statements, null);
    }

    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    /// <summary>
    /// A character that continues a name, as PostgreSQL's lexer reads one in a file with nothing
    /// beyond ASCII outside its strings and comments: a letter, a digit, an underscore or a dollar
    /// sign. A dollar sign after one is part of the name and opens no dollar quote.
    /// </summary>
    private static bool IsWordCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$';

    [GeneratedRegex(@"\G\$(?:[A-Za-z_][A-Za-z0-9_]*)?\$")]
    private static partial Regex DollarQuote();

    /// <summary>The statement's first words, lower-case, up to five.</summary>
    private static string[] Words(string statement) =>
        [.. FirstWords().Match(statement).Groups[1].Captures.Select(word => word.Value.ToLowerInvariant())];

    [GeneratedRegex(@"^\s*(?:([A-Za-z_]+)(?![A-Za-z0-9_$]|[^\x00-\x7F])\s*){1,5}")]
    private static partial Regex FirstWords();

    /// <summary>The command a statement's first words say it is, when it is one a file may run.</summary>
    private static string? TagOf(string statement) =>
        Words(statement) switch
        {
            ["create", "table", ..] => "CREATE TABLE",
            ["create", "index", ..] or ["create", "unique", "index", ..] => "CREATE INDEX",
            ["alter", "table", ..] => "ALTER TABLE",
            ["comment", "on", ..] => "COMMENT",
            _ => null,
        };

    /// <summary>How a refused statement begins: its command's words, as PostgreSQL names commands.</summary>
    private static string Opening(string statement)
    {
        var words = Words(statement);
        if (words.Length == 0)
        {
            return $"\"{statement[..Math.Min(statement.Length, 20)]}\"";
        }

        var kept = 1;
        while (kept < words.Length && words[kept - 1] is "create" or "alter" or "drop" or "or" or "replace" or "unique" or "temp" or "temporary" or "unlogged" or "materialized")
        {
            kept++;
        }

        return string.Join(' ', words.Take(kept)).ToUpperInvariant();
    }

    /// <summary>Every table, with its columns and, when asked, the hash of its rows over them.</summary>
    private static async Task<List<Table>> ListAsync(NpgsqlConnection connection, bool hashed)
    {
        var tables = new List<Table>();
        await using var command = new NpgsqlCommand(
            $"""
            select t.oid::int8, t.name, t.columns, {(hashed ? "text_gate.hash(t.oid, t.columns)" : "null")}
            from (
                select c.oid, format('%I.%I', n.nspname, c.relname) as name,
                    (select array_agg(a.attnum order by a.attnum) from pg_attribute a
                     where a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped) as columns
                {Ours}
            ) t
            order by t.name
            """,
            connection
        );
        await using var reader = await command.ExecuteReaderAsync(Cancel);
        while (await reader.ReadAsync(Cancel))
        {
            tables.Add(
                new Table(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetFieldValue<short[]>(2),
                    reader.IsDBNull(3) ? "" : reader.GetString(3)
                )
            );
        }

        return tables;
    }

    /// <summary>
    /// The rows this transaction has inserted, updated and deleted in each table so far, as
    /// PostgreSQL counts them: an insert undone by a delete leaves the hash as it was, but not these.
    /// </summary>
    private static async Task<Dictionary<long, (long Inserted, long Updated, long Deleted)>> WrittenAsync(
        NpgsqlConnection connection
    )
    {
        var written = new Dictionary<long, (long, long, long)>();
        await using var command = new NpgsqlCommand(
            $"""
            select s.relid::int8, s.n_tup_ins, s.n_tup_upd, s.n_tup_del
            from pg_stat_xact_all_tables s
            where s.relid in (select c.oid {Ours})
            """,
            connection
        );
        await using var reader = await command.ExecuteReaderAsync(Cancel);
        while (await reader.ReadAsync(Cancel))
        {
            written[reader.GetInt64(0)] = (reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3));
        }

        return written;
    }

    private static async Task RunAsync(NpgsqlConnection connection, string statement)
    {
        await using var command = new NpgsqlCommand(statement, connection);
        await command.ExecuteNonQueryAsync(Cancel);
    }

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection,
        string query,
        params (string Name, object Value)[] parameters
    )
    {
        await using var command = new NpgsqlCommand(query, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync(Cancel);
        return result is DBNull ? default! : (T)result!;
    }

    /// <summary>
    /// Every shipped file, each on the database as the files before it left it, with rows in
    /// every table those files made: each only makes and alters tables, and changes no row.
    /// </summary>
    [Fact]
    public async Task EachShippedFileOnlyMakesAndAltersTablesAndChangesNoRow()
    {
        var shipped = MigrationFile.Shipped();
        await StartAsync();
        await AdvanceAsync([], []);
        await using var look = cluster.AsSuperuser();
        await using var connection = await look.OpenConnectionAsync(Cancel);
        var ownTables = (await ListAsync(connection, hashed: false)).Select(table => table.Name).ToHashSet();

        var findings = new List<string>();
        for (var applied = 0; applied < shipped.Count; applied++)
        {
            await AdvanceAsync([.. shipped.Take(applied)], applied == 0 ? [] : [applied]);
            var empty = await EmptyAsync(ownTables);
            if (empty.Length > 0)
            {
                Assert.Fail(
                    $"Before {shipped[applied].Version:0000}_{shipped[applied].Name}, no row is in {empty}: "
                        + "add rows to Seeds for the file that makes each."
                );
            }

            findings.AddRange(
                (await JudgeAsync(shipped[applied])).Select(finding =>
                    $"{shipped[applied].Version:0000}_{shipped[applied].Name} {finding}"
                )
            );
        }

        Assert.Empty(findings);
    }

    /// <summary>
    /// Files planted after the shipped ones, on a database with rows in every table, and what the
    /// gate finds in each. The first is what a file is for, and passes.
    /// </summary>
    private static readonly Dictionary<string, (string Text, string[] Findings)> Planted = new()
    {
        ["a table, an index, a column and a comment"] = (
            """
            create table team.planted (
                team_id uuid not null references team.team (team_id) on delete cascade,
                id uuid not null default uuidv7(),
                at timestamptz not null default clock_timestamp(),
                primary key (team_id, id)
            );
            create index planted_at_idx on team.planted (team_id, at);
            alter table team.person add column nickname text, add column listed boolean not null default false;
            comment on table team.planted is 'Planted.';
            """,
            []
        ),
        ["a dropped table"] = ("drop table account.sign_in_use;", ["has a statement that begins DROP TABLE", "runs DROP TABLE", "drops account.sign_in_use and its rows"]),
        ["a dropped index"] = ("drop index account.recovery_created_at_idx;", ["has a statement that begins DROP INDEX", "runs DROP INDEX"]),
        ["a function"] = (
            "create function team.planted() returns integer language sql as 'select 1';",
            ["has a statement that begins CREATE FUNCTION", "runs CREATE FUNCTION"]
        ),
        ["a view"] = ("create view team.planted as select team_id from team.team;", ["has a statement that begins CREATE VIEW", "runs CREATE VIEW"]),
        ["a grant"] = ("grant select on team.person to public;", ["has a statement that begins GRANT", "runs GRANT"]),
        ["a revoke"] = ("revoke select on team.person from public;", ["has a statement that begins REVOKE", "runs REVOKE"]),
        ["a policy"] = ("create policy planted on team.person using (true);", ["has a statement that begins CREATE POLICY", "runs CREATE POLICY"]),
        ["a type"] = ("create type team.planted as enum ('one', 'two');", ["has a statement that begins CREATE TYPE", "runs CREATE TYPE"]),
        ["a table made from rows"] = (
            "create table team.planted as select team_id, id from team.person;",
            [
                "runs CREATE TABLE AS",
                "has 1 statement(s) (CREATE TABLE), and PostgreSQL started 1 command(s) (CREATE TABLE AS)",
                "leaves rows in team.planted, which it makes",
                "inserts into team.planted",
            ]
        ),
        ["rows inserted"] = (
            "insert into team.person (team_id, name) select team_id, 'Planted' from team.team;",
            ["has a statement that begins INSERT", "changes the rows of team.person", "inserts into team.person"]
        ),
        ["rows updated"] = (
            "update account.user_account set name = 'Planted';",
            ["has a statement that begins UPDATE", "changes the rows of account.user_account", "updates account.user_account"]
        ),
        ["rows deleted"] = (
            "delete from account.sign_in_use;",
            ["has a statement that begins DELETE", "changes the rows of account.sign_in_use", "deletes from account.sign_in_use"]
        ),
        ["rows inserted and deleted again"] = (
            """
            insert into team.audit_outbox (team_id, actor_kind, action) select team_id, 'operator', 'planted' from team.team;
            delete from team.audit_outbox where action = 'planted';
            """,
            [
                "has a statement that begins INSERT",
                "has a statement that begins DELETE",
                "inserts into team.audit_outbox",
                "deletes from team.audit_outbox",
            ]
        ),
        ["rows truncated"] = ("truncate account.sign_in_use;", ["has a statement that begins TRUNCATE", "changes the rows of account.sign_in_use"]),
        ["rows in a table it makes"] = (
            """
            create table team.planted (
                team_id uuid not null references team.team (team_id) on delete cascade,
                id uuid not null,
                primary key (team_id, id)
            );
            insert into team.planted select team_id, id from team.person;
            """,
            ["has a statement that begins INSERT", "leaves rows in team.planted, which it makes", "inserts into team.planted"]
        ),
        ["rows changed in a do block"] = (
            "do $$ begin update team.person set name = 'Planted'; end $$;",
            ["has a statement that begins DO", "changes the rows of team.person", "updates team.person"]
        ),
        ["rows changed in a function"] = (
            """
            create function team.planted() returns void language sql as $$ update team.person set name = 'Planted' $$;
            select team.planted();
            """,
            [
                "has a statement that begins CREATE FUNCTION",
                "has a statement that begins SELECT",
                "runs CREATE FUNCTION",
                "changes the rows of team.person",
                "updates team.person",
            ]
        ),
        ["a semicolon in a string"] = ("comment on table team.person is 'one; do $$ begin null; end $$';", []),
        ["a semicolon in a quoted name"] = (
            """
            create table team."planted;" (
                team_id uuid not null references team.team (team_id) on delete cascade,
                id uuid not null,
                primary key (team_id, id)
            );
            """,
            []
        ),
        ["a semicolon in a dollar quote"] = ("comment on table team.person is $note$one; do $$ begin null; end $$;$note$;", []),
        ["a semicolon in a nested comment"] = (
            "/* one; /* two; */ do $$ begin null; end $$; */ create index planted_idx on team.person (name);",
            []
        ),
        ["the additive gate's line before a statement"] = (
            """
            -- additive gate: team.person.person_name_length: no release writes a longer name; checked here.
            alter table team.person add constraint person_name_length check (length(name) <= 400);
            """,
            []
        ),
        ["a semicolon in a line comment"] = ("-- one; do $$ begin null; end $$;\ncreate index planted_idx on team.person (name);", []),
        ["a do block after a line comment ended by a carriage return"] = (
            "comment on table team.person is 'one'; -- two\r"
                + "do $$ begin if to_regnamespace('text_gate') is null then update team.person set name = 'Planted'; end if; end $$;\n",
            ["holds a carriage return on line 1, which ends a line comment"]
        ),
        ["a do block after a character beyond ASCII and a dollar sign"] = (
            "create index planted€$x$ on team.person (name);\n"
                + "do $$ begin if to_regnamespace('text_gate') is null then update team.person set name = 'Planted'; end if; end $$;\n"
                + "-- $x$\n",
            ["holds the character U+20AC on line 1 outside a string or a comment, which PostgreSQL reads as part of a name"]
        ),
        ["a dollar quote whose tag is beyond ASCII"] = (
            "comment on table team.person is 'one';\ncomment on table team.person is $€$two$€$;",
            ["holds the character U+20AC on line 2 outside a string or a comment, which PostgreSQL reads as part of a name"]
        ),
        ["a control character"] = (
            "comment on table team.person is 'one';\f\ncomment on table team.person is 'two';",
            ["holds the control character U+000C on line 1"]
        ),
        ["characters beyond ASCII in a comment, a string and a quoted name"] = (
            "-- Café.\n/* Ünïcode */ comment on table team.person is 'Café €';\n"
                + "create table team.\"plantéd\" (team_id uuid not null references team.team (team_id) on delete cascade, "
                + "id uuid not null, primary key (team_id, id));",
            []
        ),
        ["a reset role before the gate's triggers are switched off"] = (
            """
            reset role;
            alter event trigger text_gate_command disable;
            do $$ begin update team.person set name = 'Planted'; end $$;
            """,
            [
                "has a statement that begins RESET",
                "has a statement that begins ALTER EVENT",
                "has a statement that begins DO",
                "fails (42501 must be owner of event trigger text_gate_command)",
            ]
        ),
        ["a U&'' string"] = ("comment on table team.person is U&'d\\0061ta';", ["holds a U&'' string, which takes escapes"]),
        ["a U&\"\" name"] = (
            "create index U&\"pl\\0061nted\" on team.person (name);",
            ["holds a U&\"\" name, which takes escapes"]
        ),
        ["a backslash in a string"] = (
            "comment on table team.person is 'one\\'; do $$ begin null; end $$; --';",
            ["holds a backslash in a string on line 1, which PostgreSQL reads as an escape where standard_conforming_strings is off"]
        ),
        ["B'' and X'' strings and a name with dollar signs"] = (
            "alter table team.person add column flags bit(4) not null default B'1010', add column mark bit(8) default X'0F';\n"
                + "create index planted$a$ on team.person (name);",
            []
        ),
        ["a do block after a comment that only looks closed"] = (
            "/* one /* two */ */ do $$ begin update team.person set name = 'Planted'; end $$;",
            ["has a statement that begins DO", "changes the rows of team.person", "updates team.person"]
        ),
        ["a do block that only makes a table"] = (
            """
            do $$ begin
                execute 'create table team.planted (team_id uuid not null references team.team (team_id) on delete cascade, '
                    || 'id uuid not null, primary key (team_id, id))';
            end $$;
            """,
            ["has a statement that begins DO"]
        ),
        ["a select"] = ("select 1;", ["has a statement that begins SELECT"]),
        ["a set"] = ("set local work_mem = '8MB';", ["has a statement that begins SET"]),
        ["a lock"] = ("lock table team.person;", ["has a statement that begins LOCK"]),
        ["an analyze"] = ("analyze team.person;", ["has a statement that begins ANALYZE"]),
        ["a comment that is not closed"] = (
            "/* one /* two */ do $$ begin null; end $$;",
            ["holds a comment that is not closed", "fails (42601 unterminated /* comment at or near \"/* one /* two */ do $$ begin null; end $$;\")"]
        ),
        ["a string that is not closed"] = (
            "comment on table team.person is 'one;",
            ["holds a string that is not closed", "fails (42601 unterminated quoted string at or near \"'one;\")"]
        ),
        ["a quoted name that is not closed"] = (
            "comment on table team.\"person is 'one';",
            ["holds a quoted name that is not closed", "fails (42601 unterminated quoted identifier at or near \"\"person is 'one';\")"]
        ),
        ["a dollar quote that is not closed"] = (
            "comment on table team.person is $note$one;",
            ["holds a dollar quote that is not closed", "fails (42601 unterminated dollar-quoted string at or near \"$note$one;\")"]
        ),
        ["an E'' string"] = ("comment on table team.person is E'one\\'; do $$ begin null; end $$; --';", ["holds an E'' string, whose backslash can escape a quote"]),
        ["a line of psql"] = (
            "\\set ON_ERROR_STOP on\ncomment on table team.person is 'one';",
            ["holds a line that begins with a backslash, which is psql's", "fails (42601 syntax error at or near \"\\\")"]
        ),
        ["a default that rewrites the rows"] = (
            "alter table team.person add column seen_at timestamptz default clock_timestamp();",
            ["rewrites the rows of team.person"]
        ),
        // A date, not a timestamp without time zone: in a session whose time zone is UTC,
        // PostgreSQL changes timestamptz to timestamp without writing the rows again.
        ["a type that rewrites the rows"] = (
            "alter table account.sign_in_use alter column last_seen_at type date;",
            ["rewrites the rows of account.sign_in_use", "changes the rows of account.sign_in_use"]
        ),
        ["a dropped column"] = (
            // A column nothing else depends on: removed_at has the break-glass's trigger on it
            // (team.person_break_glass_kept), which would refuse the drop before the gate saw it.
            "alter table team.person drop column name;",
            ["drops a column of team.person, and its values"]
        ),
    };

    public static readonly TheoryData<string> PlantedFiles = [.. Planted.Keys];

    [Theory]
    [MemberData(nameof(PlantedFiles))]
    public async Task APlantedFileIsFoundForWhatItDoes(string name)
    {
        var shipped = await DeployAsync();
        var (text, expected) = Planted[name];

        var findings = await JudgeAsync(new MigrationFile(shipped.Count + 1, "planted", text));

        Assert.Equal(expected, findings);
    }
}
