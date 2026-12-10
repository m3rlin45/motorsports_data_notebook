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
    /// The guard's functions (#443 K10.3) and the two triggers' on memberships (#434 B4, B9).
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
        // What a token's hash stands for, now: a sign-in that is not ended, whose user is still a
        // member of its team, in a team that is active. Anything else answers nothing.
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
                  join team.membership m on m.team_id = s.team_id and m.user_id = s.user_id
                  join operator.team o on o.id = s.team_id
                 where s.credential_hash = hash
                   and s.revoked_at is null
                   and s.expires_at > clock_timestamp()
                   and (m.ends_at is null or m.ends_at > clock_timestamp())
                   and o.status = 'active';
            end

            """
        ),
        // A sign-in's last use, moved at most once a day and never waited for: a row another
        // request holds is left alone. It is not written in a transaction that only reads.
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
        // Who acted is what the writer says of itself for the transaction; without that, the
        // database role that wrote.
        new(
            Roles.TeamSchema,
            "membership_audit",
            "",
            "trigger",
            "volatile",
            Definer: false,
            """

            declare
                m record;
                what text;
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
                    nullif(current_setting('audit.actor_id', true), '')::uuid,
                    coalesce(nullif(current_setting('audit.actor_kind', true), ''), 'database role ' || current_user),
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
                        case when m.by_operator then 'by the operator' end
                    )
                );
                return null;
            end

            """
        ),
    ];
}

/// <summary>A trigger of ours, as the policy script writes it.</summary>
/// <param name="Table">The team table it is on.</param>
/// <param name="Name">Its name.</param>
/// <param name="Create">The statement that makes it.</param>
/// <param name="Printed">The trigger as PostgreSQL prints it (<c>pg_get_triggerdef</c>).</param>
public sealed record Trigger(string Table, string Name, string Create, string Printed)
{
    public static readonly Trigger[] All =
    [
        new(
            "membership",
            "membership_one_owner",
            "create constraint trigger membership_one_owner after insert or update or delete on team.membership "
                + "deferrable initially deferred for each row execute function team.membership_one_owner()",
            "CREATE CONSTRAINT TRIGGER membership_one_owner AFTER INSERT OR DELETE OR UPDATE ON team.membership "
                + "DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION team.membership_one_owner()"
        ),
        new(
            "membership",
            "membership_audit",
            "create trigger membership_audit after insert or update or delete on team.membership "
                + "for each row execute function team.membership_audit()",
            "CREATE TRIGGER membership_audit AFTER INSERT OR DELETE OR UPDATE ON team.membership "
                + "FOR EACH ROW EXECUTE FUNCTION team.membership_audit()"
        ),
    ];
}
