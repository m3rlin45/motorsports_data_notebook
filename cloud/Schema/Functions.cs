namespace InfernoCloud.Schema;

/// <summary>
/// One function of ours, as the policy script writes it (<see cref="Policies"/>). All are
/// PL/pgSQL, whose body is not looked into when the function is made: the script's first pass
/// runs before the tables of a new database exist. Each runs with no search path of the
/// caller's, so that every name in a body resolves the same for every caller.
/// </summary>
/// <param name="Schema">Its schema, whose owner is the function's.</param>
/// <param name="Name">Its name.</param>
/// <param name="Arguments">
/// Its arguments as PostgreSQL prints them (<c>pg_get_function_arguments</c>), which is also how
/// they are written: <c>hash bytea, OUT role text</c>.
/// </param>
/// <param name="Result">Its result as PostgreSQL prints it: <c>uuid</c>, <c>record</c>, <c>trigger</c>.</param>
/// <param name="Volatility"><c>volatile</c> or <c>stable</c>.</param>
/// <param name="Definer">
/// True when it runs with its owner's rights and not the caller's. Only the guard's do: they
/// read what the caller's role is given nothing on.
/// </param>
/// <param name="Body">The body, between the quotes.</param>
/// <param name="MayRun">The roles that may call it. Nobody else may, the public included.</param>
public sealed record Function(
    string Schema,
    string Name,
    string Arguments,
    string Result,
    string Volatility,
    bool Definer,
    string Body,
    params string[] MayRun
)
{
    /// <summary>The setting every function of ours carries.</summary>
    public const string Config = "search_path=pg_catalog, pg_temp";

    /// <summary>The role the function belongs to: its schema's.</summary>
    public string Owner => Roles.Schemas.Single(schema => schema.Schema == Schema).Owner;

    /// <summary>The statement that makes it, or replaces its body where the signature is the same.</summary>
    public string Create =>
        $"create or replace function {Schema}.{Name}({Arguments}) returns {Result} language plpgsql {Volatility} "
        + $"security {(Definer ? "definer" : "invoker")} set search_path = pg_catalog, pg_temp as $function${Body}$function$";

    /// <summary>
    /// The guard's functions (#443 K10.3), the two triggers' on memberships (#434 B4, B9) and the
    /// six that bound the job runner's deletions to the rows its sweep takes (#702, #709).
    /// </summary>
    public static readonly Function[] All =
    [
        // What the guard keeps for a transaction is stamped with the transaction's start, so that
        // a value left on a pooled connection by an earlier transaction is dead in the next.
        new(
            Roles.GuardSchema,
            "stamp",
            "",
            "text",
            "stable",
            Definer: false,
            """

            begin
                return to_char(now() at time zone 'utc', 'YYYYMMDDHH24MISSUS') || '|';
            end

            """
        ),
        // What a token's hash stands for, now: a sign-in that is not ended and was last used
        // within 30 days (#434 B2; one with no record of its use is not), whose user has a live
        // membership of its team, in a team that is active. Anything else answers nothing. A
        // membership is live while it has not ended and its person is not removed, as the
        // sign-in service reads a live membership when it makes a sign-in, so that the two agree;
        // so the web server, which writes a person's removal, can shut a member of its own team
        // out but never admit one. It reads the last use and never moves it.
        new(
            Roles.GuardSchema,
            "resolve",
            "hash bytea, OUT team_id uuid, OUT person_id uuid, OUT role text, OUT scoped boolean, OUT fresh boolean, OUT sign_in_id uuid",
            "record",
            "stable",
            Definer: true,
            """

            begin
                if hash is null or octet_length(hash) <> 32 then
                    return;
                end if;
                select s.team_id, m.person_id, m.role, m.scoped,
                       coalesce(s.asserted_at > clock_timestamp() - interval '5 minutes', false), s.id
                  into team_id, person_id, role, scoped, fresh, sign_in_id
                  from account.sign_in s
                  join account.sign_in_use u on u.sign_in_id = s.id
                  join team.membership m on m.team_id = s.team_id and m.user_id = s.user_id
                  join team.person p on p.team_id = m.team_id and p.id = m.person_id
                  join operator.team o on o.id = s.team_id
                 where s.credential_hash = hash
                   and s.revoked_at is null
                   and s.expires_at > clock_timestamp()
                   and u.last_seen_at > clock_timestamp() - interval '30 days'
                   and (m.ends_at is null or m.ends_at > clock_timestamp())
                   and p.removed_at is null
                   and o.status = 'active';
            end

            """
        ),
        // A sign-in's last use, moved at most once a day and never waited for: a row another
        // request holds is left alone. It is not written in a transaction that only reads, so a
        // sign-in used only in read-only transactions is not kept alive: resolve refuses it 30
        // days after its last use in one that writes.
        new(
            Roles.GuardSchema,
            "touch",
            "which uuid",
            "void",
            "volatile",
            Definer: true,
            """

            begin
                if current_setting('transaction_read_only') = 'on' then
                    return;
                end if;
                update account.sign_in_use u
                   set last_seen_at = clock_timestamp()
                 where u.sign_in_id = (
                        select w.sign_in_id
                          from account.sign_in_use w
                         where w.sign_in_id = which
                           and w.last_seen_at <= clock_timestamp() - interval '1 day'
                           for update skip locked
                       );
            end

            """
        ),
        // The team of the transaction, which every team table's policy reads once per statement:
        // what enter kept, if it was kept by this transaction, resolved again now. A sign-in or a
        // membership that has ended since answers nothing, and the statement sees no row. Its
        // name and its arguments never change: the policies depend on it. Only at READ COMMITTED:
        // the server can write what enter keeps itself, and at REPEATABLE READ or SERIALIZABLE the
        // sign-in would be resolved on the transaction's first snapshot, so one ended after the
        // transaction began would go on admitting it until it ends.
        new(
            Roles.GuardSchema,
            "team_id",
            "",
            "uuid",
            "stable",
            Definer: true,
            """

            declare
                kept text := current_setting('guard.entered', true);
                found uuid;
            begin
                if current_setting('transaction_isolation') <> 'read committed' then
                    return null;
                end if;
                if kept is null or length(kept) <> 85 or left(kept, 21) <> guard.stamp()
                   or substr(kept, 22) !~ '^[0-9a-f]{64}$' then
                    return null;
                end if;
                select r.team_id into found from guard.resolve(decode(substr(kept, 22), 'hex')) r;
                return found;
            end

            """,
            Roles.Team
        ),
        // How a request begins: the server hands over the hash of the user's token, never the
        // token, and never names a team. Refused, the transaction has seen nothing and goes on
        // seeing nothing.
        new(
            Roles.GuardSchema,
            "enter",
            "hash bytea, OUT person_id uuid, OUT role text, OUT scoped boolean, OUT fresh boolean",
            "record",
            "volatile",
            Definer: true,
            """

            declare
                found record;
            begin
                -- At REPEATABLE READ a sign-in ended after the transaction began would go on
                -- being seen as live until it ends.
                if current_setting('transaction_isolation') <> 'read committed' then
                    raise exception 'guard: the transaction is not READ COMMITTED' using errcode = '28000';
                end if;
                if guard.team_id() is not null then
                    raise exception 'guard: already entered' using errcode = '28000';
                end if;
                select * into found from guard.resolve(hash);
                if found.team_id is null then
                    raise exception 'guard: refused' using errcode = '28000';
                end if;
                perform set_config('guard.entered', guard.stamp() || encode(hash, 'hex'), true);
                perform guard.touch(found.sign_in_id);
                person_id := found.person_id;
                role := found.role;
                scoped := found.scoped;
                fresh := found.fresh;
            end

            """,
            Roles.Team
        ),
        // The name of the team the transaction entered, which the web server cannot read itself:
        // it is given nothing in operator. The registry's name for the team guard.team_id answers,
        // so nothing a transaction was not admitted to, and nothing once its sign-in has ended.
        new(
            Roles.GuardSchema,
            "team_name",
            "",
            "text",
            "stable",
            Definer: true,
            """

            declare
                entered uuid := guard.team_id();
            begin
                if entered is null then
                    return null;
                end if;
                return (select o.name from operator.team o where o.id = entered);
            end

            """,
            Roles.Team
        ),
        // How the support reader enters a team (#434 B9): with a reason of 10 to 500 characters,
        // for an hour, one team at a time. Any team in the registry, whatever its status: this way
        // in does not depend on the sign-in service or on a team being active. The entry and the
        // team's audit row are written together, and both times are the function's, never the
        // caller's. The audit row says a support reader and never which login: the address stays
        // in the entry. Every refusal is the same one.
        new(
            Roles.GuardSchema,
            "support_enter",
            "team uuid, reason text",
            "void",
            "volatile",
            Definer: true,
            """

            declare
                entered timestamptz := clock_timestamp();
                said integer := length(btrim(coalesce(support_enter.reason, ''), E' \t\r\n'));
            begin
                -- At REPEATABLE READ or SERIALIZABLE the entry would not be read: support_team_id
                -- answers nothing there.
                if current_setting('transaction_isolation') <> 'read committed'
                   or support_enter.team is null
                   or said < 10
                   or said > 500
                   or not exists (select from operator.team o where o.id = support_enter.team) then
                    raise exception 'guard: refused' using errcode = '28000';
                end if;
                -- A team in the registry with no anchor row: the audit row's key refuses it, and
                -- the entry is undone with the block.
                begin
                    insert into operator.support_entry (team_id, reason, login, entered_at, ends_at)
                    values (support_enter.team, support_enter.reason, session_user::text, entered, entered + interval '1 hour');
                    insert into team.audit_outbox (team_id, actor_kind, action, target_id, target_kind, detail)
                    values (support_enter.team, 'support reader', 'support reader entered', support_enter.team, 'team',
                            support_enter.reason);
                exception when foreign_key_violation then
                    raise exception 'guard: refused' using errcode = '28000';
                end;
            end

            """,
            Roles.Support
        ),
        // The team the support reader reads, which every team table's policy for it reads once per
        // statement: that of the login's latest entry, if it was entered before this transaction
        // began and has not ended. So the reader cannot read in the transaction that enters, and
        // then roll the team's audit row back; and a later entry, for any team, ends the one
        // before. Only at READ COMMITTED, as guard.team_id. Its name and its arguments never
        // change: the policies depend on it.
        new(
            Roles.GuardSchema,
            "support_team_id",
            "",
            "uuid",
            "stable",
            Definer: true,
            """

            declare
                latest record;
            begin
                if current_setting('transaction_isolation') <> 'read committed' then
                    return null;
                end if;
                select e.team_id, e.entered_at, e.ends_at into latest
                  from operator.support_entry e
                 where e.login = session_user::text
                 order by e.entered_at desc, e.id desc
                 limit 1;
                if latest.team_id is null or latest.entered_at >= now() or latest.ends_at <= clock_timestamp() then
                    return null;
                end if;
                return latest.team_id;
            end

            """,
            Roles.Support
        ),
        // "Exactly one owner while the team has members" (#434 B4), looked at when the
        // transaction commits: a hand-over demotes and then promotes inside one.
        new(
            Roles.TeamSchema,
            "membership_one_owner",
            "",
            "trigger",
            "volatile",
            Definer: false,
            """

            declare
                which uuid := coalesce(new.team_id, old.team_id);
                owners integer;
                members integer;
            begin
                select count(*) filter (where m.role = 'owner'), count(*)
                  into owners, members
                  from team.membership m
                 where m.team_id = which;
                if members > 0 and owners <> 1 then
                    raise exception 'team % would have % owners', which, owners using errcode = '23514';
                end if;
                return null;
            end

            """
        ),
        // Every write to a membership leaves an audit entry in the same transaction (#434 B9).
        // Who acted is what the sign-in service says of itself for the transaction (the settings
        // audit.actor_kind and audit.actor_id); without that, the database role that wrote. For any
        // other role the entry names that role and no actor id, whatever the role has set: any
        // login can set a setting, and a membership is the sign-in service's to write. The detail
        // says a guardian's consent, when and by whom, so that giving one and losing one are both
        // in the log.
        new(
            Roles.TeamSchema,
            "membership_audit",
            "",
            "trigger",
            "volatile",
            Definer: false,
            $"""

            declare
                m record;
                what text;
                by_signin boolean := current_user = '{Roles.SignIn}';
            begin
                if tg_op = 'DELETE' then
                    -- A purge deletes the team's anchor row and everything under it: there is
                    -- no team left to tell.
                    if not exists (select from team.team t where t.team_id = old.team_id) then
                        return null;
                    end if;
                    m := old;
                    what := 'membership removed';
                elsif tg_op = 'INSERT' then
                    m := new;
                    what := 'membership made';
                else
                    m := new;
                    what := 'membership changed';
                end if;
                insert into team.audit_outbox (team_id, actor_id, actor_kind, action, target_id, target_kind, detail)
                values (
                    m.team_id,
                    case when by_signin then nullif(current_setting('audit.actor_id', true), '')::uuid end,
                    coalesce(
                        case when by_signin then nullif(current_setting('audit.actor_kind', true), '') end,
                        'database role ' || current_user
                    ),
                    what,
                    m.id,
                    'membership',
                    concat_ws(
                        ', ',
                        'user ' || m.user_id,
                        'role ' || m.role,
                        case when m.scoped then 'scoped' end,
                        'until ' || m.ends_at,
                        'support: ' || m.support_reason,
                        case when m.by_operator then 'by the operator' end,
                        'guardian''s consent ' || m.guardian_consent_at,
                        'confirmed by ' || m.guardian_consent_by
                    )
                );
                return null;
            end

            """
        ),
        // Which ceremonies the job runner deletes: those its sweep takes (SystemSql.SweepCeremony),
        // expired over an hour ago or used over an hour ago, and no other, so that a runner taken
        // over cannot end a sign-in, a registration or a recovery under way (#702). The runner's
        // delete right on ceremonies is held by this alone, as the table has no row-level security;
        // the condition is the sweep's own, column for column, and a null admits nothing. A
        // recovery's deletion takes its ceremonies by the key's cascade, which runs as the tables'
        // owner. Any other role is as it was.
        new(
            Roles.AccountSchema,
            "webauthn_ceremony_delete",
            "",
            "trigger",
            "volatile",
            Definer: false,
            $"""

            begin
                if current_user = '{Roles.System}'
                   and not coalesce(now() - old.expires_at > interval '1 hour' or now() - old.used_at > interval '1 hour', false) then
                    raise exception 'ceremony %: not expired or used over an hour ago, so not the job runner''s to delete', old.id
                        using errcode = '42501';
                end if;
                return old;
            end

            """
        ),
        // Which passes the job runner deletes: those its sweep takes (SystemSql.SweepPass), expired
        // over an hour ago, and no other, so that a runner taken over cannot end every sitting on
        // the sign-in host (#702). As for ceremonies, above.
        new(
            Roles.AccountSchema,
            "page_pass_delete",
            "",
            "trigger",
            "volatile",
            Definer: false,
            $"""

            begin
                if current_user = '{Roles.System}'
                   and not coalesce(now() - old.expires_at > interval '1 hour', false) then
                    raise exception 'pass %: not expired over an hour ago, so not the job runner''s to delete', old.id
                        using errcode = '42501';
                end if;
                return old;
            end

            """
        ),
        // Which codes the job runner deletes: those its sweep takes (SystemSql.SweepCode), expired over
        // an hour ago or used over an hour ago, and no other, so that a runner taken over cannot
        // break a sign-in on its way to the web app (#702). As for ceremonies, above.
        new(
            Roles.AccountSchema,
            "auth_code_delete",
            "",
            "trigger",
            "volatile",
            Definer: false,
            $"""

            begin
                if current_user = '{Roles.System}'
                   and not coalesce(now() - old.expires_at > interval '1 hour' or now() - old.used_at > interval '1 hour', false) then
                    raise exception 'code %: not expired or used over an hour ago, so not the job runner''s to delete', old.id
                        using errcode = '42501';
                end if;
                return old;
            end

            """
        ),
        // Which recoveries the job runner deletes: those its sweep takes (SystemSql.SweepRecovery),
        // used, ended or expired and made over 48 hours ago, when no count reads them, and no
        // other, so that a runner taken over cannot end a recovery under way, nor its ceremony with
        // it by the key's cascade, nor start an account's count of recoveries again (#709). As for
        // ceremonies, above.
        new(
            Roles.AccountSchema,
            "recovery_delete",
            "",
            "trigger",
            "volatile",
            Definer: false,
            $"""

            begin
                if current_user = '{Roles.System}'
                   and not coalesce((old.used_at is not null or old.ended_at is not null or old.expires_at < now()) and now() - old.created_at > interval '48 hours', false) then
                    raise exception 'recovery %: not used, ended or expired and made over 48 hours ago, so not the job runner''s to delete', old.id
                        using errcode = '42501';
                end if;
                return old;
            end

            """
        ),
        // Which changes of address the job runner deletes: those its sweep takes
        // (SystemSql.SweepAddressChange), used, ended or expired and asked for over 48 hours ago,
        // and no other, so that a runner taken over cannot end a change under way nor start an
        // account's count of changes again (#709). As for ceremonies, above.
        new(
            Roles.AccountSchema,
            "address_change_delete",
            "",
            "trigger",
            "volatile",
            Definer: false,
            $"""

            begin
                if current_user = '{Roles.System}'
                   and not coalesce((old.used_at is not null or old.ended_at is not null or old.expires_at < now()) and now() - old.created_at > interval '48 hours', false) then
                    raise exception 'change of address %: not used, ended or expired and asked for over 48 hours ago, so not the job runner''s to delete', old.id
                        using errcode = '42501';
                end if;
                return old;
            end

            """
        ),
        // Which sign-ins' last uses the job runner deletes: those its sweep takes
        // (SystemSql.SweepSignInUse), whose sign-in is gone, and no other, so that a runner taken
        // over cannot sign every browser out, as the guard admits a sign-in only with its last use
        // (#709). It reads of a sign-in only its id, as the sweep does. As for ceremonies, above.
        new(
            Roles.AccountSchema,
            "sign_in_use_delete",
            "",
            "trigger",
            "volatile",
            Definer: false,
            $"""

            begin
                if current_user = '{Roles.System}'
                   and not coalesce(not exists (select from account.sign_in s where s.id = old.sign_in_id), false) then
                    raise exception 'last use of sign-in %: its sign-in is still there, so not the job runner''s to delete', old.sign_in_id
                        using errcode = '42501';
                end if;
                return old;
            end

            """
        ),
    ];
}

/// <summary>A trigger of ours, as the policy script writes it.</summary>
/// <param name="Schema">The schema of its table.</param>
/// <param name="Table">The table it is on.</param>
/// <param name="Name">Its name.</param>
/// <param name="Create">The statement that makes it.</param>
/// <param name="Printed">The trigger as PostgreSQL prints it (<c>pg_get_triggerdef</c>).</param>
public sealed record Trigger(string Schema, string Table, string Name, string Create, string Printed)
{
    public static readonly Trigger[] All =
    [
        new(
            Roles.TeamSchema,
            "membership",
            "membership_one_owner",
            "create constraint trigger membership_one_owner after insert or update or delete on team.membership "
                + "deferrable initially deferred for each row execute function team.membership_one_owner()",
            "CREATE CONSTRAINT TRIGGER membership_one_owner AFTER INSERT OR DELETE OR UPDATE ON team.membership "
                + "DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION team.membership_one_owner()"
        ),
        new(
            Roles.TeamSchema,
            "membership",
            "membership_audit",
            "create trigger membership_audit after insert or update or delete on team.membership "
                + "for each row execute function team.membership_audit()",
            "CREATE TRIGGER membership_audit AFTER INSERT OR DELETE OR UPDATE ON team.membership "
                + "FOR EACH ROW EXECUTE FUNCTION team.membership_audit()"
        ),
        new(
            Roles.AccountSchema,
            "webauthn_ceremony",
            "webauthn_ceremony_delete",
            "create trigger webauthn_ceremony_delete before delete on account.webauthn_ceremony for each row execute function account.webauthn_ceremony_delete()",
            "CREATE TRIGGER webauthn_ceremony_delete BEFORE DELETE ON account.webauthn_ceremony FOR EACH ROW EXECUTE FUNCTION account.webauthn_ceremony_delete()"
        ),
        new(
            Roles.AccountSchema,
            "page_pass",
            "page_pass_delete",
            "create trigger page_pass_delete before delete on account.page_pass for each row execute function account.page_pass_delete()",
            "CREATE TRIGGER page_pass_delete BEFORE DELETE ON account.page_pass FOR EACH ROW EXECUTE FUNCTION account.page_pass_delete()"
        ),
        new(
            Roles.AccountSchema,
            "auth_code",
            "auth_code_delete",
            "create trigger auth_code_delete before delete on account.auth_code for each row execute function account.auth_code_delete()",
            "CREATE TRIGGER auth_code_delete BEFORE DELETE ON account.auth_code FOR EACH ROW EXECUTE FUNCTION account.auth_code_delete()"
        ),
        new(
            Roles.AccountSchema,
            "recovery",
            "recovery_delete",
            "create trigger recovery_delete before delete on account.recovery for each row execute function account.recovery_delete()",
            "CREATE TRIGGER recovery_delete BEFORE DELETE ON account.recovery FOR EACH ROW EXECUTE FUNCTION account.recovery_delete()"
        ),
        new(
            Roles.AccountSchema,
            "address_change",
            "address_change_delete",
            "create trigger address_change_delete before delete on account.address_change for each row execute function account.address_change_delete()",
            "CREATE TRIGGER address_change_delete BEFORE DELETE ON account.address_change FOR EACH ROW EXECUTE FUNCTION account.address_change_delete()"
        ),
        new(
            Roles.AccountSchema,
            "sign_in_use",
            "sign_in_use_delete",
            "create trigger sign_in_use_delete before delete on account.sign_in_use for each row execute function account.sign_in_use_delete()",
            "CREATE TRIGGER sign_in_use_delete BEFORE DELETE ON account.sign_in_use FOR EACH ROW EXECUTE FUNCTION account.sign_in_use_delete()"
        ),
    ];
}
